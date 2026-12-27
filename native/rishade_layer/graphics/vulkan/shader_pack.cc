// Copyright 2026 RiShade Project Authors
// Licensed under the Apache License, Version 2.0
//
// The layout of Roblox's shader pack follows rbxcache (MIT), Copyright (c) 2026 pirxcy.
#include <algorithm>
#include <cstdio>
#include <cstring>
#include <string>

#include "graphics/vulkan/shader_pack.h"
#include <utility>

namespace rishade::vulkan {

namespace {

constexpr std::size_t kHeaderBytes = 16;
constexpr std::size_t kVariantBytes = 68;
constexpr std::size_t kNameBytes = 68;
constexpr std::size_t kNameLength = 64;
constexpr std::size_t kFlagBytes = 64;
constexpr std::size_t kFeatureBytes = 65;
constexpr std::size_t kRecordBytes = 64;
constexpr std::size_t kBlobHeaderBytes = 24;

std::uint16_t U16(std::string_view bytes, std::size_t at) {
  return static_cast<std::uint16_t>(static_cast<unsigned char>(bytes[at]) |
                                    (static_cast<unsigned char>(bytes[at + 1]) << 8));
}

std::uint32_t U32(std::string_view bytes, std::size_t at) {
  return static_cast<std::uint32_t>(U16(bytes, at)) | (static_cast<std::uint32_t>(U16(bytes, at + 2)) << 16);
}

}

std::uint64_t HashShaderCode(const void* code, std::size_t size) {
  const auto* bytes = static_cast<const unsigned char*>(code);
  std::uint64_t hash = 0xCBF29CE484222325ull;
  std::size_t i = 0;
  for (; i + 8 <= size; i += 8) {
    std::uint64_t word;
    std::memcpy(&word, bytes + i, 8);
    hash = (hash ^ word) * 0x100000001B3ull;
    hash ^= hash >> 29;
  }
  for (; i < size; ++i) hash = (hash ^ bytes[i]) * 0x100000001B3ull;
  return hash ^ (hash >> 32);
}

// Roblox's shaders reach the driver with every FMix written out as x * (1 - a) + y * a and marked
// NoContraction, so their bytes differ from the pack's. Both spellings give the same hash here.
std::uint64_t HashShaderMeaning(const void* code, std::size_t size) {
  constexpr std::size_t kHeaderWords = 5;
  constexpr std::uint32_t kOpExtInst = 12;
  constexpr std::uint32_t kOpDecorate = 71;
  constexpr std::uint32_t kOpFAdd = 129;
  constexpr std::uint32_t kOpFSub = 131;
  constexpr std::uint32_t kOpFMul = 133;
  constexpr std::uint32_t kNoContraction = 42;
  constexpr std::uint32_t kFMix = 46;
  constexpr std::uint32_t kThreeWordResult = 5u << 16;
  if (size % 4 != 0 || size / 4 <= kHeaderWords) return 0;
  std::vector<std::uint32_t> words(size / 4);
  std::memcpy(words.data(), code, size);
  if (words[0] != kSpirvMagic) return 0;

  std::uint64_t hash = 0xCBF29CE484222325ull;
  const auto add = [&hash](std::uint32_t word) {
    hash = (hash ^ word) * 0x100000001B3ull;
    hash ^= hash >> 29;
  };
  const auto add_mix = [&add](const std::uint32_t* type_and_result, std::uint32_t x, std::uint32_t y, std::uint32_t a) {
    for (const std::uint32_t word : {(8u << 16) | kOpExtInst, type_and_result[0], type_and_result[1], kFMix, x, y, a}) add(word);
  };
  std::size_t at = kHeaderWords;
  while (at < words.size()) {
    const std::uint32_t* op = words.data() + at;
    const std::size_t length = op[0] >> 16;
    if (length == 0 || length > words.size() - at) return 0;
    if ((op[0] & 0xFFFF) == kOpDecorate && length >= 3 && op[2] == kNoContraction) {
      at += length;
      continue;
    }
    if (op[0] == ((8u << 16) | kOpExtInst) && op[4] == kFMix) {
      add_mix(op + 1, op[5], op[6], op[7]);
      at += length;
      continue;
    }
    if (op[0] == (kThreeWordResult | kOpFMul) && words.size() - at >= 20) {
      const std::uint32_t* rest = op + 5;
      const std::uint32_t* second = op + 10;
      const std::uint32_t* sum = op + 15;
      if (rest[0] == (kThreeWordResult | kOpFSub) && second[0] == (kThreeWordResult | kOpFMul) &&
          sum[0] == (kThreeWordResult | kOpFAdd) && rest[3] == op[3] && rest[4] == op[2] && second[4] == op[4] &&
          sum[3] == rest[2] && sum[4] == second[2] && rest[1] == op[1] && second[1] == op[1] && sum[1] == op[1]) {
        add_mix(sum + 1, op[3], second[3], op[4]);
        at += 20;
        continue;
      }
    }
    for (std::size_t i = 0; i < length; ++i) add(op[i]);
    at += length;
  }
  return hash ^ (hash >> 32);
}

bool ReadShaderPack(std::string_view bytes, std::vector<ShaderPackEntry>* entries) {
  entries->clear();
  if (bytes.size() < kHeaderBytes || bytes.substr(0, 4) != "RBXS") return false;
  const std::size_t variants = U16(bytes, 6);
  const std::size_t flags = U16(bytes, 8);
  const std::size_t features = U16(bytes, 10);
  const std::size_t names = U16(bytes, 12);
  const std::size_t records = U16(bytes, 14);
  const std::size_t name_table = kHeaderBytes + variants * kVariantBytes;
  const std::size_t record_table = name_table + names * kNameBytes + flags * kFlagBytes + features * kFeatureBytes;
  if (names == 0 || records == 0 || record_table + records * kRecordBytes > bytes.size()) return false;
  entries->reserve(records);
  for (std::size_t i = 0; i < records; ++i) {
    const std::size_t at = record_table + i * kRecordBytes;
    const std::size_t offset = U32(bytes, at + 16);
    const std::size_t size = U32(bytes, at + 20);
    const std::size_t name = U16(bytes, at + 30);
    if (name >= names || size < kBlobHeaderBytes + 20 || offset > bytes.size() || size > bytes.size() - offset ||
        (size - kBlobHeaderBytes) % 4 != 0 || U32(bytes, offset + kBlobHeaderBytes) != kSpirvMagic) {
      entries->clear();
      return false;
    }
    const std::string_view text = bytes.substr(name_table + name * kNameBytes, kNameLength);
    ShaderPackEntry entry;
    entry.name = std::string(text.substr(0, text.find('\0')));
    entry.stage = bytes[at + 28];
    entry.offset = static_cast<std::uint32_t>(offset + kBlobHeaderBytes);
    entry.size = static_cast<std::uint32_t>(size - kBlobHeaderBytes);
    entries->push_back(std::move(entry));
  }
  return true;
}

bool ReadWholeFile(const std::wstring& path, std::size_t limit, std::string* bytes) {
  bytes->clear();
  std::string utf8;
  utf8.reserve(path.size());
  for (wchar_t ch : path) {
    if (ch <= 0x7F) {
      utf8.push_back(static_cast<char>(ch));
    } else if (ch <= 0x7FF) {
      utf8.push_back(static_cast<char>(0xC0 | ((ch >> 6) & 0x1F)));
      utf8.push_back(static_cast<char>(0x80 | (ch & 0x3F)));
    } else {
      utf8.push_back(static_cast<char>(0xE0 | ((ch >> 12) & 0x0F)));
      utf8.push_back(static_cast<char>(0x80 | ((ch >> 6) & 0x3F)));
      utf8.push_back(static_cast<char>(0x80 | (ch & 0x3F)));
    }
  }
  FILE* file = std::fopen(utf8.c_str(), "rb");
  if (!file) return false;
  if (std::fseek(file, 0, SEEK_END) != 0) {
    std::fclose(file);
    return false;
  }
  const long size = std::ftell(file);
  if (size <= 0 || static_cast<std::size_t>(size) > limit || std::fseek(file, 0, SEEK_SET) != 0) {
    std::fclose(file);
    return false;
  }
  bytes->resize(static_cast<std::size_t>(size));
  const std::size_t done = std::fread(bytes->data(), 1, bytes->size(), file);
  std::fclose(file);
  if (done != bytes->size()) {
    bytes->clear();
    return false;
  }
  return true;
}

bool ReadShaderInterface(const std::uint32_t* words, std::size_t count, ShaderInterface* out) {
  constexpr std::uint32_t kNone = 0xFFFFFFFFu;
  constexpr std::uint32_t kOpTypeFloat = 22;
  constexpr std::uint32_t kOpTypeVector = 23;
  constexpr std::uint32_t kOpTypeImage = 25;
  constexpr std::uint32_t kOpTypeStruct = 30;
  constexpr std::uint32_t kOpTypePointer = 32;
  constexpr std::uint32_t kOpVariable = 59;
  constexpr std::uint32_t kOpDecorate = 71;
  constexpr std::uint32_t kOpMemberDecorate = 72;
  constexpr std::uint32_t kBuiltIn = 11;
  constexpr std::uint32_t kLocation = 30;
  constexpr std::uint32_t kBinding = 33;
  constexpr std::uint32_t kDescriptorSet = 34;
  constexpr std::uint32_t kOffset = 35;
  constexpr std::uint32_t kUniformConstant = 0;
  constexpr std::uint32_t kInput = 1;
  constexpr std::uint32_t kUniform = 2;
  constexpr std::uint32_t kOutput = 3;
  constexpr std::uint32_t kPushConstant = 9;
  struct Variable {
    std::uint32_t type = 0;
    std::uint32_t id = 0;
    std::uint32_t storage = 0;
  };
  *out = ShaderInterface{};
  if (words == nullptr || count < 5 || words[0] != kSpirvMagic) return false;
  const std::uint32_t bound = words[3];
  if (bound == 0 || bound > (1u << 22)) return false;
  std::vector<std::uint8_t> components(bound, 0);
  std::vector<std::uint32_t> pointee(bound, kNone);
  std::vector<std::uint32_t> location(bound, kNone);
  std::vector<std::uint32_t> binding(bound, kNone);
  std::vector<std::uint32_t> set(bound, kNone);
  std::vector<bool> builtin(bound, false);
  std::vector<std::vector<std::uint32_t>> members(bound);
  std::vector<std::vector<std::uint32_t>> offsets(bound);
  std::vector<Variable> variables;
  for (std::size_t at = 5; at < count;) {
    const std::uint32_t length = words[at] >> 16;
    const std::uint32_t op = words[at] & 0xFFFFu;
    if (length == 0 || length > count - at) return false;
    const std::uint32_t* args = words + at + 1;
    const std::uint32_t given = length - 1;
    if (op == kOpDecorate && given >= 2 && args[0] < bound) {
      if (args[1] == kBuiltIn) builtin[args[0]] = true;
      if (given >= 3 && args[1] == kLocation) location[args[0]] = args[2];
      if (given >= 3 && args[1] == kBinding) binding[args[0]] = args[2];
      if (given >= 3 && args[1] == kDescriptorSet) set[args[0]] = args[2];
    } else if (op == kOpMemberDecorate && given >= 4 && args[0] < bound && args[2] == kOffset && args[1] < 4096) {
      std::vector<std::uint32_t>& list = offsets[args[0]];
      if (list.size() <= args[1]) list.resize(args[1] + 1, kNone);
      list[args[1]] = args[3];
    } else if (op == kOpTypeFloat && given >= 1 && args[0] < bound) {
      components[args[0]] = 1;
    } else if (op == kOpTypeVector && given >= 3 && args[0] < bound && args[1] < bound) {
      components[args[0]] = components[args[1]] == 1 && args[2] <= 4 ? static_cast<std::uint8_t>(args[2]) : 0;
    } else if (op == kOpTypeImage && given >= 5 && args[4] == 1) {
      out->array_textures = true;
    } else if (op == kOpTypeStruct && given >= 1 && args[0] < bound) {
      members[args[0]].assign(args + 1, args + given);
    } else if (op == kOpTypePointer && given >= 3 && args[0] < bound && args[2] < bound) {
      pointee[args[0]] = args[2];
    } else if (op == kOpVariable && given >= 3 && args[0] < bound && args[1] < bound) {
      variables.push_back(Variable{args[0], args[1], args[2]});
    }
    at += length;
  }
  for (const Variable& variable : variables) {
    const std::uint32_t type = pointee[variable.type];
    if (type == kNone) continue;
    if (variable.storage == kInput || variable.storage == kOutput) {
      if (builtin[variable.id] || location[variable.id] == kNone) continue;
      std::vector<ShaderVarying>& list = variable.storage == kInput ? out->inputs : out->outputs;
      list.push_back(ShaderVarying{location[variable.id], components[type]});
    } else if (variable.storage == kUniform) {
      ShaderBlock block;
      block.set = set[variable.id];
      block.binding = binding[variable.id];
      std::uint32_t values = type;
      if (members[type].size() == 1 && members[type][0] < bound && !members[members[type][0]].empty()) {
        values = members[type][0];
      }
      block.offsets = offsets[values];
      out->blocks.push_back(std::move(block));
    } else if (variable.storage == kUniformConstant) {
      const ShaderTexture texture{set[variable.id], binding[variable.id]};
      if (std::find(out->textures.begin(), out->textures.end(), texture) == out->textures.end()) {
        out->textures.push_back(texture);
      }
    } else if (variable.storage == kPushConstant) {
      out->push_constants = true;
    }
  }
  const auto by_location = [](const ShaderVarying& a, const ShaderVarying& b) { return a.location < b.location; };
  std::sort(out->inputs.begin(), out->inputs.end(), by_location);
  std::sort(out->outputs.begin(), out->outputs.end(), by_location);
  std::sort(out->blocks.begin(), out->blocks.end(), [](const ShaderBlock& a, const ShaderBlock& b) {
    return a.set != b.set ? a.set < b.set : a.binding < b.binding;
  });
  return true;
}

const ShaderBlock* FindShaderBlock(const ShaderInterface& shader, std::uint32_t set, std::uint32_t binding) {
  for (const ShaderBlock& block : shader.blocks) {
    if (block.set == set && block.binding == binding) return &block;
  }
  return nullptr;
}

}
