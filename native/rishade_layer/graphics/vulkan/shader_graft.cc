// Copyright 2026 RiShade Project Authors
// Licensed under the Apache License, Version 2.0
#include "graphics/vulkan/shader_graft.h"

#include <cstring>
#include <unordered_map>

namespace rishade::vulkan {

namespace {

using namespace spirv;

constexpr std::uint32_t kCapabilityShader = 1;
constexpr std::uint32_t kCapabilityDerivativeControl = 51;
constexpr std::uint32_t kModelFragment = 4;

bool Fail(std::string* why, const char* reason) {
  if (why != nullptr) *why = reason;
  return false;
}

bool Debug(std::uint32_t op) {
  return op == kSourceContinued || op == kSource || op == kSourceExtension || op == kName || op == kMemberName ||
         op == kString || op == kLine || op == kNoLine || op == kModuleProcessed;
}

bool BodyOp(std::uint32_t op) {
  switch (op) {
    case kNop:
    case kUndef:
    case kExtInst:
    case kFunction:
    case kFunctionParameter:
    case kFunctionEnd:
    case kFunctionCall:
    case kVariable:
    case kLoad:
    case kStore:
    case kAccessChain:
    case kInBoundsAccessChain:
    case kVectorShuffle:
    case kCompositeConstruct:
    case kCompositeExtract:
    case kCompositeInsert:
    case kCopyObject:
    case kTranspose:
    case kImageSampleImplicitLod:
    case kImageSampleExplicitLod:
    case kImageFetch:
    case kImage:
    case kBitcast:
    case kDPdx:
    case kDPdy:
    case kFwidth:
    case kDPdxFine:
    case kDPdyFine:
    case kPhi:
    case kLoopMerge:
    case kSelectionMerge:
    case kLabel:
    case kBranch:
    case kBranchConditional:
    case kSwitch:
    case kReturn:
    case kReturnValue:
    case kUnreachable:
      return true;
    default:
      break;
  }
  return (op >= kConvertFToU && op <= kFConvert) || (op >= kSNegate && op <= kSMulExtended) ||
         (op >= kAny && op <= kIsInf) || (op >= kLogicalEqual && op <= kFUnordGreaterThanEqual) ||
         (op >= kShiftRightLogical && op <= kBitCount);
}

bool Literal(std::uint32_t op, std::uint32_t index) {
  switch (op) {
    case kExtInst:
      return index == 3;
    case kConstant:
    case kLoopMerge:
    case kStore:
      return index >= 2;
    case kFunction:
    case kVariable:
      return index == 2;
    case kLoad:
    case kCompositeExtract:
    case kBranchConditional:
      return index >= 3;
    case kVectorShuffle:
    case kCompositeInsert:
      return index >= 4;
    case kImageSampleImplicitLod:
    case kImageSampleExplicitLod:
    case kImageFetch:
      return index == 4;
    case kSelectionMerge:
      return index == 1;
    case kSwitch:
      return index >= 2 && index % 2 == 0;
    default:
      return false;
  }
}

struct Pointer {
  std::uint32_t storage = 0;
  std::uint32_t pointee = 0;
};

struct Passed {
  std::uint32_t id = 0;
  std::uint32_t type = 0;
  bool input = false;
};

}

bool GraftShader(const std::uint32_t* library, std::size_t count, std::uint32_t host_version, std::uint32_t host_ext,
                 std::uint32_t set, spirv::Globals* globals, GraftedShader* grafted, std::string* why) {
  if (library == nullptr || globals == nullptr || grafted == nullptr || count < 6 || library[0] != kMagic) {
    return Fail(why, "RiShade's own shader code is not SPIR-V");
  }
  if (library[1] > host_version) return Fail(why, "RiShade's own shader code is of a newer kind than Roblox's shader");
  const std::uint32_t bound = library[3];
  if (bound == 0 || bound > kLargestBound) return Fail(why, "RiShade's own shader code has an id bound out of range");

  std::vector<std::uint32_t> ids(bound, 0);
  bool broken = false;
  const auto mapped = [&ids, &broken, bound, globals](std::uint32_t old) {
    if (old >= bound) {
      broken = true;
      return std::uint32_t{0};
    }
    if (ids[old] == 0) ids[old] = globals->Fresh();
    return ids[old];
  };
  const auto remapped = [&mapped](std::uint32_t op, const std::uint32_t* operands, std::uint32_t n) {
    std::vector<std::uint32_t> out(operands, operands + n);
    for (std::uint32_t i = 0; i < n; ++i) {
      if (!Literal(op, i)) out[i] = mapped(operands[i]);
    }
    return out;
  };

  GraftedShader made;
  std::uint32_t entry = 0;
  std::unordered_map<std::uint32_t, Pointer> pointers;
  std::unordered_map<std::uint32_t, Passed> passed;
  std::vector<std::size_t> annotations;
  bool in_functions = false;
  bool open = false;
  std::size_t at = 5;
  while (at < count) {
    const std::uint32_t length = library[at] >> 16;
    const std::uint32_t op = library[at] & 0xFFFFu;
    if (length == 0 || length > count - at) return Fail(why, "RiShade's own shader code has an instruction past its end");
    const std::uint32_t* a = library + at + 1;
    const std::uint32_t n = length - 1;
    const std::size_t here = at;
    at += length;
    if (Debug(op) || op == kMemoryModel || op == kExecutionMode) continue;
    if (op == kFunction) in_functions = true;
    if (in_functions) {
      if (!BodyOp(op)) return Fail(why, "RiShade's own shader code uses an instruction that cannot be carried over");
      if ((op == kFunction) == open || (op == kFunctionEnd && !open)) {
        return Fail(why, "RiShade's own shader code has a function that does not begin and end as one");
      }
      open = op != kFunctionEnd;
      if (op == kVariable && (n < 3 || a[2] != kStorageFunction)) {
        return Fail(why, "RiShade's own shader code keeps a variable in an unusual place");
      }
      const std::vector<std::uint32_t> operands = remapped(op, a, n);
      if (op == kFunction && n >= 2 && a[1] == entry) made.entry = operands[1];
      made.functions.push_back((length << 16) | op);
      made.functions.insert(made.functions.end(), operands.begin(), operands.end());
      continue;
    }
    switch (op) {
      case kCapability:
        if (n >= 1 && a[0] == kCapabilityDerivativeControl) {
          made.fine_derivatives = true;
          break;
        }
        if (n < 1 || a[0] != kCapabilityShader) return Fail(why, "RiShade's own shader code needs a capability Roblox's shader lacks");
        break;
      case kExtension:
        return Fail(why, "RiShade's own shader code needs an extension");
      case kExtInstImport: {
        static const char kName[] = "GLSL.std.450";
        if (n < 5 || std::memcmp(a + 1, kName, sizeof(kName)) != 0 || host_ext == 0 || a[0] >= bound) {
          return Fail(why, "RiShade's own shader code needs functions Roblox's shader does not import");
        }
        ids[a[0]] = host_ext;
        break;
      }
      case kEntryPoint:
        if (n < 2 || a[0] != kModelFragment || entry != 0) return Fail(why, "RiShade's own shader code is not one pixel shader");
        entry = a[1];
        break;
      case kDecorate:
      case kMemberDecorate:
        annotations.push_back(here);
        break;
      case kTypeVoid:
      case kTypeBool:
      case kTypeInt:
      case kTypeFloat:
      case kTypeVector:
      case kTypeMatrix:
      case kTypeImage:
      case kTypeSampler:
      case kTypeSampledImage:
      case kTypeArray:
      case kTypeStruct:
      case kTypePointer:
      case kTypeFunction: {
        if (n < 1 || a[0] >= bound || ids[a[0]] != 0) return Fail(why, "RiShade's own shader code names a type twice");
        const bool sized = op == kTypeVector || op == kTypeMatrix;
        const bool one_type = sized || op == kTypeImage || op == kTypeSampledImage;
        const bool every_type = op == kTypeArray || op == kTypeStruct || op == kTypeFunction;
        if ((one_type && n < 2) || (sized && n != 3) || (op == kTypeArray && n != 3) || (op == kTypePointer && n != 3)) {
          return Fail(why, "RiShade's own shader code has a type of an unusual shape");
        }
        std::vector<std::uint32_t> operands(a + 1, a + n);
        if (one_type) operands[0] = mapped(a[1]);
        if (every_type) {
          for (std::uint32_t& operand : operands) operand = mapped(operand);
        }
        if (op == kTypePointer) {
          operands[1] = mapped(a[2]);
          if (a[1] == kStorageInput || a[1] == kStorageOutput) operands[0] = kStoragePrivate;
          pointers[a[0]] = Pointer{a[1], operands[1]};
        }
        ids[a[0]] = globals->Type(op, operands);
        break;
      }
      case kConstantTrue:
      case kConstantFalse:
      case kConstant:
      case kConstantComposite:
      case kConstantNull:
      case kUndef:
        if (n < 2) return Fail(why, "RiShade's own shader code has a broken constant");
        globals->Raw(op, remapped(op, a, n));
        break;
      case kVariable: {
        if (n < 3) return Fail(why, "RiShade's own shader code has a broken variable");
        std::vector<std::uint32_t> operands = remapped(op, a, n);
        if (a[2] == kStorageInput || a[2] == kStorageOutput) {
          const auto pointer = pointers.find(a[0]);
          if (pointer == pointers.end() || n != 3) return Fail(why, "RiShade's own shader code passes a value oddly");
          operands[2] = kStoragePrivate;
          passed[a[1]] = Passed{operands[1], pointer->second.pointee, a[2] == kStorageInput};
        }
        globals->Raw(op, operands);
        break;
      }
      default:
        return Fail(why, "RiShade's own shader code declares something that cannot be carried over");
    }
  }
  if (entry == 0 || made.entry == 0) return Fail(why, "RiShade's own shader code has no entry");
  if (open) return Fail(why, "RiShade's own shader code ends inside a function");

  for (const std::size_t where : annotations) {
    const std::uint32_t length = library[where] >> 16;
    const std::uint32_t op = library[where] & 0xFFFFu;
    const std::uint32_t* a = library + where + 1;
    const std::uint32_t n = length - 1;
    const std::uint32_t literal_from = op == kDecorate ? 1 : 2;
    if (n < literal_from + 1 || a[0] >= bound) return Fail(why, "RiShade's own shader code has a broken decoration");
    const std::uint32_t decoration = a[literal_from];
    if (op == kDecorate && decoration == kDecorationBuiltIn) {
      return Fail(why, "RiShade's own shader code reads what only a whole shader may read");
    }
    const auto value = passed.find(a[0]);
    if (value != passed.end()) {
      if (op == kDecorate && decoration == kDecorationLocation && n >= 3 && a[2] < kGraftMostLocations) {
        (value->second.input ? made.inputs : made.outputs)[a[2]] = value->second.id;
        (value->second.input ? made.input_types : made.output_types)[a[2]] = value->second.type;
      }
      continue;
    }
    if (ids[a[0]] == 0) continue;
    std::vector<std::uint32_t> operands(a, a + n);
    operands[0] = ids[a[0]];
    if (op == kDecorate && decoration == kDecorationSet && n >= 3) operands[2] = set;
    made.annotations.push_back((length << 16) | op);
    made.annotations.insert(made.annotations.end(), operands.begin(), operands.end());
  }
  if (broken) return Fail(why, "RiShade's own shader code names an id out of range");
  *grafted = std::move(made);
  return true;
}

}
