// Copyright 2026 RiShade Project Authors
// Licensed under the Apache License, Version 2.0
#ifndef RISHADE_GRAPHICS_VULKAN_SPIRV_EDIT_H_
#define RISHADE_GRAPHICS_VULKAN_SPIRV_EDIT_H_

#include <cstddef>
#include <cstdint>
#include <cstring>
#include <map>
#include <unordered_map>
#include <vector>

namespace rishade::vulkan::spirv {

inline constexpr std::uint32_t kMagic = 0x07230203u;
inline constexpr std::uint32_t kLargestBound = 0x00400000u;

enum : std::uint32_t {
  kNop = 0,
  kUndef = 1,
  kSourceContinued = 2,
  kSource = 3,
  kSourceExtension = 4,
  kName = 5,
  kMemberName = 6,
  kString = 7,
  kLine = 8,
  kExtension = 10,
  kExtInstImport = 11,
  kExtInst = 12,
  kMemoryModel = 14,
  kEntryPoint = 15,
  kExecutionMode = 16,
  kCapability = 17,
  kTypeVoid = 19,
  kTypeBool = 20,
  kTypeInt = 21,
  kTypeFloat = 22,
  kTypeVector = 23,
  kTypeMatrix = 24,
  kTypeImage = 25,
  kTypeSampler = 26,
  kTypeSampledImage = 27,
  kTypeArray = 28,
  kTypeRuntimeArray = 29,
  kTypeStruct = 30,
  kTypeOpaque = 31,
  kTypePointer = 32,
  kTypeFunction = 33,
  kConstantTrue = 41,
  kConstantFalse = 42,
  kConstant = 43,
  kConstantComposite = 44,
  kConstantNull = 46,
  kFunction = 54,
  kFunctionParameter = 55,
  kFunctionEnd = 56,
  kFunctionCall = 57,
  kVariable = 59,
  kLoad = 61,
  kStore = 62,
  kAccessChain = 65,
  kInBoundsAccessChain = 66,
  kDecorate = 71,
  kMemberDecorate = 72,
  kVectorShuffle = 79,
  kCompositeConstruct = 80,
  kCompositeExtract = 81,
  kCompositeInsert = 82,
  kCopyObject = 83,
  kTranspose = 84,
  kImageSampleImplicitLod = 87,
  kImageSampleExplicitLod = 88,
  kImageFetch = 95,
  kImage = 100,
  kConvertFToU = 109,
  kFConvert = 115,
  kBitcast = 124,
  kSNegate = 126,
  kFAdd = 129,
  kFSub = 131,
  kFMul = 133,
  kFDiv = 136,
  kVectorTimesScalar = 142,
  kDot = 148,
  kSMulExtended = 152,
  kAny = 154,
  kIsInf = 157,
  kLogicalEqual = 164,
  kFUnordGreaterThanEqual = 191,
  kShiftRightLogical = 194,
  kBitCount = 205,
  kDPdx = 207,
  kDPdy = 208,
  kFwidth = 209,
  kDPdxFine = 210,
  kDPdyFine = 211,
  kPhi = 245,
  kLoopMerge = 246,
  kSelectionMerge = 247,
  kLabel = 248,
  kBranch = 249,
  kBranchConditional = 250,
  kSwitch = 251,
  kReturn = 253,
  kReturnValue = 254,
  kUnreachable = 255,
  kNoLine = 317,
  kModuleProcessed = 330,
};

enum : std::uint32_t {
  kStoragePictures = 0,
  kStorageInput = 1,
  kStorageUniform = 2,
  kStorageOutput = 3,
  kStoragePrivate = 6,
  kStorageFunction = 7,
};

enum : std::uint32_t { kDecorationBuiltIn = 11, kDecorationLocation = 30, kDecorationBinding = 33, kDecorationSet = 34 };

class Writer {
 public:
  Writer(std::vector<std::uint32_t>* words, std::uint32_t* next) : words_(words), next_(next) {}

  void Put(std::uint32_t op, const std::vector<std::uint32_t>& operands) {
    words_->push_back((static_cast<std::uint32_t>(operands.size() + 1) << 16) | op);
    words_->insert(words_->end(), operands.begin(), operands.end());
  }

  std::uint32_t Value(std::uint32_t op, std::uint32_t type, const std::vector<std::uint32_t>& operands) {
    const std::uint32_t id = (*next_)++;
    std::vector<std::uint32_t> all{type, id};
    all.insert(all.end(), operands.begin(), operands.end());
    Put(op, all);
    return id;
  }

  std::uint32_t Ext(std::uint32_t type, std::uint32_t set, std::uint32_t function,
                    const std::vector<std::uint32_t>& operands) {
    std::vector<std::uint32_t> all{set, function};
    all.insert(all.end(), operands.begin(), operands.end());
    return Value(kExtInst, type, all);
  }

 private:
  std::vector<std::uint32_t>* words_;
  std::uint32_t* next_;
};

class Globals {
 public:
  Globals(std::uint32_t* next, std::uint32_t float_type) : writer_(&words_, next), next_(next), float_type_(float_type) {}

  static bool OnlyOnce(std::uint32_t op) {
    return op >= kTypeVoid && op <= kTypeFunction && op != kTypeArray && op != kTypeRuntimeArray && op != kTypeStruct &&
           op != kTypeOpaque;
  }

  void Know(const std::uint32_t* words, std::size_t from, std::size_t to) {
    std::size_t at = from;
    while (at < to) {
      const std::uint32_t length = words[at] >> 16;
      const std::uint32_t op = words[at] & 0xFFFFu;
      if (length == 0 || length > to - at) return;
      if (OnlyOnce(op) && length >= 2) {
        std::vector<std::uint32_t> key{op};
        key.insert(key.end(), words + at + 2, words + at + length);
        types_[key] = words[at + 1];
      }
      at += length;
    }
  }

  std::uint32_t Fresh() { return (*next_)++; }

  std::uint32_t Type(std::uint32_t op, const std::vector<std::uint32_t>& operands) {
    std::vector<std::uint32_t> key{op};
    key.insert(key.end(), operands.begin(), operands.end());
    if (OnlyOnce(op)) {
      const auto known = types_.find(key);
      if (known != types_.end()) return known->second;
    }
    const std::uint32_t id = Fresh();
    std::vector<std::uint32_t> all{id};
    all.insert(all.end(), operands.begin(), operands.end());
    writer_.Put(op, all);
    if (OnlyOnce(op)) types_[key] = id;
    return id;
  }

  void Raw(std::uint32_t op, const std::vector<std::uint32_t>& operands) { writer_.Put(op, operands); }

  std::uint32_t Float(float value) {
    std::uint32_t bits = 0;
    std::memcpy(&bits, &value, sizeof(bits));
    const auto known = floats_.find(bits);
    if (known != floats_.end()) return known->second;
    const std::uint32_t id = writer_.Value(kConstant, float_type_, {bits});
    floats_[bits] = id;
    return id;
  }

  std::uint32_t Whole(std::uint32_t int_type, std::uint32_t value) { return writer_.Value(kConstant, int_type, {value}); }

  std::uint32_t Vec(std::uint32_t type, const std::vector<float>& values) {
    std::vector<std::uint32_t> parts;
    for (const float value : values) parts.push_back(Float(value));
    return writer_.Value(kConstantComposite, type, parts);
  }

  std::uint32_t Picture(std::uint32_t pointer) {
    const std::uint32_t id = Fresh();
    writer_.Put(kVariable, {pointer, id, kStoragePictures});
    return id;
  }

  const std::vector<std::uint32_t>& words() const { return words_; }

 private:
  std::vector<std::uint32_t> words_;
  Writer writer_;
  std::uint32_t* next_;
  std::uint32_t float_type_;
  std::unordered_map<std::uint32_t, std::uint32_t> floats_;
  std::map<std::vector<std::uint32_t>, std::uint32_t> types_;
};

}

#endif
