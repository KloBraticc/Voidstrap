// Copyright 2026 RiShade Project Authors
// Licensed under the Apache License, Version 2.0
#ifndef RISHADE_GRAPHICS_VULKAN_SHADER_PACK_H_
#define RISHADE_GRAPHICS_VULKAN_SHADER_PACK_H_

#include <cstddef>
#include <cstdint>
#include <string>
#include <string_view>
#include <vector>

namespace rishade::vulkan {

inline constexpr std::uint32_t kSpirvMagic = 0x07230203u;
inline constexpr std::size_t kLargestShaderPack = 256u << 20;

struct ShaderPackEntry {
  std::string name;
  char stage = 0;
  std::uint32_t offset = 0;
  std::uint32_t size = 0;
};

std::uint64_t HashShaderCode(const void* code, std::size_t size);

std::uint64_t HashShaderMeaning(const void* code, std::size_t size);

bool ReadShaderPack(std::string_view bytes, std::vector<ShaderPackEntry>* entries);

bool ReadWholeFile(const std::wstring& path, std::size_t limit, std::string* bytes);

struct ShaderVarying {
  std::uint32_t location = 0;
  std::uint32_t components = 0;
  bool operator==(const ShaderVarying& other) const {
    return location == other.location && components == other.components;
  }
};

struct ShaderBlock {
  std::uint32_t set = 0;
  std::uint32_t binding = 0;
  std::vector<std::uint32_t> offsets;
};

struct ShaderTexture {
  std::uint32_t set = 0;
  std::uint32_t binding = 0;
  bool operator==(const ShaderTexture& other) const { return set == other.set && binding == other.binding; }
};

struct ShaderInterface {
  std::vector<ShaderVarying> inputs;
  std::vector<ShaderVarying> outputs;
  std::vector<ShaderBlock> blocks;
  std::vector<ShaderTexture> textures;
  bool push_constants = false;
  bool array_textures = false;
};

bool ReadShaderInterface(const std::uint32_t* words, std::size_t count, ShaderInterface* out);

const ShaderBlock* FindShaderBlock(const ShaderInterface& shader, std::uint32_t set, std::uint32_t binding);

}

#endif
