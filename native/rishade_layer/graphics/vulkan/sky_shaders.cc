// Copyright 2026 RiShade Project Authors
// Licensed under the Apache License, Version 2.0
//
// The frames of the sky shaders follow rbxcache (MIT), Copyright (c) 2026 pirxcy.
#include "graphics/vulkan/sky_shaders.h"

#include <zlib.h>

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cmath>
#include <cstdarg>
#include <cstdio>
#include <cstring>
#include <future>
#include <iterator>
#include <map>
#include <memory>
#include <mutex>
#include <set>
#include <unordered_map>
#include <utility>

#include "graphics/vulkan/generated/vk_sysv_thunks.h"
#include "graphics/vulkan/post_chain.h"
#include "graphics/vulkan/present_scaling.h"
#include "graphics/vulkan/shader_pack.h"
#include "graphics/vulkan/sky_maps.h"
#include "graphics/vulkan/weather.h"
#include "graphics/vulkan/window_size_pass.h"

namespace rishade::vulkan {

namespace {

#include "graphics/vulkan/generated/sky_shaders_data.inc"

constexpr std::size_t kDataNameBytes = 48;
constexpr std::size_t kDataEntryBytes = kDataNameBytes + 8;
constexpr std::uint32_t kClockBytes = 16;
constexpr double kClockWrapSeconds = 3600.0;
constexpr double kTurnSeconds = 3.6;
constexpr double kPacePerSecond = 1.15;
constexpr double kTau = 6.283185307179586;
constexpr std::uint32_t kMostOwnSets = 8;
constexpr std::size_t kFogParamsEnd = 300;
constexpr std::size_t kFogColour = 304;
constexpr std::size_t kExposure = 324;
constexpr VkDeviceSize kSceneBytes = 328;
constexpr std::size_t kMostSetBuffers = 1u << 18;
constexpr std::uint64_t kUploadWaitNanoseconds = 5'000'000'000ull;

constexpr std::uint32_t kGlobalsOffsets[] = {0, 128, 144, 160, 176, 208, 224, 240, 256, 272, 288, 304, 320};
constexpr std::uint32_t kClassicParams[] = {0, 64, 192, 208};
constexpr std::uint32_t kAtmosphereParams[] = {0, 64, 192, 208, 224, 240, 256};

constexpr std::string_view kClassicVertex = "SkyVS";
constexpr std::string_view kAtmosphereVertex = "AdvSkyVS";
constexpr std::string_view kClassicFragments[] = {"SkyFS",          "SkyRGBEFS",         "SkyLinearFS",
                                                  "SkyLinearVColorFS", "SkyRGBELinearFS", "SkyRGBELinearVColorFS"};
constexpr std::string_view kAtmosphereFragments[] = {"AdvSkyFS",         "AdvSkyLinearFS",     "AdvSkyEnvFS",
                                                     "AdvSkyLinearEnvFS", "AdvSkyRGBEFS",      "AdvSkyRGBELinearFS",
                                                     "AdvSkyRGBEEnvFS",   "AdvSkyRGBELinearEnvFS"};

void Log(const char* format, ...) {
  std::va_list args;
  va_start(args, format);
  std::fputs("[vulkan] ", stderr);
  std::vfprintf(stderr, format, args);
  std::fputc('\n', stderr);
  va_end(args);
}

std::string Format(const char* format, ...) {
  char text[320];
  std::va_list args;
  va_start(args, format);
  std::vsnprintf(text, sizeof(text), format, args);
  va_end(args);
  return text;
}

struct DataEntry {
  std::string name;
  std::uint32_t offset = 0;
  std::uint32_t size = 0;
  bool maps = false;
};

struct ShaderData {
  std::vector<std::uint32_t> words;
  std::vector<DataEntry> entries;
};

const ShaderData& Data() {
  static const ShaderData* data = [] {
    auto* loaded = new ShaderData();
    std::vector<std::uint32_t> words((kSkyShaderBytes + 3) / 4);
    uLongf size = static_cast<uLongf>(kSkyShaderBytes);
    auto* bytes = reinterpret_cast<Bytef*>(words.data());
    if (uncompress(bytes, &size, kSkyShaderData, static_cast<uLong>(sizeof(kSkyShaderData))) != Z_OK ||
        size != kSkyShaderBytes || size < 8 || std::memcmp(bytes, "ESKY", 4) != 0 ||
        crc32(0, bytes, static_cast<uInt>(size)) != kSkyShaderChecksum) {
      return loaded;
    }
    const std::size_t count = words[1];
    if (count > 4096 || 8 + count * kDataEntryBytes > size) return loaded;
    for (std::size_t i = 0; i < count; ++i) {
      const char* at = reinterpret_cast<const char*>(bytes) + 8 + i * kDataEntryBytes;
      DataEntry entry;
      entry.name.assign(at, strnlen(at, kDataNameBytes));
      std::memcpy(&entry.offset, at + kDataNameBytes, 4);
      std::memcpy(&entry.size, at + kDataNameBytes + 4, 4);
      if (entry.offset % 4 != 0 || entry.size % 4 != 0 || entry.size < 20 || entry.offset > size ||
          entry.size > size - entry.offset || words[entry.offset / 4] != kSpirvMagic) {
        loaded->entries.clear();
        return loaded;
      }
      ShaderInterface shader;
      entry.maps = ReadShaderInterface(words.data() + entry.offset / 4, entry.size / 4, &shader) && shader.array_textures;
      loaded->entries.push_back(std::move(entry));
    }
    loaded->words = std::move(words);
    return loaded;
  }();
  return *data;
}

bool Contains(std::string_view text, std::string_view part) { return text.find(part) != std::string_view::npos; }

// Roblox draws the sky of the view without a depth test too. Without one, only the sky of its reflections is written
// in linear light.
bool DrawsReflectedSky(std::string_view fragment_shader, bool depth_test) {
  return !depth_test && Contains(fragment_shader, "Linear");
}

// StarsFS and SkyFS are the same code in Roblox's shader pack, so the stars are found under the name of the sky.
bool DrawsClassicStars(std::string_view vertex_shader, std::string_view fragment_shader) {
  return vertex_shader == "StarsVS" && (fragment_shader == "StarsFS" || fragment_shader == "SkyFS");
}

bool SameAspectRatio(VkExtent2D a, VkExtent2D b) {
  if (a.width == 0 || a.height == 0 || b.width == 0 || b.height == 0) return false;
  const std::uint64_t left = static_cast<std::uint64_t>(a.width) * b.height;
  const std::uint64_t right = static_cast<std::uint64_t>(a.height) * b.width;
  const std::uint64_t difference = left > right ? left - right : right - left;
  return difference * 1000 <= std::max(left, right) * 5;
}

template <std::size_t N>
bool OneOf(std::string_view name, const std::string_view (&names)[N]) {
  return std::find(std::begin(names), std::end(names), name) != std::end(names);
}

struct CodeKey {
  std::uint64_t hash = 0;
  std::uint32_t size = 0;
  bool operator<(const CodeKey& other) const { return hash != other.hash ? hash < other.hash : size < other.size; }
};

struct SetShape {
  std::vector<SkyBinding> bindings;
  bool known = false;
  bool one_picture = false;
  VkShaderStageFlags picture_stages = 0;
};

struct LayoutInfo {
  std::vector<std::uint64_t> sets;
  std::vector<VkDescriptorSetLayout> set_handles;
  std::vector<VkPushConstantRange> pushes;
  std::vector<SetShape> shapes;
  bool clock = false;
  int trace_id = 0;
};

struct TargetImage {
  VkFormat format = VK_FORMAT_UNDEFINED;
  VkExtent2D extent{};
  bool plain = false;
};

struct TargetView {
  std::uint64_t image = 0;
  VkFormat format = VK_FORMAT_UNDEFINED;
  VkExtent2D extent{};
  bool plain = false;
};

struct SetPicture {
  VkImageView view = VK_NULL_HANDLE;
  VkImageLayout layout = VK_IMAGE_LAYOUT_UNDEFINED;
};

struct Twin {
  VkDevice device = VK_NULL_HANDLE;
  VkPipeline pipeline = VK_NULL_HANDLE;
  VkPipelineLayout layout = VK_NULL_HANDLE;
  std::uint32_t set = 0;
  std::string label;
  bool drawn = false;
  VkPipeline weather[3] = {};
  std::uint64_t look_number = 0;
  bool rained = false;
  bool depth_said = false;
  bool light_said = false;
  bool enlarged_said = false;
};

struct DepthSets {
  VkImageView view = VK_NULL_HANDLE;
  VkImageLayout layout = VK_IMAGE_LAYOUT_UNDEFINED;
  VkDescriptorSet sets[2] = {};
};

struct PassInfo {
  int depth = -1;
  VkImageLayout depth_last = VK_IMAGE_LAYOUT_UNDEFINED;
  bool depth_kept = false;
  bool depth_loaded = false;
};

struct DepthImage {
  VkFormat format = VK_FORMAT_UNDEFINED;
  VkExtent2D extent{};
  int samples = 1;
  bool readable = false;
  VkDevice device = VK_NULL_HANDLE;
  VkImageView own = VK_NULL_HANDLE;
};

struct JoinedPictures {
  VkDevice device = VK_NULL_HANDLE;
  std::uint64_t image = 0;
  VkImageLayout layout = VK_IMAGE_LAYOUT_UNDEFINED;
  PostPictures pictures;
  std::string refused;
  bool filled[2] = {false, false};
  bool glowing = false;
  int newest = 0;
  bool timed = false;
  std::chrono::steady_clock::time_point last;
  int waited = 0;
  int traced = 0;
  std::vector<DepthSets> depth_sets;
};

struct PendingPicture {
  std::uint64_t view = 0;
  std::uint64_t image = 0;
  bool dropped = false;
};

struct AwaitedPicture {
  std::uint64_t view = 0;
  int history = -1;
  bool bloom = false;
};

struct PostDevice {
  bool tried = false;
  std::string refused;
  PostShared shared;
  std::vector<VkPipelineLayout> layouts;
};

struct JoinedDraw {
  VkPipeline twin = VK_NULL_HANDLE;
  VkPipeline plain = VK_NULL_HANDLE;
  VkPipelineLayout layout = VK_NULL_HANDLE;
  VkDescriptorSet pictures = VK_NULL_HANDLE;
  std::uint32_t set = 0;
  std::uint32_t offsets = 0;
  std::uint32_t offset = 0;
};

struct Recording {
  VkCommandBuffer commands = VK_NULL_HANDLE;
  std::uint64_t textures = 0;
  VkPipeline armed = VK_NULL_HANDLE;
  VkRenderPass pass = VK_NULL_HANDLE;
  VkFramebuffer frame = VK_NULL_HANDLE;
  const unsigned char* scene = nullptr;
  std::uint64_t scene_memory = 0;
  VkImage depth = VK_NULL_HANDLE;
  VkImageLayout depth_layout = VK_IMAGE_LAYOUT_UNDEFINED;
  bool depth_lent = false;
  VkDescriptorSet globals_set = VK_NULL_HANDLE;
  VkPipelineLayout globals_layout = VK_NULL_HANDLE;
  std::uint32_t globals_offset = 0;
  bool sky_in_pass = false;
  VkExtent2D scene_extent{};
};

struct TwinPlan {
  std::uint32_t index = 0;
  std::vector<VkPipelineShaderStageCreateInfo> stages;
  std::vector<VkPipelineShaderStageCreateInfo> weather_stages[3];
  std::uint64_t look_number = 0;
  VkPipelineLayout layout = VK_NULL_HANDLE;
  std::uint32_t set = 0;
  std::string label;
  std::string shaders;
};

constexpr std::size_t kMostJoinedPictures = 6;
constexpr std::size_t kSceneLayoutSlots = 1024;
constexpr std::uint64_t kSlotLeft = 1;
constexpr std::size_t kMostLitBlocks = 64;
constexpr std::size_t kAmbientAt = 208;
constexpr std::size_t kSkyAmbientAt = 224;
constexpr std::size_t kLampColourAt = 240;
constexpr std::size_t kAmbientNoCubeAt = 512;
constexpr std::size_t kAmbientCubeEnd = 736;
constexpr std::size_t kMostDepthSets = 4;
constexpr int kWeatherSkyBinds = 6;
constexpr std::size_t kMostSetPictures = 1u << 16;
constexpr std::size_t kTemplateSlots = 256;
constexpr std::uint64_t kNoOffset = ~0ull;
constexpr int kWaitsBeforeSaying = 240;
constexpr std::size_t kKeptSlots = 4096;
constexpr std::chrono::seconds kRetiredFor{5};
constexpr const char* kEditedModule = "last pass ";

struct TemplateSlot {
  std::atomic<std::uint64_t> key{0};
  std::atomic<std::uint64_t> offset{kNoOffset};
};

struct SkyPipeline {
  VkPipelineLayout layout = VK_NULL_HANDLE;
  VkDescriptorSet pictures = VK_NULL_HANDLE;
  VkShaderStageFlags picture_stages = 0;
  std::string label;
  bool scene_values = false;
  bool drawn = false;
  bool main_view = false;
  bool watched = false;
};

struct SetBuffer {
  VkBuffer buffer = VK_NULL_HANDLE;
  VkDeviceSize offset = 0;
  VkDeviceSize range = 0;
};

struct BufferPlace {
  VkDeviceMemory memory = VK_NULL_HANDLE;
  VkDeviceSize offset = 0;
};

struct MemoryMap {
  unsigned char* data = nullptr;
  VkDeviceSize offset = 0;
  VkDeviceSize size = 0;
};

struct TemplateFirst {
  std::size_t offset = 0;
};

struct OwnSet {
  VkDescriptorSetLayout layout = VK_NULL_HANDLE;
  VkDescriptorSet set = VK_NULL_HANDLE;
};

struct DeviceInfo {
  VkPhysicalDevice physical = VK_NULL_HANDLE;
  VkPhysicalDeviceMemoryProperties memory{};
  std::vector<VkQueueFlags> families;
  bool tried = false;
  std::string refused;
  VkImage image = VK_NULL_HANDLE;
  VkDeviceMemory image_memory = VK_NULL_HANDLE;
  VkImageView view = VK_NULL_HANDLE;
  VkSampler sampler = VK_NULL_HANDLE;
  VkDescriptorPool pool = VK_NULL_HANDLE;
  std::map<VkShaderStageFlags, OwnSet> sets;
  VkBuffer staging = VK_NULL_HANDLE;
  VkDeviceMemory staging_memory = VK_NULL_HANDLE;
  VkCommandPool upload_pool = VK_NULL_HANDLE;
  VkFence upload_fence = VK_NULL_HANDLE;
  std::uint32_t size = 0;
  std::uint32_t layers = 0;
  std::uint32_t levels = 0;
  bool upload_pending = false;
};

struct QueueInfo {
  VkDevice device = VK_NULL_HANDLE;
  std::uint32_t family = 0;
};

struct LitBlock {
  float lamp[3] = {0.0f, 0.0f, 0.0f};
  float ambient[3] = {0.0f, 0.0f, 0.0f};
  float sky[3] = {0.0f, 0.0f, 0.0f};
};

struct Tenure {
  VkPipelineLayout layout = VK_NULL_HANDLE;
  VkDescriptorSet pictures = VK_NULL_HANDLE;
  VkShaderStageFlags picture_stages = 0;
  bool scene_values = false;
  bool main_view = false;
};

struct TracedImage {
  VkFormat format = VK_FORMAT_UNDEFINED;
  VkExtent2D extent{};
  int samples = 1;
  VkImageUsageFlags usage = 0;
};

struct TracedValues {
  std::uint64_t memory = 0;
  const unsigned char* at = nullptr;
  int call = 0;
  unsigned char copy[328] = {};
};

struct KeptStage {
  std::string entry;
  VkSpecializationInfo specialization{};
  std::vector<VkSpecializationMapEntry> entries;
  std::vector<unsigned char> data;
};

// What one of Roblox's pipelines was made from, so that it can be made again with other effects while the game runs.
struct KeptPipeline {
  VkDevice device = VK_NULL_HANDLE;
  VkGraphicsPipelineCreateInfo info{};
  std::vector<VkPipelineShaderStageCreateInfo> stages;
  std::vector<KeptStage> stage_data;
  VkPipelineVertexInputStateCreateInfo vertex_input{};
  std::vector<VkVertexInputBindingDescription> vertex_bindings;
  std::vector<VkVertexInputAttributeDescription> vertex_attributes;
  VkPipelineInputAssemblyStateCreateInfo input_assembly{};
  VkPipelineViewportStateCreateInfo viewport{};
  std::vector<VkViewport> viewports;
  std::vector<VkRect2D> scissors;
  VkPipelineRasterizationStateCreateInfo rasterization{};
  VkPipelineMultisampleStateCreateInfo multisample{};
  std::vector<VkSampleMask> sample_mask;
  VkPipelineDepthStencilStateCreateInfo depth_stencil{};
  VkPipelineColorBlendStateCreateInfo blend{};
  std::vector<VkPipelineColorBlendAttachmentState> blend_attachments;
  VkPipelineDynamicStateCreateInfo dynamic{};
  std::vector<VkDynamicState> dynamic_states;
  std::uint64_t look_number = 0;
  VkPipeline changed = VK_NULL_HANDLE;
};

struct Held {
  VkDevice device = VK_NULL_HANDLE;
  int count = 0;
  bool let_go = false;
};

struct Retired {
  std::chrono::steady_clock::time_point since;
  VkDevice device = VK_NULL_HANDLE;
  std::vector<VkPipeline> pipelines;
  std::vector<VkShaderModule> modules;
  std::vector<PostDevice> post;
  std::vector<PostPictures> pictures;
};

struct Shaders {
  std::mutex mutex;
  bool trace = false;
  bool hide_interface = false;
  bool keep_interface_boxes = false;
  ShaderLook look;
  std::unordered_map<std::uint64_t, std::vector<std::uint32_t>> last_pass_code;
  std::map<std::string, LastPassDone> edited;
  std::unordered_map<std::uint64_t, std::string> pipeline_labels;
  std::unordered_map<std::uint64_t, std::vector<std::uint64_t>> bound;
  std::set<std::string> bind_orders;
  std::string sky;
  std::string classic_changed;
  std::string atmosphere_changed;
  std::chrono::steady_clock::time_point start = std::chrono::steady_clock::now();
  std::uint32_t map_size = kSkyMapSize;
  std::shared_future<std::shared_ptr<const SkyMaps>> maps;
  std::map<CodeKey, std::string> names;
  std::unordered_map<std::uint64_t, std::string> meanings;
  std::unordered_map<std::uint64_t, std::string> modules;
  std::unordered_map<std::uint64_t, SetShape> set_layouts;
  std::unordered_map<std::uint64_t, LayoutInfo> layouts;
  std::unordered_map<std::uint64_t, SkyPipeline> sky_pipelines;
  std::unordered_map<std::uint64_t, DeviceInfo> devices;
  std::unordered_map<std::uint64_t, QueueInfo> queues;
  std::unordered_map<std::uint64_t, Tenure> tenures;
  std::unordered_map<std::uint64_t, SetBuffer> set_buffers;
  std::unordered_map<std::uint64_t, BufferPlace> buffer_places;
  std::unordered_map<std::uint64_t, MemoryMap> memory_maps;
  std::unordered_map<std::uint64_t, TemplateFirst> templates;
  float fog[3] = {0.0f, 0.0f, 0.0f};
  std::map<std::pair<std::uint64_t, std::string>, VkShaderModule> own_modules;
  std::set<std::string> said;
  std::unordered_map<std::uint64_t, int> set_ids;
  std::map<std::string, int> set_shapes;
  std::map<std::string, int> layout_shapes;
  std::set<std::string> pipeline_shapes;
  int traced_updates = 0;
  double clock_rate = 1.0;
  std::unordered_map<std::uint64_t, TargetImage> target_images;
  std::unordered_map<std::uint64_t, TargetView> target_views;
  std::unordered_map<std::uint64_t, SetPicture> set_pictures;
  std::unordered_map<std::uint64_t, std::vector<std::uint64_t>> frames;
  std::unordered_map<std::uint64_t, Twin> twins;
  std::unordered_map<std::uint64_t, VkPipelineLayout> join_layouts;
  std::unordered_map<std::uint64_t, PostDevice> post;
  std::unordered_map<std::uint64_t, JoinedPictures> joined;
  std::unordered_map<std::uint64_t, std::vector<PendingPicture>> pending;
  std::unordered_map<std::uint64_t, std::vector<AwaitedPicture>> awaiting;
  std::set<std::uint64_t> secondary;
  std::unordered_map<std::uint64_t, TracedImage> traced_images;
  std::unordered_map<std::uint64_t, std::uint64_t> traced_views;
  std::unordered_map<std::uint64_t, int> pass_ids;
  std::map<std::string, int> pass_shapes;
  std::unordered_map<std::uint64_t, int> frame_ids;
  std::map<std::string, int> frame_shapes;
  std::set<std::string> image_shapes;
  std::unordered_map<std::uint64_t, TracedValues> traced_values;
  std::map<std::string, int> value_checks;
  int scene_calls = 0;
  WeatherKind weather = WeatherKind::kNone;
  bool weather_depth = true;
  std::unordered_map<std::uint64_t, PassInfo> passes;
  std::unordered_map<std::uint64_t, std::uint64_t> frame_depths;
  std::unordered_map<std::uint64_t, DepthImage> depth_images;
  std::unordered_map<std::uint64_t, std::uint64_t> depth_views;
  std::uint32_t weather_slot = 0;
  int sky_binds = 0;
  int binds_since_weather = kWeatherSkyBinds;
  bool scene_on = false;
  bool depth_wanted = false;
  bool fog_known = false;
  bool everywhere = false;
  bool live_controls = false;
  SkyLight light_match;
  std::unordered_map<std::uint64_t, VkExtent2D> frame_extents;
  std::unordered_map<const unsigned char*, LitBlock> lit_blocks;
  std::set<std::uint64_t> own_images;
  std::set<std::uint64_t> own_views;
  std::set<std::uint64_t> shown_frames;
  std::uint64_t shown_steps = 0;
  std::uint64_t look_number = 1;
  std::unordered_map<std::uint64_t, std::unique_ptr<KeptPipeline>> kept;
  std::unordered_map<std::uint64_t, Held> held_modules;
  std::unordered_map<std::uint64_t, Held> held_layouts;
  std::unordered_map<std::uint64_t, Held> held_passes;
  std::vector<Retired> retired;
  int other_steps = 0;
};

std::atomic<bool> g_active{false};
std::atomic<bool> g_clock_wanted{false};
std::atomic<bool> g_upload_pending{false};
std::atomic<bool> g_fog_wanted{false};
std::atomic<std::uint64_t> g_templates{0};
std::atomic<bool> g_trace{false};
std::atomic<std::uint64_t> g_template_updates{0};
std::atomic<std::uint64_t> g_template_names{0};
std::atomic<std::uint64_t> g_bloom{0};
std::atomic<std::uint64_t> g_tenures{0};
std::atomic<bool> g_join{false};
std::atomic<bool> g_weather{false};
std::atomic<bool> g_scene_watch{false};
std::atomic<bool> g_in_game{true};
std::atomic<bool> g_live{false};
std::atomic<std::uint64_t> g_kept_bits[kKeptSlots / 64];
std::mutex g_renew_mutex;
std::atomic<bool> g_values{false};
std::atomic<std::uint64_t> g_scene_layouts[kSceneLayoutSlots];
std::atomic<std::uint64_t> g_twins{0};
std::atomic<std::uint64_t> g_pending{0};
std::atomic<std::uint64_t> g_awaiting{0};
std::atomic<std::uint64_t> g_secondary{0};
std::atomic<std::uint64_t> g_view_bits[16];
TemplateSlot g_picture_templates[kTemplateSlots];
thread_local Recording t_recordings[4];
thread_local unsigned t_recording_turn = 0;

Shaders& State() {
  static Shaders* state = new Shaders();
  return *state;
}

template <typename Handle>
std::uint64_t Key(Handle handle) {
  return static_cast<std::uint64_t>(reinterpret_cast<std::uintptr_t>(handle));
}

std::uint64_t BloomBit(std::uint64_t key) { return 1ull << ((key * 0x9E3779B97F4A7C15ull) >> 58); }

std::size_t SceneLayoutSlot(std::uint64_t key) { return static_cast<std::size_t>((key * 0x9E3779B97F4A7C15ull) >> 54); }

bool IsSceneLayout(std::uint64_t key) {
  std::size_t at = SceneLayoutSlot(key);
  for (std::size_t probe = 0; probe < kSceneLayoutSlots; ++probe, at = (at + 1) % kSceneLayoutSlots) {
    const std::uint64_t held = g_scene_layouts[at].load(std::memory_order_acquire);
    if (held == 0) return false;
    if (held == key) return true;
  }
  return false;
}

void NameSceneLayout(std::uint64_t key) {
  if (key <= kSlotLeft || IsSceneLayout(key)) return;
  std::size_t at = SceneLayoutSlot(key);
  for (std::size_t probe = 0; probe < kSceneLayoutSlots; ++probe, at = (at + 1) % kSceneLayoutSlots) {
    const std::uint64_t held = g_scene_layouts[at].load(std::memory_order_relaxed);
    if (held != 0 && held != kSlotLeft) continue;
    g_scene_layouts[at].store(key, std::memory_order_release);
    return;
  }
}

void ForgetSceneLayout(std::uint64_t key) {
  std::size_t at = SceneLayoutSlot(key);
  for (std::size_t probe = 0; probe < kSceneLayoutSlots; ++probe, at = (at + 1) % kSceneLayoutSlots) {
    const std::uint64_t held = g_scene_layouts[at].load(std::memory_order_relaxed);
    if (held == 0) return;
    if (held != key) continue;
    g_scene_layouts[at].store(kSlotLeft, std::memory_order_release);
    return;
  }
}

void RebuildBloomLocked(Shaders& state) {
  std::uint64_t bloom = 0;
  for (const auto& pipeline : state.sky_pipelines) bloom |= BloomBit(pipeline.first);
  g_bloom.store(bloom, std::memory_order_release);
}

void RebuildTenuresLocked(Shaders& state) {
  std::uint64_t bloom = 0;
  for (const auto& tenure : state.tenures) bloom |= BloomBit(tenure.first);
  g_tenures.store(bloom, std::memory_order_release);
}

void RebuildTemplatesLocked(Shaders& state) {
  std::uint64_t bloom = 0;
  for (const auto& item : state.templates) bloom |= BloomBit(item.first);
  g_templates.store(bloom, std::memory_order_release);
}

void SayOnceLocked(Shaders& state, const std::string& line) {
  if (state.said.size() < 64 && state.said.insert(line).second) Log("%s", line.c_str());
}

std::string SceneTag(const Shaders& state) {
  if (state.weather == WeatherKind::kNone) return "shaders: the scene's shading";
  return std::string("weather: ") + WeatherName(state.weather);
}

std::string Stages(VkShaderStageFlags flags) {
  std::string text;
  if ((flags & VK_SHADER_STAGE_VERTEX_BIT) != 0) text.push_back('V');
  if ((flags & VK_SHADER_STAGE_FRAGMENT_BIT) != 0) text.push_back('F');
  if ((flags & VK_SHADER_STAGE_COMPUTE_BIT) != 0) text.push_back('C');
  if ((flags & ~(VK_SHADER_STAGE_VERTEX_BIT | VK_SHADER_STAGE_FRAGMENT_BIT | VK_SHADER_STAGE_COMPUTE_BIT)) != 0) {
    text.push_back('+');
  }
  return text;
}

const SkyBinding* FindBinding(const std::vector<SkyBinding>& bindings, std::uint32_t binding) {
  for (const SkyBinding& item : bindings) {
    if (item.binding == binding) return &item;
  }
  return nullptr;
}

bool IsUniformBuffer(VkDescriptorType type) {
  return type == VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER || type == VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC;
}

VkShaderModule OwnModuleLocked(Shaders& state, VkDevice device, const std::string& name) {
  const auto key = std::make_pair(Key(device), name);
  const auto known = state.own_modules.find(key);
  if (known != state.own_modules.end()) return known->second;
  const SkyShaderCode code = FindSkyShader(name);
  VkShaderModule module = VK_NULL_HANDLE;
  if (code.words != nullptr) {
    VkShaderModuleCreateInfo info{};
    info.sType = VK_STRUCTURE_TYPE_SHADER_MODULE_CREATE_INFO;
    info.codeSize = code.bytes;
    info.pCode = code.words;
    if (RISHADE_VK_HOST(vkCreateShaderModule)(device, &info, nullptr, &module) != VK_SUCCESS) module = VK_NULL_HANDLE;
  }
  state.own_modules[key] = module;
  return module;
}

VkShaderModule EditedModuleLocked(Shaders& state, VkDevice device, VkShaderModule plain, const LastPassShape& shape,
                                  const LastPassJoin& join, int weather, const std::string& label,
                                  LastPassDone* done) {
  const std::string name = Format("%s%llx %llu %d%d %u%d%d%d", kEditedModule,
                                  static_cast<unsigned long long>(Key(plain)),
                                  static_cast<unsigned long long>(state.look_number), shape.linear ? 1 : 0,
                                  shape.whole_view ? 1 : 0, join.set, join.history ? 1 : 0, join.bloom ? 1 : 0, weather);
  const auto key = std::make_pair(Key(device), name);
  const auto known = state.own_modules.find(key);
  if (known != state.own_modules.end()) {
    *done = state.edited[name];
    return known->second;
  }
  VkShaderModule module = VK_NULL_HANDLE;
  LastPassDone made;
  std::string why;
  std::vector<std::uint32_t> words;
  const auto code = state.last_pass_code.find(Key(plain));
  if (code == state.last_pass_code.end()) {
    why = "its code was not seen when Roblox made it";
  } else if (EditLastPass(code->second.data(), code->second.size(), state.look, shape, join, &words, &made, &why)) {
    VkShaderModuleCreateInfo info{};
    info.sType = VK_STRUCTURE_TYPE_SHADER_MODULE_CREATE_INFO;
    info.codeSize = words.size() * sizeof(std::uint32_t);
    info.pCode = words.data();
    if (RISHADE_VK_HOST(vkCreateShaderModule)(device, &info, nullptr, &module) != VK_SUCCESS) {
      module = VK_NULL_HANDLE;
      why = "the graphics driver refused the changed shader";
    }
  }
  if (module == VK_NULL_HANDLE) {
    made = LastPassDone();
    if (join.Weather()) {
      SayOnceLocked(state, SceneTag(state) + " stays in the sky for " + label +
                               Format(" (kind %d): ", weather) + why);
    } else {
      SayOnceLocked(state, join.Any() ? "shaders: bloom and motion blur stay out of " + label + ": " + why
                                      : "shaders: " + label + " keeps Roblox's own code: " + why);
    }
  }
  state.own_modules[key] = module;
  state.edited[name] = made;
  *done = made;
  return module;
}

bool FindMemoryType(const VkPhysicalDeviceMemoryProperties& memory, std::uint32_t allowed, VkMemoryPropertyFlags wanted,
                    std::uint32_t* type) {
  for (std::uint32_t i = 0; i < memory.memoryTypeCount && i < VK_MAX_MEMORY_TYPES; ++i) {
    if ((allowed & (1u << i)) != 0 && (memory.memoryTypes[i].propertyFlags & wanted) == wanted) {
      *type = i;
      return true;
    }
  }
  return false;
}

void ReleaseUploadLocked(VkDevice device, DeviceInfo* info) {
  if (info->upload_fence != VK_NULL_HANDLE) RISHADE_VK_HOST(vkDestroyFence)(device, info->upload_fence, nullptr);
  if (info->upload_pool != VK_NULL_HANDLE) RISHADE_VK_HOST(vkDestroyCommandPool)(device, info->upload_pool, nullptr);
  if (info->staging != VK_NULL_HANDLE) RISHADE_VK_HOST(vkDestroyBuffer)(device, info->staging, nullptr);
  if (info->staging_memory != VK_NULL_HANDLE) RISHADE_VK_HOST(vkFreeMemory)(device, info->staging_memory, nullptr);
  info->upload_fence = VK_NULL_HANDLE;
  info->upload_pool = VK_NULL_HANDLE;
  info->staging = VK_NULL_HANDLE;
  info->staging_memory = VK_NULL_HANDLE;
  info->upload_pending = false;
}

void ReleaseMapsLocked(VkDevice device, DeviceInfo* info) {
  ReleaseUploadLocked(device, info);
  for (const auto& own : info->sets) {
    if (own.second.layout != VK_NULL_HANDLE) {
      RISHADE_VK_HOST(vkDestroyDescriptorSetLayout)(device, own.second.layout, nullptr);
    }
  }
  info->sets.clear();
  if (info->pool != VK_NULL_HANDLE) RISHADE_VK_HOST(vkDestroyDescriptorPool)(device, info->pool, nullptr);
  if (info->sampler != VK_NULL_HANDLE) RISHADE_VK_HOST(vkDestroySampler)(device, info->sampler, nullptr);
  if (info->view != VK_NULL_HANDLE) RISHADE_VK_HOST(vkDestroyImageView)(device, info->view, nullptr);
  if (info->image != VK_NULL_HANDLE) RISHADE_VK_HOST(vkDestroyImage)(device, info->image, nullptr);
  if (info->image_memory != VK_NULL_HANDLE) RISHADE_VK_HOST(vkFreeMemory)(device, info->image_memory, nullptr);
  info->pool = VK_NULL_HANDLE;
  info->sampler = VK_NULL_HANDLE;
  info->view = VK_NULL_HANDLE;
  info->image = VK_NULL_HANDLE;
  info->image_memory = VK_NULL_HANDLE;
}

void NoteUploadsLocked(Shaders& state) {
  bool pending = false;
  for (const auto& device : state.devices) pending = pending || device.second.upload_pending;
  g_upload_pending.store(pending, std::memory_order_release);
}

bool MakeMapsLocked(Shaders& state, VkDevice device, DeviceInfo* info) {
  if (info->tried) return info->refused.empty();
  info->tried = true;
  std::shared_ptr<const SkyMaps> maps;
  try {
    if (state.maps.valid()) maps = state.maps.get();
    if (maps == nullptr) maps = std::make_shared<const SkyMaps>(GenerateSkyMaps(state.map_size));
  } catch (const std::exception&) {
    maps.reset();
  }
  if (maps == nullptr || maps->pixels.empty() || maps->levels == 0 || maps->layers == 0) {
    info->refused = "its pictures could not be made";
    return false;
  }
  const auto refuse = [device, info](const char* what, VkResult result) {
    ReleaseMapsLocked(device, info);
    info->refused = Format("the graphics driver did not make %s (result %d)", what, static_cast<int>(result));
    return false;
  };

  VkImageCreateInfo image{};
  image.sType = VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO;
  image.imageType = VK_IMAGE_TYPE_2D;
  image.format = VK_FORMAT_R8G8B8A8_UNORM;
  image.extent = VkExtent3D{maps->size, maps->size, 1};
  image.mipLevels = maps->levels;
  image.arrayLayers = maps->layers;
  image.samples = VK_SAMPLE_COUNT_1_BIT;
  image.tiling = VK_IMAGE_TILING_OPTIMAL;
  image.usage = VK_IMAGE_USAGE_SAMPLED_BIT | VK_IMAGE_USAGE_TRANSFER_DST_BIT;
  image.sharingMode = VK_SHARING_MODE_EXCLUSIVE;
  image.initialLayout = VK_IMAGE_LAYOUT_UNDEFINED;
  VkResult result = RISHADE_VK_HOST(vkCreateImage)(device, &image, nullptr, &info->image);
  if (result != VK_SUCCESS) return refuse("the sky's pictures", result);

  VkMemoryRequirements needs{};
  RISHADE_VK_HOST(vkGetImageMemoryRequirements)(device, info->image, &needs);
  VkMemoryAllocateInfo allocate{};
  allocate.sType = VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO;
  allocate.allocationSize = needs.size;
  if (!FindMemoryType(info->memory, needs.memoryTypeBits, VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT,
                      &allocate.memoryTypeIndex) &&
      !FindMemoryType(info->memory, needs.memoryTypeBits, 0, &allocate.memoryTypeIndex)) {
    return refuse("room for the sky's pictures", VK_ERROR_OUT_OF_DEVICE_MEMORY);
  }
  result = RISHADE_VK_HOST(vkAllocateMemory)(device, &allocate, nullptr, &info->image_memory);
  if (result != VK_SUCCESS) return refuse("room for the sky's pictures", result);
  result = RISHADE_VK_HOST(vkBindImageMemory)(device, info->image, info->image_memory, 0);
  if (result != VK_SUCCESS) return refuse("room for the sky's pictures", result);

  VkImageViewCreateInfo view{};
  view.sType = VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO;
  view.image = info->image;
  view.viewType = VK_IMAGE_VIEW_TYPE_2D_ARRAY;
  view.format = image.format;
  view.subresourceRange = VkImageSubresourceRange{VK_IMAGE_ASPECT_COLOR_BIT, 0, maps->levels, 0, maps->layers};
  result = RISHADE_VK_HOST(vkCreateImageView)(device, &view, nullptr, &info->view);
  if (result != VK_SUCCESS) return refuse("a view of the sky's pictures", result);

  VkSamplerCreateInfo sampler{};
  sampler.sType = VK_STRUCTURE_TYPE_SAMPLER_CREATE_INFO;
  sampler.magFilter = VK_FILTER_LINEAR;
  sampler.minFilter = VK_FILTER_LINEAR;
  sampler.mipmapMode = VK_SAMPLER_MIPMAP_MODE_LINEAR;
  sampler.addressModeU = VK_SAMPLER_ADDRESS_MODE_REPEAT;
  sampler.addressModeV = VK_SAMPLER_ADDRESS_MODE_REPEAT;
  sampler.addressModeW = VK_SAMPLER_ADDRESS_MODE_REPEAT;
  sampler.maxAnisotropy = 1.0f;
  sampler.maxLod = VK_LOD_CLAMP_NONE;
  result = RISHADE_VK_HOST(vkCreateSampler)(device, &sampler, nullptr, &info->sampler);
  if (result != VK_SUCCESS) return refuse("a sampler for the sky's pictures", result);

  const VkDescriptorPoolSize pool_size{VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER, kMostOwnSets};
  VkDescriptorPoolCreateInfo pool{};
  pool.sType = VK_STRUCTURE_TYPE_DESCRIPTOR_POOL_CREATE_INFO;
  pool.maxSets = kMostOwnSets;
  pool.poolSizeCount = 1;
  pool.pPoolSizes = &pool_size;
  result = RISHADE_VK_HOST(vkCreateDescriptorPool)(device, &pool, nullptr, &info->pool);
  if (result != VK_SUCCESS) return refuse("a place for the sky's picture sets", result);

  VkBufferCreateInfo buffer{};
  buffer.sType = VK_STRUCTURE_TYPE_BUFFER_CREATE_INFO;
  buffer.size = maps->pixels.size();
  buffer.usage = VK_BUFFER_USAGE_TRANSFER_SRC_BIT;
  buffer.sharingMode = VK_SHARING_MODE_EXCLUSIVE;
  result = RISHADE_VK_HOST(vkCreateBuffer)(device, &buffer, nullptr, &info->staging);
  if (result != VK_SUCCESS) return refuse("a buffer for the sky's pictures", result);
  RISHADE_VK_HOST(vkGetBufferMemoryRequirements)(device, info->staging, &needs);
  allocate.allocationSize = needs.size;
  bool coherent = true;
  if (!FindMemoryType(info->memory, needs.memoryTypeBits,
                      VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT | VK_MEMORY_PROPERTY_HOST_COHERENT_BIT,
                      &allocate.memoryTypeIndex)) {
    coherent = false;
    if (!FindMemoryType(info->memory, needs.memoryTypeBits, VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT,
                        &allocate.memoryTypeIndex)) {
      return refuse("a buffer for the sky's pictures", VK_ERROR_OUT_OF_HOST_MEMORY);
    }
  }
  result = RISHADE_VK_HOST(vkAllocateMemory)(device, &allocate, nullptr, &info->staging_memory);
  if (result != VK_SUCCESS) return refuse("a buffer for the sky's pictures", result);
  result = RISHADE_VK_HOST(vkBindBufferMemory)(device, info->staging, info->staging_memory, 0);
  if (result != VK_SUCCESS) return refuse("a buffer for the sky's pictures", result);
  void* mapped = nullptr;
  result = RISHADE_VK_HOST(vkMapMemory)(device, info->staging_memory, 0, VK_WHOLE_SIZE, 0, &mapped);
  if (result != VK_SUCCESS || mapped == nullptr) return refuse("a buffer for the sky's pictures", result);
  std::memcpy(mapped, maps->pixels.data(), maps->pixels.size());
  if (!coherent) {
    VkMappedMemoryRange range{};
    range.sType = VK_STRUCTURE_TYPE_MAPPED_MEMORY_RANGE;
    range.memory = info->staging_memory;
    range.size = VK_WHOLE_SIZE;
    RISHADE_VK_HOST(vkFlushMappedMemoryRanges)(device, 1, &range);
  }
  RISHADE_VK_HOST(vkUnmapMemory)(device, info->staging_memory);

  info->size = maps->size;
  info->layers = maps->layers;
  info->levels = maps->levels;
  info->upload_pending = true;
  NoteUploadsLocked(state);
  Log("sky: %s draws from RiShade's own pictures (%u x %u, %u layers)", state.sky.c_str(), info->size, info->size,
      info->layers);
  return true;
}

VkDescriptorSet OwnSetLocked(VkDevice device, DeviceInfo* info, VkShaderStageFlags stages) {
  const auto known = info->sets.find(stages);
  if (known != info->sets.end()) return known->second.set;
  if (info->sets.size() >= kMostOwnSets) return VK_NULL_HANDLE;
  OwnSet own;
  const VkDescriptorSetLayoutBinding binding{0, VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER, 1, stages, nullptr};
  VkDescriptorSetLayoutCreateInfo layout{};
  layout.sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_LAYOUT_CREATE_INFO;
  layout.bindingCount = 1;
  layout.pBindings = &binding;
  if (RISHADE_VK_HOST(vkCreateDescriptorSetLayout)(device, &layout, nullptr, &own.layout) != VK_SUCCESS) {
    return VK_NULL_HANDLE;
  }
  VkDescriptorSetAllocateInfo allocate{};
  allocate.sType = VK_STRUCTURE_TYPE_DESCRIPTOR_SET_ALLOCATE_INFO;
  allocate.descriptorPool = info->pool;
  allocate.descriptorSetCount = 1;
  allocate.pSetLayouts = &own.layout;
  if (RISHADE_VK_HOST(vkAllocateDescriptorSets)(device, &allocate, &own.set) != VK_SUCCESS || own.set == VK_NULL_HANDLE) {
    RISHADE_VK_HOST(vkDestroyDescriptorSetLayout)(device, own.layout, nullptr);
    return VK_NULL_HANDLE;
  }
  const VkDescriptorImageInfo picture{info->sampler, info->view, VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL};
  VkWriteDescriptorSet write{};
  write.sType = VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET;
  write.dstSet = own.set;
  write.descriptorCount = 1;
  write.descriptorType = VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER;
  write.pImageInfo = &picture;
  RISHADE_VK_HOST(vkUpdateDescriptorSets)(device, 1, &write, 0, nullptr);
  info->sets[stages] = own;
  return own.set;
}

std::string UploadMapsLocked(VkDevice device, VkQueue queue, std::uint32_t family, DeviceInfo* info) {
  const auto failed = [device, info](const char* what, VkResult result) {
    ReleaseUploadLocked(device, info);
    return Format("%s (result %d)", what, static_cast<int>(result));
  };
  VkCommandPoolCreateInfo pool{};
  pool.sType = VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO;
  pool.flags = VK_COMMAND_POOL_CREATE_TRANSIENT_BIT;
  pool.queueFamilyIndex = family;
  VkResult result = RISHADE_VK_HOST(vkCreateCommandPool)(device, &pool, nullptr, &info->upload_pool);
  if (result != VK_SUCCESS) return failed("no command pool", result);
  VkCommandBufferAllocateInfo allocate{};
  allocate.sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO;
  allocate.commandPool = info->upload_pool;
  allocate.level = VK_COMMAND_BUFFER_LEVEL_PRIMARY;
  allocate.commandBufferCount = 1;
  VkCommandBuffer commands = VK_NULL_HANDLE;
  result = RISHADE_VK_HOST(vkAllocateCommandBuffers)(device, &allocate, &commands);
  if (result != VK_SUCCESS || commands == VK_NULL_HANDLE) return failed("no command buffer", result);
  result = RegisterWithLoader(device, commands);
  if (result != VK_SUCCESS) return failed("the command buffer was not registered", result);
  VkCommandBufferBeginInfo begin{};
  begin.sType = VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO;
  begin.flags = VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT;
  result = RISHADE_VK_HOST(vkBeginCommandBuffer)(commands, &begin);
  if (result != VK_SUCCESS) return failed("the command buffer did not start", result);

  VkImageMemoryBarrier barrier{};
  barrier.sType = VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER;
  barrier.dstAccessMask = VK_ACCESS_TRANSFER_WRITE_BIT;
  barrier.oldLayout = VK_IMAGE_LAYOUT_UNDEFINED;
  barrier.newLayout = VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL;
  barrier.srcQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
  barrier.dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
  barrier.image = info->image;
  barrier.subresourceRange = VkImageSubresourceRange{VK_IMAGE_ASPECT_COLOR_BIT, 0, info->levels, 0, info->layers};
  RISHADE_VK_HOST(vkCmdPipelineBarrier)(commands, VK_PIPELINE_STAGE_TOP_OF_PIPE_BIT, VK_PIPELINE_STAGE_TRANSFER_BIT, 0, 0,
                                       nullptr, 0, nullptr, 1, &barrier);
  std::vector<VkBufferImageCopy> regions;
  VkDeviceSize offset = 0;
  for (std::uint32_t level = 0; level < info->levels; ++level) {
    const std::uint32_t extent = std::max<std::uint32_t>(1, info->size >> level);
    VkBufferImageCopy region{};
    region.bufferOffset = offset;
    region.imageSubresource = VkImageSubresourceLayers{VK_IMAGE_ASPECT_COLOR_BIT, level, 0, info->layers};
    region.imageExtent = VkExtent3D{extent, extent, 1};
    regions.push_back(region);
    offset += static_cast<VkDeviceSize>(extent) * extent * 4 * info->layers;
  }
  RISHADE_VK_HOST(vkCmdCopyBufferToImage)(commands, info->staging, info->image, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL,
                                         static_cast<std::uint32_t>(regions.size()), regions.data());
  barrier.srcAccessMask = VK_ACCESS_TRANSFER_WRITE_BIT;
  barrier.dstAccessMask = VK_ACCESS_SHADER_READ_BIT;
  barrier.oldLayout = VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL;
  barrier.newLayout = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;
  RISHADE_VK_HOST(vkCmdPipelineBarrier)(commands, VK_PIPELINE_STAGE_TRANSFER_BIT, VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT,
                                       0, 0, nullptr, 0, nullptr, 1, &barrier);
  result = RISHADE_VK_HOST(vkEndCommandBuffer)(commands);
  if (result != VK_SUCCESS) return failed("the command buffer did not end", result);
  VkFenceCreateInfo fence{};
  fence.sType = VK_STRUCTURE_TYPE_FENCE_CREATE_INFO;
  result = RISHADE_VK_HOST(vkCreateFence)(device, &fence, nullptr, &info->upload_fence);
  if (result != VK_SUCCESS) return failed("no fence", result);
  VkSubmitInfo submit{};
  submit.sType = VK_STRUCTURE_TYPE_SUBMIT_INFO;
  submit.commandBufferCount = 1;
  submit.pCommandBuffers = &commands;
  result = RISHADE_VK_HOST(vkQueueSubmit)(queue, 1, &submit, info->upload_fence);
  if (result != VK_SUCCESS) return failed("the graphics card did not take them", result);
  result = RISHADE_VK_HOST(vkWaitForFences)(device, 1, &info->upload_fence, VK_TRUE, kUploadWaitNanoseconds);
  if (result != VK_SUCCESS) {
    info->upload_pending = false;
    return Format("the graphics card did not finish taking them (result %d)", static_cast<int>(result));
  }
  ReleaseUploadLocked(device, info);
  return {};
}

template <typename Map>
std::uint64_t BloomOfKeys(const Map& map) {
  std::uint64_t bits = 0;
  for (const auto& item : map) bits |= BloomBit(item.first);
  return bits;
}

std::size_t ViewSlot(std::uint64_t key) { return static_cast<std::size_t>((key * 0x9E3779B97F4A7C15ull) >> 54); }

bool ViewMayBeTarget(std::uint64_t key) {
  const std::size_t slot = ViewSlot(key);
  return (g_view_bits[slot >> 6].load(std::memory_order_relaxed) & (1ull << (slot & 63))) != 0;
}

void RebuildViewBitsLocked(Shaders& state) {
  std::uint64_t bits[std::size(g_view_bits)] = {};
  for (const auto& view : state.target_views) {
    const std::size_t slot = ViewSlot(view.first);
    bits[slot >> 6] |= 1ull << (slot & 63);
  }
  for (std::size_t i = 0; i < std::size(g_view_bits); ++i) g_view_bits[i].store(bits[i], std::memory_order_release);
}

std::size_t TemplateSlotOf(std::uint64_t key) { return static_cast<std::size_t>((key * 0x9E3779B97F4A7C15ull) >> 56); }

void NamePictureTemplateLocked(std::uint64_t key, std::uint64_t offset) {
  std::size_t at = TemplateSlotOf(key);
  for (std::size_t probe = 0; probe < kTemplateSlots; ++probe, at = (at + 1) % kTemplateSlots) {
    const std::uint64_t held = g_picture_templates[at].key.load(std::memory_order_relaxed);
    if (held != 0 && held != key) continue;
    if (held == 0 && offset == kNoOffset) return;
    g_picture_templates[at].offset.store(offset, std::memory_order_release);
    g_picture_templates[at].key.store(key, std::memory_order_release);
    return;
  }
}

std::uint64_t PictureTemplateOffset(std::uint64_t key) {
  std::size_t at = TemplateSlotOf(key);
  for (std::size_t probe = 0; probe < kTemplateSlots; ++probe, at = (at + 1) % kTemplateSlots) {
    const std::uint64_t held = g_picture_templates[at].key.load(std::memory_order_acquire);
    if (held == 0) return kNoOffset;
    if (held == key) return g_picture_templates[at].offset.load(std::memory_order_acquire);
  }
  return kNoOffset;
}

Recording* FindRecording(VkCommandBuffer commands) {
  for (Recording& recording : t_recordings) {
    if (recording.commands == commands) return &recording;
  }
  return nullptr;
}

Recording& RecordingFor(VkCommandBuffer commands) {
  if (Recording* known = FindRecording(commands)) return *known;
  Recording& fresh = t_recordings[t_recording_turn++ % std::size(t_recordings)];
  fresh = Recording{commands, 0, VK_NULL_HANDLE};
  return fresh;
}

PostVk HostPost() {
  PostVk host;
#define X(name) host.name = RISHADE_VK_HOST(vk##name);
  RISHADE_POST_FUNCTIONS(X)
#undef X
  return host;
}

void NameSetPictureLocked(Shaders& state, VkDescriptorSet set, const VkDescriptorImageInfo& info) {
  if (state.target_views.count(Key(info.imageView)) == 0) return;
  const std::uint64_t key = Key(set);
  if (state.set_pictures.size() >= kMostSetPictures && state.set_pictures.count(key) == 0) return;
  state.set_pictures[key] = SetPicture{info.imageView, info.imageLayout};
}

bool DepthFormat(VkFormat format) {
  return format == VK_FORMAT_D16_UNORM || format == VK_FORMAT_X8_D24_UNORM_PACK32 || format == VK_FORMAT_D32_SFLOAT ||
         format == VK_FORMAT_D16_UNORM_S8_UINT || format == VK_FORMAT_D24_UNORM_S8_UINT ||
         format == VK_FORMAT_D32_SFLOAT_S8_UINT;
}

VkImageAspectFlags DepthAspects(VkFormat format) {
  const bool stencil = format == VK_FORMAT_D16_UNORM_S8_UINT || format == VK_FORMAT_D24_UNORM_S8_UINT ||
                       format == VK_FORMAT_D32_SFLOAT_S8_UINT;
  return VK_IMAGE_ASPECT_DEPTH_BIT | (stencil ? VK_IMAGE_ASPECT_STENCIL_BIT : 0u);
}

bool ReadableLayout(VkImageLayout layout) {
  return layout == VK_IMAGE_LAYOUT_DEPTH_STENCIL_READ_ONLY_OPTIMAL || layout == VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL ||
         layout == VK_IMAGE_LAYOUT_GENERAL || layout == VK_IMAGE_LAYOUT_READ_ONLY_OPTIMAL;
}

void MoveDepth(VkCommandBuffer commands, VkImage image, VkImageAspectFlags aspects, bool lend) {
  const VkAccessFlags drawn = VK_ACCESS_DEPTH_STENCIL_ATTACHMENT_READ_BIT | VK_ACCESS_DEPTH_STENCIL_ATTACHMENT_WRITE_BIT;
  const VkPipelineStageFlags tests = VK_PIPELINE_STAGE_EARLY_FRAGMENT_TESTS_BIT | VK_PIPELINE_STAGE_LATE_FRAGMENT_TESTS_BIT;
  VkImageMemoryBarrier barrier{};
  barrier.sType = VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER;
  barrier.srcAccessMask = lend ? drawn : VK_ACCESS_SHADER_READ_BIT;
  barrier.dstAccessMask = lend ? VK_ACCESS_SHADER_READ_BIT : drawn;
  barrier.oldLayout = lend ? VK_IMAGE_LAYOUT_DEPTH_STENCIL_ATTACHMENT_OPTIMAL : VK_IMAGE_LAYOUT_DEPTH_STENCIL_READ_ONLY_OPTIMAL;
  barrier.newLayout = lend ? VK_IMAGE_LAYOUT_DEPTH_STENCIL_READ_ONLY_OPTIMAL : VK_IMAGE_LAYOUT_DEPTH_STENCIL_ATTACHMENT_OPTIMAL;
  barrier.srcQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
  barrier.dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
  barrier.image = image;
  barrier.subresourceRange = VkImageSubresourceRange{aspects, 0, 1, 0, 1};
  RISHADE_VK_HOST(vkCmdPipelineBarrier)(commands, lend ? tests : VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT,
                                       lend ? VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT : tests, 0, 0, nullptr, 0, nullptr, 1,
                                       &barrier);
}

bool DepthAspectsOf(VkImage image, VkImageAspectFlags* aspects) {
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  const auto known = state.depth_images.find(Key(image));
  if (known == state.depth_images.end()) return false;
  *aspects = DepthAspects(known->second.format);
  return true;
}

void ReturnWeatherDepth(VkCommandBuffer commands) {
  Recording* recording = FindRecording(commands);
  if (recording == nullptr || !recording->depth_lent) return;
  VkImageAspectFlags aspects = 0;
  if (DepthAspectsOf(recording->depth, &aspects)) MoveDepth(commands, recording->depth, aspects, false);
  recording->depth_lent = false;
}

void StopWeatherDepth(VkCommandBuffer commands) {
  Recording* recording = FindRecording(commands);
  if (recording == nullptr || recording->depth == VK_NULL_HANDLE) return;
  ReturnWeatherDepth(commands);
  recording->depth = VK_NULL_HANDLE;
}

void CommitScene(VkCommandBuffer commands, Recording* recording);

void NoteWeatherPass(VkCommandBuffer commands, const VkRenderPassBeginInfo* begin) {
  if (begin == nullptr) return;
  Recording& recording = RecordingFor(commands);
  if (recording.sky_in_pass) CommitScene(commands, &recording);
  recording.pass = begin->renderPass;
  recording.frame = begin->framebuffer;
  if (recording.depth == VK_NULL_HANDLE) return;
  for (const VkBaseInStructure* next = static_cast<const VkBaseInStructure*>(begin->pNext); next != nullptr;
       next = next->pNext) {
    if (next->sType == VK_STRUCTURE_TYPE_RENDER_PASS_ATTACHMENT_BEGIN_INFO) {
      StopWeatherDepth(commands);
      return;
    }
  }
  bool uses = false;
  bool known = false;
  bool gone = false;
  bool scenes = false;
  VkImageLayout last = VK_IMAGE_LAYOUT_UNDEFINED;
  VkImageAspectFlags aspects = 0;
  {
    Shaders& state = State();
    std::lock_guard<std::mutex> lock(state.mutex);
    const auto image = state.depth_images.find(Key(recording.depth));
    gone = image == state.depth_images.end();
    if (!gone) {
      aspects = DepthAspects(image->second.format);
      const auto held = state.frame_depths.find(Key(begin->framebuffer));
      uses = held != state.frame_depths.end() && held->second == Key(recording.depth);
      if (uses) {
        const auto info = state.passes.find(Key(begin->renderPass));
        known = info != state.passes.end() && info->second.depth >= 0;
        if (known) {
          last = info->second.depth_last;
          scenes = info->second.depth_kept && info->second.depth_loaded;
          if (!scenes) {
            SayOnceLocked(state, "weather: the game's depth picture is not read: a later step of the game's clears it "
                                 "or does not keep it");
          }
        }
      }
    }
  }
  if (gone) {
    recording.depth = VK_NULL_HANDLE;
    recording.depth_lent = false;
    return;
  }
  if (uses) {
    if (recording.depth_lent) {
      MoveDepth(commands, recording.depth, aspects, false);
      recording.depth_lent = false;
    }
    if (known && scenes) {
      recording.depth_layout = last;
    } else {
      recording.depth = VK_NULL_HANDLE;
    }
    return;
  }
  if (!recording.depth_lent && recording.depth_layout == VK_IMAGE_LAYOUT_DEPTH_STENCIL_ATTACHMENT_OPTIMAL) {
    MoveDepth(commands, recording.depth, aspects, true);
    recording.depth_lent = true;
  }
}

void NoteWeatherRendering(VkCommandBuffer commands) {
  Recording* recording = FindRecording(commands);
  if (recording == nullptr) return;
  if (recording->sky_in_pass) CommitScene(commands, recording);
  recording->pass = VK_NULL_HANDLE;
  recording->frame = VK_NULL_HANDLE;
  StopWeatherDepth(commands);
}

void NoteWeatherBarrier(VkCommandBuffer commands, VkImage image, VkImageLayout new_layout) {
  Recording* recording = FindRecording(commands);
  if (recording == nullptr || recording->depth == VK_NULL_HANDLE || recording->depth != image) return;
  ReturnWeatherDepth(commands);
  recording->depth_layout = new_layout;
}

void RememberWeatherPass(VkRenderPass pass, const PassInfo& info) {
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  state.passes[Key(pass)] = info;
}

template <typename Info>
void RememberPass(VkRenderPass pass, const Info& info) {
  PassInfo made;
  if (info.subpassCount != 0 && info.pSubpasses != nullptr && info.pSubpasses[0].pDepthStencilAttachment != nullptr) {
    const std::uint32_t attachment = info.pSubpasses[0].pDepthStencilAttachment->attachment;
    if (attachment != VK_ATTACHMENT_UNUSED && attachment < info.attachmentCount && info.pAttachments != nullptr) {
      made.depth = static_cast<int>(attachment);
      made.depth_last = info.pAttachments[attachment].finalLayout;
      made.depth_kept = info.pAttachments[attachment].storeOp == VK_ATTACHMENT_STORE_OP_STORE;
      made.depth_loaded = info.pAttachments[attachment].loadOp == VK_ATTACHMENT_LOAD_OP_LOAD;
    }
  }
  RememberWeatherPass(pass, made);
}

template <typename Info, typename Attachment>
bool KeepSceneDepth(const Info& info, std::vector<Attachment>* kept) {
  if (info.subpassCount == 0 || info.pSubpasses == nullptr || info.pAttachments == nullptr ||
      info.pSubpasses[0].pDepthStencilAttachment == nullptr) {
    return false;
  }
  const std::uint32_t attachment = info.pSubpasses[0].pDepthStencilAttachment->attachment;
  if (attachment == VK_ATTACHMENT_UNUSED || attachment >= info.attachmentCount) return false;
  const Attachment& depth = info.pAttachments[attachment];
  if (!DepthFormat(depth.format) || depth.storeOp != VK_ATTACHMENT_STORE_OP_DONT_CARE) return false;
  {
    Shaders& state = State();
    std::lock_guard<std::mutex> lock(state.mutex);
    if (!state.depth_wanted && !state.live_controls) return false;
    g_in_game.store(true, std::memory_order_release);
    SayOnceLocked(state, Format("weather: Roblox's scene keeps its depth picture for %s; it asked to drop it after "
                                "drawing (%d samples)",
                                WeatherName(state.weather), static_cast<int>(depth.samples)));
  }
  kept->assign(info.pAttachments, info.pAttachments + info.attachmentCount);
  (*kept)[attachment].storeOp = VK_ATTACHMENT_STORE_OP_STORE;
  return true;
}

void RememberWeatherFrame(VkFramebuffer frame, const VkFramebufferCreateInfo& info) {
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  state.frame_depths.erase(Key(frame));
  if ((info.flags & VK_FRAMEBUFFER_CREATE_IMAGELESS_BIT) != 0 || info.pAttachments == nullptr) return;
  const auto pass = state.passes.find(Key(info.renderPass));
  if (pass == state.passes.end() || pass->second.depth < 0 ||
      static_cast<std::uint32_t>(pass->second.depth) >= info.attachmentCount) {
    return;
  }
  const auto view = state.depth_views.find(Key(info.pAttachments[pass->second.depth]));
  if (view != state.depth_views.end()) state.frame_depths[Key(frame)] = view->second;
}

void DropDepthLocked(Shaders& state, std::uint64_t image) {
  const auto known = state.depth_images.find(image);
  if (known == state.depth_images.end()) return;
  const VkImageView own = known->second.own;
  if (own != VK_NULL_HANDLE) {
    for (auto& joined : state.joined) {
      std::vector<DepthSets>& sets = joined.second.depth_sets;
      sets.erase(std::remove_if(sets.begin(), sets.end(), [own](const DepthSets& item) { return item.view == own; }),
                 sets.end());
    }
    RISHADE_VK_HOST(vkDestroyImageView)(known->second.device, own, nullptr);
  }
  state.depth_images.erase(known);
  for (auto it = state.depth_views.begin(); it != state.depth_views.end();) {
    it = it->second == image ? state.depth_views.erase(it) : std::next(it);
  }
  for (auto it = state.frame_depths.begin(); it != state.frame_depths.end();) {
    it = it->second == image ? state.frame_depths.erase(it) : std::next(it);
  }
}

void DropPicturesLocked(Shaders& state, std::uint64_t view) {
  const auto joined = state.joined.find(view);
  if (joined == state.joined.end()) return;
  if (state.trace) Log("trace: bloom and motion blur let go of the pictures they kept for one of the game's");
  FreePostPictures(HostPost(), joined->second.device, &joined->second.pictures);
  state.joined.erase(joined);
}

void DropViewLocked(Shaders& state, std::uint64_t view) {
  if (state.target_views.erase(view) == 0) return;
  RebuildViewBitsLocked(state);
  DropPicturesLocked(state, view);
  for (auto it = state.set_pictures.begin(); it != state.set_pictures.end();) {
    it = Key(it->second.view) == view ? state.set_pictures.erase(it) : std::next(it);
  }
}

PostDevice* PostDeviceLocked(Shaders& state, VkDevice device) {
  PostDevice& post = state.post[Key(device)];
  if (!post.tried) {
    post.tried = true;
    const auto known = state.devices.find(Key(device));
    if (known == state.devices.end()) {
      post.refused = "its graphics device is not one RiShade has seen";
    } else {
      VkFormatProperties properties{};
      RISHADE_VK_HOST(vkGetPhysicalDeviceFormatProperties)(known->second.physical, kPostFormat, &properties);
      if (state.look.Pictures() && !PostFormatFits(properties)) {
        post.refused = "the graphics card cannot draw into the kind of picture they need";
      } else {
        MakePostShared(HostPost(), device, state.look, state.scene_on, known->second.memory, &post.shared,
                       &post.refused);
      }
    }
    if (!post.refused.empty() && state.look.Pictures()) {
      SayOnceLocked(state, "shaders: bloom and motion blur stay off: " + post.refused);
    }
    if (!post.refused.empty() && state.scene_on) {
      SayOnceLocked(state, SceneTag(state) + " stays out: " + post.refused);
    }
  }
  return post.refused.empty() ? &post : nullptr;
}

VkPipelineLayout JoinLayoutLocked(Shaders& state, VkDevice device, PostDevice* post, VkPipelineLayout plain,
                                  std::uint32_t* set) {
  const auto layout = state.layouts.find(Key(plain));
  if (layout == state.layouts.end() || layout->second.set_handles.size() < 2 || layout->second.set_handles.size() > 3) {
    return VK_NULL_HANDLE;
  }
  *set = static_cast<std::uint32_t>(layout->second.set_handles.size());
  const auto known = state.join_layouts.find(Key(plain));
  if (known != state.join_layouts.end()) return known->second;
  std::vector<VkDescriptorSetLayout> sets = layout->second.set_handles;
  sets.push_back(post->shared.join_layout);
  VkPipelineLayoutCreateInfo info{};
  info.sType = VK_STRUCTURE_TYPE_PIPELINE_LAYOUT_CREATE_INFO;
  info.setLayoutCount = static_cast<std::uint32_t>(sets.size());
  info.pSetLayouts = sets.data();
  info.pushConstantRangeCount = static_cast<std::uint32_t>(layout->second.pushes.size());
  info.pPushConstantRanges = layout->second.pushes.empty() ? nullptr : layout->second.pushes.data();
  VkPipelineLayout made = VK_NULL_HANDLE;
  if (RISHADE_VK_HOST(vkCreatePipelineLayout)(device, &info, nullptr, &made) != VK_SUCCESS) return VK_NULL_HANDLE;
  state.join_layouts[Key(plain)] = made;
  post->layouts.push_back(made);
  return made;
}

JoinedPictures* PicturesLocked(Shaders& state, VkDevice device, PostDevice* post, const SetPicture& picture) {
  const std::uint64_t key = Key(picture.view);
  const auto known = state.joined.find(key);
  if (known != state.joined.end()) return known->second.refused.empty() ? &known->second : nullptr;
  if (state.joined.size() >= kMostJoinedPictures) {
    SayOnceLocked(state, "shaders: bloom and motion blur stay off for a picture: too many are finished this way at once");
    return nullptr;
  }
  JoinedPictures made;
  made.device = device;
  made.layout = picture.layout;
  const auto view = state.target_views.find(key);
  const auto card = state.devices.find(Key(device));
  const bool readable = picture.layout == VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL ||
                        picture.layout == VK_IMAGE_LAYOUT_GENERAL || picture.layout == VK_IMAGE_LAYOUT_READ_ONLY_OPTIMAL;
  if (view == state.target_views.end() || card == state.devices.end()) {
    made.refused = "it is not one RiShade has seen being made";
  } else if (!view->second.plain) {
    made.refused = "it is not a plain picture";
  } else if (!readable) {
    made.refused = Format("it is read in a way RiShade does not know (layout %d)", static_cast<int>(picture.layout));
  } else {
    made.image = view->second.image;
    if (MakePostPictures(HostPost(), post->shared, card->second.memory, picture.view, picture.layout,
                         view->second.extent, &made.pictures, &made.refused) &&
        (post->shared.history || post->shared.bloom)) {
      Log("shaders: bloom and motion blur keep pictures of their own beside the game's (%u x %u, format %d, %zu bloom "
          "steps)",
          view->second.extent.width, view->second.extent.height, static_cast<int>(view->second.format),
          made.pictures.levels.empty() ? std::size_t{0} : made.pictures.levels.size() - 1);
    }
  }
  if (!made.refused.empty()) {
    SayOnceLocked(state, "shaders: bloom and motion blur stay off for a picture: " + made.refused);
  }
  const auto placed = state.joined.emplace(key, std::move(made)).first;
  return placed->second.refused.empty() ? &placed->second : nullptr;
}

VkImageView DepthViewLocked(DepthImage* image, VkDevice device, VkImage handle) {
  if (image->own != VK_NULL_HANDLE) return image->own;
  VkImageViewCreateInfo info{};
  info.sType = VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO;
  info.image = handle;
  info.viewType = VK_IMAGE_VIEW_TYPE_2D;
  info.format = image->format;
  info.subresourceRange = VkImageSubresourceRange{VK_IMAGE_ASPECT_DEPTH_BIT, 0, 1, 0, 1};
  VkImageView made = VK_NULL_HANDLE;
  if (RISHADE_VK_HOST(vkCreateImageView)(device, &info, nullptr, &made) != VK_SUCCESS) return VK_NULL_HANDLE;
  image->own = made;
  image->device = device;
  return made;
}

VkDescriptorSet DepthSetLocked(PostDevice* post, JoinedPictures* pictures, int index, VkImageView view,
                               VkImageLayout layout) {
  for (const DepthSets& known : pictures->depth_sets) {
    if (known.view == view && known.layout == layout) return known.sets[index];
  }
  if (pictures->depth_sets.size() >= kMostDepthSets) return VK_NULL_HANDLE;
  DepthSets made;
  made.view = view;
  made.layout = layout;
  const PostVk host = HostPost();
  if (!MakeJoinSet(host, post->shared, pictures->pictures, 0, view, layout, &made.sets[0])) return VK_NULL_HANDLE;
  made.sets[1] = made.sets[0];
  if (post->shared.history && !MakeJoinSet(host, post->shared, pictures->pictures, 1, view, layout, &made.sets[1])) {
    return VK_NULL_HANDLE;
  }
  pictures->depth_sets.push_back(made);
  return made.sets[index];
}

bool WeatherDrawLocked(Shaders& state, const Recording& recording, Twin* twin, PostDevice* post,
                       JoinedPictures* pictures, int index, VkPipeline* pipeline, VkDescriptorSet* set,
                       std::uint32_t* offset) {
  const std::string name = SceneTag(state);
  if (recording.scene == nullptr) {
    SayOnceLocked(state, name + " waits: no sky was drawn in the view before Roblox's last step");
    return false;
  }
  const auto mapped = state.memory_maps.find(recording.scene_memory);
  if (mapped == state.memory_maps.end() || mapped->second.data == nullptr || recording.scene < mapped->second.data ||
      (mapped->second.size != VK_WHOLE_SIZE && recording.scene + 64 > mapped->second.data + mapped->second.size)) {
    SayOnceLocked(state, name + " skips a frame: the camera's values are no longer where they were");
    return false;
  }
  float matrix[16];
  std::memcpy(matrix, recording.scene, sizeof(matrix));
  WeatherView view;
  std::string why;
  if (!ReadWeatherView(matrix, &view, &why)) {
    SayOnceLocked(state, name + " skips a frame: " + why);
    return false;
  }
  int mode = 0;
  VkDescriptorSet chosen = pictures->pictures.joins[index];
  if (recording.depth != VK_NULL_HANDLE && state.depth_wanted) {
    std::string unread;
    const VkImageLayout layout =
        recording.depth_lent ? VK_IMAGE_LAYOUT_DEPTH_STENCIL_READ_ONLY_OPTIMAL : recording.depth_layout;
    const auto image = state.depth_images.find(Key(recording.depth));
    if (image == state.depth_images.end()) {
      unread = "it is gone";
    } else if (!ReadableLayout(layout)) {
      unread = Format("Roblox leaves it in a state it cannot be read in (layout %d)", static_cast<int>(layout));
    } else if (!SameAspectRatio(image->second.extent, pictures->pictures.extent)) {
      unread = Format("its aspect ratio does not match the game's picture (%u x %u, not %u x %u)",
                      image->second.extent.width, image->second.extent.height, pictures->pictures.extent.width,
                      pictures->pictures.extent.height);
    } else if (twin->weather[image->second.samples > 1 ? 2 : 1] == VK_NULL_HANDLE) {
      unread = "the shader that reads it was not made";
    } else {
      const VkImageView own = DepthViewLocked(&image->second, twin->device, recording.depth);
      const VkDescriptorSet with =
          own == VK_NULL_HANDLE ? VK_NULL_HANDLE : DepthSetLocked(post, pictures, index, own, layout);
      if (with == VK_NULL_HANDLE) {
        unread = "the graphics driver gave no way to read it";
      } else {
        chosen = with;
        mode = image->second.samples > 1 ? 2 : 1;
        if (!twin->depth_said) {
          twin->depth_said = true;
          SayOnceLocked(state, Format(state.weather == WeatherKind::kNone
                                          ? "shaders: the scene's shading reads the game's depth picture (%u x %u, format "
                                            "%d, %d samples)"
                                          : "weather: drops stop at what the game's depth picture shows (%u x %u, format "
                                            "%d, %d samples)",
                                      image->second.extent.width, image->second.extent.height,
                                      static_cast<int>(image->second.format), image->second.samples));
        }
      }
    }
    if (!unread.empty()) SayOnceLocked(state, "weather: the game's depth picture is not read: " + unread);
  } else if (state.depth_wanted) {
    SayOnceLocked(state, "weather: the game's depth picture is not read: none was seen where the sky is drawn");
  }
  if (twin->weather[mode] == VK_NULL_HANDLE) return false;
  const auto now = std::chrono::steady_clock::now();
  const std::uint32_t slot = state.weather_slot++ % kWeatherSlots;
  const double seconds = std::chrono::duration<double>(now - state.start).count() * state.clock_rate;
  const bool whole = mapped->second.size == VK_WHOLE_SIZE ||
                     recording.scene + kSceneBytes <= mapped->second.data + mapped->second.size;
  const SceneLight light = whole ? ReadSceneLight(recording.scene) : SceneLight();
  SceneAir air;
  if (state.fog_known && light.known) {
    air.known = true;
    for (int i = 0; i < 3; ++i) air.colour[i] = SkyFogValue(state.fog[i], light.exposure) * 4.0f * light.exposure;
  }
  if (light.known && !twin->light_said) {
    twin->light_said = true;
    SayOnceLocked(state, Format("weather: the game's light as its shaders are given it: lamp %.2f %.2f %.2f from %.2f "
                                "%.2f %.2f, ambient %.2f %.2f %.2f, exposure %.2f",
                                light.sun[0], light.sun[1], light.sun[2], light.to_sun[0], light.to_sun[1],
                                light.to_sun[2], light.ambient[0], light.ambient[1], light.ambient[2], light.exposure));
  }
  float enlarged = 0.0f;
  WindowSizeScale shown;
  if (WindowSizeFrameScale(recording.frame, &shown) && shown.Differs() && pictures->pictures.extent.height != 0) {
    enlarged = static_cast<float>(shown.window.height) / static_cast<float>(pictures->pictures.extent.height);
    if (!twin->enlarged_said) {
      twin->enlarged_said = true;
      SayOnceLocked(state, Format("%s is drawn at the window's size, %u x %u, over a game drawn at %u x %u",
                                  name.c_str(), shown.window.width, shown.window.height,
                                  pictures->pictures.extent.width, pictures->pictures.extent.height));
    }
  }
  FillWeatherValues(state.weather, view, seconds, pictures->pictures.extent.width, pictures->pictures.extent.height,
                    state.look, light, air, post->shared.values_at + static_cast<std::size_t>(slot) * kWeatherBytes,
                    enlarged);
  *pipeline = twin->weather[mode];
  *set = chosen;
  *offset = slot * static_cast<std::uint32_t>(kWeatherBytes);
  state.binds_since_weather = 0;
  if (state.trace && state.weather_slot % 240 == 1) {
    Log("trace: weather frame %u at %.2f s: %s, %u x %u, eye %.1f %.1f %.1f", state.weather_slot, seconds,
        mode == 0 ? "without depth" : (mode == 1 ? "with depth" : "with many-sampled depth"),
        pictures->pictures.extent.width, pictures->pictures.extent.height, view.eye[0], view.eye[1], view.eye[2]);
  }
  if (!twin->rained) {
    twin->rained = true;
    SayOnceLocked(state, name + " is drawn over the whole picture for the first time, in " + twin->label);
  }
  return true;
}

bool BeginJoinedDraw(VkCommandBuffer commands, JoinedDraw* draw) {
  Recording* recording = FindRecording(commands);
  if (recording == nullptr || recording->armed == VK_NULL_HANDLE) return false;
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  const auto twin = state.twins.find(Key(recording->armed));
  if (twin == state.twins.end()) {
    recording->armed = VK_NULL_HANDLE;
    return false;
  }
  if (state.live_controls && twin->second.look_number != state.look_number) return false;
  if ((g_secondary.load(std::memory_order_relaxed) & BloomBit(Key(commands))) != 0 &&
      state.secondary.count(Key(commands)) != 0) {
    SayOnceLocked(state, "shaders: bloom and motion blur stay off: Roblox draws its last step from a secondary "
                         "command buffer");
    return false;
  }
  if (!g_in_game.load(std::memory_order_relaxed)) {
    SayOnceLocked(state, "shaders: outside a game the picture is left as Roblox draws it");
    return false;
  }
  const bool shown = recording->frame == VK_NULL_HANDLE || state.shown_frames.count(Key(recording->frame)) != 0;
  if (shown) {
    ++state.shown_steps;
  } else {
    const auto read = state.set_pictures.find(recording->textures);
    const auto seen = read == state.set_pictures.end() ? state.target_views.end()
                                                       : state.target_views.find(Key(read->second.view));
    const bool whole = seen != state.target_views.end() && recording->scene_extent.width != 0 &&
                       seen->second.extent.width == recording->scene_extent.width &&
                       seen->second.extent.height == recording->scene_extent.height;
    if (state.shown_steps != 0 || !whole || state.other_steps < kWaitsBeforeSaying) {
      if (whole && state.shown_steps == 0) ++state.other_steps;
      SayOnceLocked(state, "shaders: " + twin->second.label +
                               " is left alone where it draws into one of Roblox's own pictures, not the one shown");
      return false;
    }
    SayOnceLocked(state, "shaders: no step of Roblox's draws the game's picture straight into the one shown; the step "
                         "that reads the whole scene is used instead");
  }
  const auto picture = state.set_pictures.find(recording->textures);
  if (picture == state.set_pictures.end() || state.target_views.count(Key(picture->second.view)) == 0) {
    SayOnceLocked(state, "shaders: bloom and motion blur wait: the set that names the game's picture was not seen "
                         "being filled");
    return false;
  }
  if (!g_in_game.load(std::memory_order_acquire)) return false;
  PostDevice* post = PostDeviceLocked(state, twin->second.device);
  if (post == nullptr) return false;
  JoinedPictures* pictures = PicturesLocked(state, twin->second.device, post, picture->second);
  if (pictures == nullptr) return false;
  if (pictures->layout != picture->second.layout) {
    SayOnceLocked(state, "shaders: bloom and motion blur skip a draw: the game's picture is read in another way than "
                         "before");
    return false;
  }
  const std::uint64_t view = Key(picture->second.view);
  if (post->shared.history || post->shared.bloom) {
    std::vector<PendingPicture>& pending = state.pending[Key(commands)];
    bool listed = false;
    for (const PendingPicture& item : pending) listed = listed || item.view == view;
    if (!listed && pending.size() < kMostJoinedPictures) pending.push_back(PendingPicture{view, pictures->image, false});
    g_pending.fetch_or(BloomBit(Key(commands)), std::memory_order_release);
  }
  const bool usable = (!post->shared.history || pictures->filled[pictures->newest]) &&
                      (!post->shared.bloom || pictures->glowing);
  if (!usable) {
    if (pictures->timed && ++pictures->waited == kWaitsBeforeSaying) {
      SayOnceLocked(state, "shaders: bloom and motion blur are still waiting: no frame that fills their pictures has "
                           "reached the graphics card");
    }
    return false;
  }
  const int index = post->shared.history ? pictures->newest : 0;
  VkPipeline pipeline = twin->second.pipeline;
  VkDescriptorSet set = pictures->pictures.joins[index];
  std::uint32_t offset = 0;
  if (state.scene_on && post->shared.weather && twin->second.weather[0] != VK_NULL_HANDLE) {
    WeatherDrawLocked(state, *recording, &twin->second, post, pictures, index, &pipeline, &set, &offset);
  }
  if (pipeline == VK_NULL_HANDLE || set == VK_NULL_HANDLE) return false;
  if (!twin->second.drawn && state.look.Joined() && (post->shared.bloom || post->shared.history)) {
    twin->second.drawn = true;
    LastPassDone done;
    done.bloom = post->shared.bloom;
    done.motion_blur = post->shared.history;
    SayOnceLocked(state, "shaders: a first frame is drawn with " + ShaderLookText(state.look, done) + " in " +
                             twin->second.label);
  }
  draw->twin = pipeline;
  const auto kept = state.kept.find(Key(recording->armed));
  draw->plain = kept != state.kept.end() && kept->second->changed != VK_NULL_HANDLE ? kept->second->changed
                                                                                  : recording->armed;
  draw->layout = twin->second.layout;
  draw->pictures = set;
  draw->set = twin->second.set;
  draw->offsets = post->shared.weather ? 1 : 0;
  draw->offset = offset;
  return true;
}

void AppendPost(VkCommandBuffer commands) {
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  const auto found = state.pending.find(Key(commands));
  if (found == state.pending.end()) return;
  const std::vector<PendingPicture> list = std::move(found->second);
  state.pending.erase(found);
  g_pending.store(BloomOfKeys(state.pending), std::memory_order_release);
  const auto now = std::chrono::steady_clock::now();
  const PostVk host = HostPost();
  for (const PendingPicture& item : list) {
    if (item.dropped) continue;
    const auto joined = state.joined.find(item.view);
    if (joined == state.joined.end() || !joined->second.refused.empty()) continue;
    const auto post = state.post.find(Key(joined->second.device));
    if (post == state.post.end() || !post->second.refused.empty()) continue;
    JoinedPictures& pictures = joined->second;
    const PostShared& shared = post->second.shared;
    const int target = 1 - pictures.newest;
    const bool kept = shared.history && pictures.filled[pictures.newest] && pictures.timed;
    const double seconds = kept ? std::chrono::duration<double>(now - pictures.last).count() : 0.0;
    if (state.trace && pictures.traced < 4) {
      ++pictures.traced;
      const auto seen = state.target_views.find(item.view);
      Log("trace: pictures of its own are filled: the game's picture %u x %u (its view says %u x %u), history %u x %u "
          "and %u x %u, into %d, %s the one before, %.1f ms since",
          pictures.pictures.extent.width, pictures.pictures.extent.height,
          seen == state.target_views.end() ? 0u : seen->second.extent.width,
          seen == state.target_views.end() ? 0u : seen->second.extent.height,
          pictures.pictures.history[0].extent.width, pictures.pictures.history[0].extent.height,
          pictures.pictures.history[1].extent.width, pictures.pictures.history[1].extent.height, target,
          kept ? "with" : "without", seconds * 1000.0);
    }
    RecordPost(host, shared, pictures.pictures, state.look, commands, target, kept,
               kept ? ShaderMotionKept(state.look, seconds) : 0.0f);
    pictures.last = now;
    pictures.timed = true;
    if (shared.history) pictures.newest = target;
    state.awaiting[Key(commands)].push_back(AwaitedPicture{item.view, shared.history ? target : -1, shared.bloom});
    g_awaiting.fetch_or(BloomBit(Key(commands)), std::memory_order_release);
  }
}

void DropPendingLocked(Shaders& state, VkCommandBuffer commands, std::uint64_t image) {
  const auto found = state.pending.find(Key(commands));
  if (found == state.pending.end()) return;
  for (PendingPicture& item : found->second) {
    if (item.image != image || item.dropped) continue;
    item.dropped = true;
    SayOnceLocked(state, "shaders: bloom and motion blur skip a frame's picture: Roblox uses it again after its last "
                         "step");
  }
}

void NoteViewsUsed(VkCommandBuffer commands, const VkImageView* views, std::uint32_t count) {
  if (views == nullptr || count == 0) return;
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  for (std::uint32_t i = 0; i < count; ++i) {
    const auto view = state.target_views.find(Key(views[i]));
    if (view != state.target_views.end()) DropPendingLocked(state, commands, view->second.image);
  }
}

void NotePassBegun(VkCommandBuffer commands, const VkRenderPassBeginInfo* begin) {
  if (begin == nullptr || (g_pending.load(std::memory_order_relaxed) & BloomBit(Key(commands))) == 0) return;
  for (const VkBaseInStructure* next = static_cast<const VkBaseInStructure*>(begin->pNext); next != nullptr;
       next = next->pNext) {
    if (next->sType != VK_STRUCTURE_TYPE_RENDER_PASS_ATTACHMENT_BEGIN_INFO) continue;
    const auto* given = reinterpret_cast<const VkRenderPassAttachmentBeginInfo*>(next);
    NoteViewsUsed(commands, given->pAttachments, given->attachmentCount);
  }
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  const auto frame = state.frames.find(Key(begin->framebuffer));
  if (frame == state.frames.end()) return;
  for (const std::uint64_t view : frame->second) {
    const auto target = state.target_views.find(view);
    if (target != state.target_views.end()) DropPendingLocked(state, commands, target->second.image);
  }
}

void NoteRenderingBegun(VkCommandBuffer commands, const VkRenderingInfo* info) {
  if (info == nullptr || (g_pending.load(std::memory_order_relaxed) & BloomBit(Key(commands))) == 0) return;
  std::vector<VkImageView> views;
  for (std::uint32_t i = 0; info->pColorAttachments != nullptr && i < info->colorAttachmentCount; ++i) {
    views.push_back(info->pColorAttachments[i].imageView);
    views.push_back(info->pColorAttachments[i].resolveImageView);
  }
  NoteViewsUsed(commands, views.data(), static_cast<std::uint32_t>(views.size()));
}

void NoteImageChanged(VkCommandBuffer commands, VkImage image) {
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  DropPendingLocked(state, commands, Key(image));
}

void NoteBoundPipeline(VkCommandBuffer commands, VkPipeline pipeline) {
  if ((g_twins.load(std::memory_order_relaxed) & BloomBit(Key(pipeline))) != 0) {
    RecordingFor(commands).armed = pipeline;
  } else if (Recording* known = FindRecording(commands)) {
    known->armed = VK_NULL_HANDLE;
  }
}

bool PlanTwinLocked(Shaders& state, VkDevice device, const VkGraphicsPipelineCreateInfo& info,
                    const VkPipelineShaderStageCreateInfo* stages, TwinPlan* plan) {
  const bool rains = state.scene_on;
  if ((!state.look.Joined() && !rains) || info.pStages == nullptr || stages == nullptr) return false;
  int vertex = -1;
  int fragment = -1;
  for (std::uint32_t s = 0; s < info.stageCount; ++s) {
    if (info.pStages[s].stage == VK_SHADER_STAGE_VERTEX_BIT) vertex = static_cast<int>(s);
    if (info.pStages[s].stage == VK_SHADER_STAGE_FRAGMENT_BIT) fragment = static_cast<int>(s);
  }
  if (vertex < 0 || fragment < 0) return false;
  const auto vertex_module = state.modules.find(Key(info.pStages[vertex].module));
  const auto fragment_module = state.modules.find(Key(info.pStages[fragment].module));
  if (vertex_module == state.modules.end() || fragment_module == state.modules.end() ||
      !IsLastPassShader(fragment_module->second)) {
    return false;
  }
  const std::string label = vertex_module->second + " + " + fragment_module->second;
  PostDevice* post = PostDeviceLocked(state, device);
  if (post == nullptr) return false;
  std::uint32_t set = 0;
  const VkPipelineLayout layout = JoinLayoutLocked(state, device, post, info.layout, &set);
  if (layout == VK_NULL_HANDLE) {
    if (state.look.Joined()) {
      SayOnceLocked(state, "shaders: bloom and motion blur stay out of " + label +
                               ": its pipeline layout has no room for their pictures");
    }
    if (rains) {
      SayOnceLocked(state, SceneTag(state) + " stays in the sky for " + label +
                               ": its pipeline layout has no room for what the weather reads");
    }
    return false;
  }
  LastPassJoin join;
  join.set = set;
  join.history = post->shared.history;
  join.bloom = post->shared.bloom;
  const LastPassShape shape = LastPassShapeFor(vertex_module->second, fragment_module->second);
  bool any = false;
  if (state.look.Joined()) {
    LastPassDone done;
    const VkShaderModule edited =
        EditedModuleLocked(state, device, info.pStages[fragment].module, shape, join, 0, label, &done);
    if (edited != VK_NULL_HANDLE) {
      plan->stages.assign(stages, stages + info.stageCount);
      plan->stages[fragment].module = edited;
      plan->shaders = ShaderLookText(state.look, done);
      any = true;
    }
  }
  if (rains && post->shared.weather) {
    for (int mode = 0; mode < 3; ++mode) {
      if (mode != 0 && !state.depth_wanted) break;
      const WeatherCode code = WeatherShader(state.weather, static_cast<WeatherDepth>(mode));
      LastPassJoin with = join;
      with.weather = code.words;
      with.weather_words = code.count;
      LastPassDone done;
      const VkShaderModule edited =
          EditedModuleLocked(state, device, info.pStages[fragment].module, shape, with, mode + 1, label, &done);
      if (edited == VK_NULL_HANDLE) {
        if (mode == 0) break;
        continue;
      }
      plan->weather_stages[mode].assign(stages, stages + info.stageCount);
      plan->weather_stages[mode][fragment].module = edited;
      any = true;
    }
  }
  if (!any) return false;
  plan->layout = layout;
  plan->set = set;
  plan->label = label;
  return true;
}

// Pipelines of these shaders are kept as Roblox made them; what RiShade draws instead is made beside them.
bool ChangesLiveLocked(const Shaders& state, const VkGraphicsPipelineCreateInfo& info) {
  if (!state.live_controls || info.pStages == nullptr || info.pNext != nullptr || info.renderPass == VK_NULL_HANDLE) {
    return false;
  }
  const auto chained = [](const auto* part) { return part != nullptr && part->pNext != nullptr; };
  if (chained(info.pVertexInputState) || chained(info.pInputAssemblyState) || chained(info.pViewportState) ||
      chained(info.pRasterizationState) || chained(info.pMultisampleState) || chained(info.pDepthStencilState) ||
      chained(info.pColorBlendState) || chained(info.pDynamicState)) {
    return false;
  }
  const std::string* vertex = nullptr;
  const std::string* fragment = nullptr;
  for (std::uint32_t s = 0; s < info.stageCount; ++s) {
    if (info.pStages[s].pNext != nullptr) return false;
    const auto module = state.modules.find(Key(info.pStages[s].module));
    if (module == state.modules.end()) return false;
    if (info.pStages[s].stage == VK_SHADER_STAGE_VERTEX_BIT) {
      vertex = &module->second;
    } else if (info.pStages[s].stage == VK_SHADER_STAGE_FRAGMENT_BIT) {
      fragment = &module->second;
    } else {
      return false;
    }
  }
  if (vertex == nullptr || fragment == nullptr) return false;
  return IsLastPassShader(*fragment) || (*vertex == kClassicVertex && OneOf(*fragment, kClassicFragments)) ||
         (*vertex == kAtmosphereVertex && OneOf(*fragment, kAtmosphereFragments)) ||
         DrawsClassicStars(*vertex, *fragment) || (*vertex == "AdvSunVS" && *fragment == "AdvSunFS") ||
         (*vertex == "AdvStarsVS" && *fragment == "AdvStarsFS");
}

void MakeTwins(VkDevice device, VkPipelineCache cache, std::uint32_t count, const VkGraphicsPipelineCreateInfo* plain,
               const VkGraphicsPipelineCreateInfo* used, const VkPipeline* pipelines, bool renewing) {
  if (!g_join.load(std::memory_order_relaxed)) return;
  Shaders& state = State();
  std::vector<TwinPlan> plans;
  {
    std::lock_guard<std::mutex> lock(state.mutex);
    for (std::uint32_t i = 0; i < count; ++i) {
      if (pipelines[i] == VK_NULL_HANDLE) continue;
      if (!renewing && ChangesLiveLocked(state, plain[i])) continue;
      TwinPlan plan;
      plan.index = i;
      plan.look_number = state.look_number;
      if (PlanTwinLocked(state, device, plain[i], used[i].pStages, &plan)) plans.push_back(std::move(plan));
    }
  }
  for (const TwinPlan& plan : plans) {
    const auto make = [&](const std::vector<VkPipelineShaderStageCreateInfo>& stages, VkResult* result) {
      VkGraphicsPipelineCreateInfo info = used[plan.index];
      info.pStages = stages.data();
      info.layout = plan.layout;
      info.flags &= ~static_cast<VkPipelineCreateFlags>(VK_PIPELINE_CREATE_DERIVATIVE_BIT);
      info.basePipelineHandle = VK_NULL_HANDLE;
      info.basePipelineIndex = -1;
      VkPipeline made = VK_NULL_HANDLE;
      *result = RISHADE_VK_HOST(vkCreateGraphicsPipelines)(device, cache, 1, &info, nullptr, &made);
      if (*result != VK_SUCCESS && made != VK_NULL_HANDLE) {
        RISHADE_VK_HOST(vkDestroyPipeline)(device, made, nullptr);
        made = VK_NULL_HANDLE;
      }
      return made;
    };
    Twin twin;
    twin.device = device;
    twin.layout = plan.layout;
    twin.set = plan.set;
    twin.label = plan.label;
    twin.look_number = plan.look_number;
    VkResult result = VK_SUCCESS;
    VkResult weather_result = VK_SUCCESS;
    if (!plan.stages.empty()) twin.pipeline = make(plan.stages, &result);
    for (int mode = 0; mode < 3; ++mode) {
      if (plan.weather_stages[mode].empty()) continue;
      VkResult one = VK_SUCCESS;
      twin.weather[mode] = make(plan.weather_stages[mode], &one);
      if (one != VK_SUCCESS) weather_result = one;
      if (mode == 0 && twin.weather[0] == VK_NULL_HANDLE) break;
    }
    std::lock_guard<std::mutex> lock(state.mutex);
    if (!plan.stages.empty() && twin.pipeline == VK_NULL_HANDLE) {
      SayOnceLocked(state, "shaders: bloom and motion blur stay out of " + plan.label +
                               Format(": the graphics driver refused the pipeline (result %d)",
                                      static_cast<int>(result)));
    }
    if (weather_result != VK_SUCCESS) {
      SayOnceLocked(state, SceneTag(state) + " loses a pipeline in " + plan.label +
                               Format(": the graphics driver refused it (result %d)", static_cast<int>(weather_result)));
    }
    if (twin.pipeline == VK_NULL_HANDLE && twin.weather[0] == VK_NULL_HANDLE) {
      for (const VkPipeline extra : twin.weather) {
        if (extra != VK_NULL_HANDLE) RISHADE_VK_HOST(vkDestroyPipeline)(device, extra, nullptr);
      }
      continue;
    }
    const std::uint64_t key = Key(pipelines[plan.index]);
    const auto old = state.twins.find(key);
    if (old != state.twins.end()) {
      if (old->second.pipeline != VK_NULL_HANDLE) {
        RISHADE_VK_HOST(vkDestroyPipeline)(old->second.device, old->second.pipeline, nullptr);
      }
      for (const VkPipeline extra : old->second.weather) {
        if (extra != VK_NULL_HANDLE) RISHADE_VK_HOST(vkDestroyPipeline)(old->second.device, extra, nullptr);
      }
    }
    const bool rains = twin.weather[0] != VK_NULL_HANDLE;
    const bool joined = twin.pipeline != VK_NULL_HANDLE;
    state.twins[key] = twin;
    g_twins.store(BloomOfKeys(state.twins), std::memory_order_release);
    if (joined && !plan.shaders.empty()) {
      SayOnceLocked(state, "shaders: " + plan.shaders + " in " + plan.label + ", from the second frame on");
    }
    if (rains) {
      SayOnceLocked(state, SceneTag(state) + " goes into " + plan.label +
                               (twin.weather[1] != VK_NULL_HANDLE ? ", with a shader that reads the game's depth picture"
                                                                  : ", without the game's depth picture"));
    }
  }
}

struct Replacement {
  std::vector<VkPipelineShaderStageCreateInfo> stages;
  VkSpecializationInfo specialization{};
  VkSpecializationMapEntry entries[2]{};
  std::int32_t values[2]{};
  std::string label;
  VkDescriptorSet pictures = VK_NULL_HANDLE;
  VkShaderStageFlags picture_stages = 0;
  bool sky = false;
  bool undrawn = false;
  bool scene_values = false;
  bool main_view = false;
  bool watch = false;
  std::string shaders;
};

std::string PipelineShape(const Shaders& state, const VkGraphicsPipelineCreateInfo& info) {
  std::string shape;
  for (std::uint32_t s = 0; s < info.stageCount; ++s) {
    const auto module = state.modules.find(Key(info.pStages[s].module));
    shape += Stages(info.pStages[s].stage) + "=" + (module == state.modules.end() ? std::string("?") : module->second) +
             " ";
  }
  const auto layout = state.layouts.find(Key(info.layout));
  shape += layout == state.layouts.end() ? std::string("L?") : Format("L%d", layout->second.trace_id);
  if (info.pVertexInputState != nullptr) {
    shape += " in";
    for (std::uint32_t a = 0; a < info.pVertexInputState->vertexAttributeDescriptionCount; ++a) {
      const VkVertexInputAttributeDescription& attribute = info.pVertexInputState->pVertexAttributeDescriptions[a];
      shape += Format(" %u:f%d@%u", attribute.location, static_cast<int>(attribute.format), attribute.offset);
    }
  }
  if (info.pColorBlendState != nullptr && info.pColorBlendState->attachmentCount != 0) {
    const VkPipelineColorBlendAttachmentState& blend = info.pColorBlendState->pAttachments[0];
    shape += Format(" blend%u(%d,%d;%d,%d) x%u", blend.blendEnable, static_cast<int>(blend.srcColorBlendFactor),
                    static_cast<int>(blend.dstColorBlendFactor), static_cast<int>(blend.srcAlphaBlendFactor),
                    static_cast<int>(blend.dstAlphaBlendFactor), info.pColorBlendState->attachmentCount);
  }
  if (info.pDepthStencilState != nullptr) {
    shape += Format(" depth t%u w%u c%d", info.pDepthStencilState->depthTestEnable,
                    info.pDepthStencilState->depthWriteEnable, static_cast<int>(info.pDepthStencilState->depthCompareOp));
  }
  return shape;
}

std::string PipelineNames(const Shaders& state, const VkGraphicsPipelineCreateInfo& info) {
  std::string names;
  for (std::uint32_t s = 0; s < info.stageCount; ++s) {
    const auto module = state.modules.find(Key(info.pStages[s].module));
    if (!names.empty()) names += "+";
    names += module == state.modules.end() ? std::string("?") : module->second;
  }
  return names;
}

std::unique_ptr<Replacement> PlanReplacementLocked(Shaders& state, VkDevice device,
                                                   const VkGraphicsPipelineCreateInfo& info) {
  if (info.pStages == nullptr) return nullptr;
  int vertex = -1;
  int fragment = -1;
  for (std::uint32_t s = 0; s < info.stageCount; ++s) {
    if (info.pStages[s].stage == VK_SHADER_STAGE_VERTEX_BIT) vertex = static_cast<int>(s);
    if (info.pStages[s].stage == VK_SHADER_STAGE_FRAGMENT_BIT) fragment = static_cast<int>(s);
  }
  if (vertex < 0 || fragment < 0) return nullptr;
  const auto vertex_module = state.modules.find(Key(info.pStages[vertex].module));
  const auto fragment_module = state.modules.find(Key(info.pStages[fragment].module));
  if (vertex_module == state.modules.end() || fragment_module == state.modules.end()) return nullptr;
  const std::string& vertex_name = vertex_module->second;
  const std::string& fragment_name = fragment_module->second;

  if (state.look.Plain() && IsLastPassShader(fragment_name)) {
    const std::string label = vertex_name + " + " + fragment_name;
    LastPassDone done;
    const VkShaderModule edited =
        EditedModuleLocked(state, device, info.pStages[fragment].module, LastPassShapeFor(vertex_name, fragment_name),
                           LastPassJoin(), 0, label, &done);
    if (edited == VK_NULL_HANDLE) return nullptr;
    auto replacement = std::make_unique<Replacement>();
    replacement->label = label;
    replacement->shaders = ShaderLookText(state.look, done);
    replacement->stages.assign(info.pStages, info.pStages + info.stageCount);
    replacement->stages[fragment].module = edited;
    return replacement;
  }

  if (state.hide_interface && fragment_name.rfind("UI", 0) == 0 &&
      (!state.keep_interface_boxes || fragment_name == "UIFS")) {
    const VkShaderModule clear = OwnModuleLocked(state, device, "test_clear");
    if (clear == VK_NULL_HANDLE) return nullptr;
    auto replacement = std::make_unique<Replacement>();
    replacement->stages.assign(info.pStages, info.pStages + info.stageCount);
    replacement->stages[fragment].module = clear;
    replacement->stages[fragment].pName = "main";
    replacement->stages[fragment].pSpecializationInfo = nullptr;
    return replacement;
  }

  const bool classic_bodies = DrawsClassicStars(vertex_name, fragment_name);
  const bool atmosphere_bodies = (vertex_name == "AdvSunVS" && fragment_name == "AdvSunFS") ||
                                 (vertex_name == "AdvStarsVS" && fragment_name == "AdvStarsFS");
  if (classic_bodies || atmosphere_bodies) {
    if (state.sky.empty() || !SkyUsesMaps(state.sky)) return nullptr;
    const std::string& family_changed = atmosphere_bodies ? state.atmosphere_changed : state.classic_changed;
    const auto known = state.devices.find(Key(device));
    if (!family_changed.empty() || known == state.devices.end() || !known->second.refused.empty()) return nullptr;
    const VkShaderModule nothing = OwnModuleLocked(state, device, "nothing");
    if (nothing == VK_NULL_HANDLE) return nullptr;
    auto replacement = std::make_unique<Replacement>();
    replacement->undrawn = true;
    replacement->label = vertex_name + " + " + fragment_name;
    replacement->stages.assign(info.pStages, info.pStages + info.stageCount);
    replacement->stages[fragment].module = nothing;
    replacement->stages[fragment].pName = "main";
    replacement->stages[fragment].pSpecializationInfo = nullptr;
    return replacement;
  }

  const VkPipelineDepthStencilStateCreateInfo* depth = info.pDepthStencilState;
  const bool depth_test = depth != nullptr && depth->sType == VK_STRUCTURE_TYPE_PIPELINE_DEPTH_STENCIL_STATE_CREATE_INFO &&
                          depth->depthTestEnable != VK_FALSE;
  const bool unblended = info.pColorBlendState == nullptr || info.pColorBlendState->attachmentCount == 0 ||
                         info.pColorBlendState->pAttachments == nullptr ||
                         info.pColorBlendState->pAttachments[0].blendEnable == VK_FALSE;
  const bool own_sky = (vertex_name == kClassicVertex && OneOf(fragment_name, kClassicFragments)) ||
                       (vertex_name == kAtmosphereVertex && OneOf(fragment_name, kAtmosphereFragments));
  const auto watched = [&]() -> std::unique_ptr<Replacement> {
    if (!own_sky || DrawsReflectedSky(fragment_name, depth_test) || !unblended ||
        !(state.scene_on || state.fog_known || state.light_match.on || state.look.Joined())) {
      return nullptr;
    }
    auto replacement = std::make_unique<Replacement>();
    replacement->watch = true;
    replacement->main_view = true;
    replacement->label = vertex_name + " + " + fragment_name;
    replacement->stages.assign(info.pStages, info.pStages + info.stageCount);
    return replacement;
  };
  SkyPlan plan;
  if (state.sky.empty() || !PlanSkyPipeline(state.sky, vertex_name, fragment_name, true, &plan)) return watched();
  PlanSkyPipeline(state.sky, vertex_name, fragment_name, depth_test, &plan);
  const std::string pair = vertex_name + " + " + fragment_name;
  std::string why;
  const std::string& changed = plan.family == SkyFamily::kClassic ? state.classic_changed : state.atmosphere_changed;
  const auto layout = state.layouts.find(Key(info.layout));
  VkDescriptorSet pictures = VK_NULL_HANDLE;
  VkShaderStageFlags picture_stages = 0;
  if (!changed.empty()) {
    why = "this version of Roblox has other sky shaders than RiShade knows (" + changed + ")";
  } else if (layout == state.layouts.end() || layout->second.shapes.size() < 2) {
    why = "its pipeline layout is not one RiShade has seen";
  } else if (!layout->second.clock) {
    why = "its pipeline layout has no room for the clock";
  } else if (!layout->second.shapes[0].known || !layout->second.shapes[1].known) {
    why = "its descriptor layouts are not ones RiShade has seen";
  } else {
    std::vector<std::uint32_t> locations;
    if (info.pVertexInputState != nullptr) {
      for (std::uint32_t a = 0; a < info.pVertexInputState->vertexAttributeDescriptionCount; ++a) {
        locations.push_back(info.pVertexInputState->pVertexAttributeDescriptions[a].location);
      }
    }
    const SetShape& textures = layout->second.shapes[1];
    if (SkyPlanFits(plan, layout->second.shapes[0].bindings, textures.bindings, locations, &why) && plan.maps) {
      const auto known = state.devices.find(Key(device));
      if (!textures.one_picture) {
        why = "the sky's picture is not bound on its own";
      } else if (known == state.devices.end()) {
        why = "its graphics device is not one RiShade has seen";
      } else if (!MakeMapsLocked(state, device, &known->second)) {
        why = known->second.refused;
      } else {
        picture_stages = textures.picture_stages;
        pictures = OwnSetLocked(device, &known->second, picture_stages);
        if (pictures == VK_NULL_HANDLE) why = "the graphics driver did not make a set for the sky's pictures";
      }
    }
  }
  if (!why.empty()) {
    SayOnceLocked(state, "sky: " + pair + " keeps Roblox's own shaders: " + why);
    return watched();
  }
  bool blended = false;
  VkBlendFactor source = VK_BLEND_FACTOR_ONE;
  VkBlendFactor destination = VK_BLEND_FACTOR_ZERO;
  VkBlendOp operation = VK_BLEND_OP_ADD;
  if (info.pColorBlendState != nullptr && info.pColorBlendState->attachmentCount != 0 &&
      info.pColorBlendState->pAttachments != nullptr) {
    const VkPipelineColorBlendAttachmentState& blend = info.pColorBlendState->pAttachments[0];
    blended = blend.blendEnable != VK_FALSE;
    source = blend.srcColorBlendFactor;
    destination = blend.dstColorBlendFactor;
    operation = blend.colorBlendOp;
  }
  if (SkyPaintFor(plan, blended, source, destination, operation) == SkyPaint::kNothing) {
    const VkShaderModule nothing = OwnModuleLocked(state, device, "nothing");
    if (nothing == VK_NULL_HANDLE) {
      SayOnceLocked(state, "sky: " + pair + " keeps Roblox's own shaders: the graphics driver did not take nothing");
      return nullptr;
    }
    auto replacement = std::make_unique<Replacement>();
    replacement->undrawn = true;
    replacement->label = pair + Format(" (blend %d,%d)", static_cast<int>(source), static_cast<int>(destination));
    replacement->stages.assign(info.pStages, info.pStages + info.stageCount);
    replacement->stages[fragment].module = nothing;
    replacement->stages[fragment].pName = "main";
    replacement->stages[fragment].pSpecializationInfo = nullptr;
    return replacement;
  }
  const VkShaderModule vertex_own = OwnModuleLocked(state, device, plan.vertex);
  const VkShaderModule fragment_own = OwnModuleLocked(state, device, plan.fragment);
  if (vertex_own == VK_NULL_HANDLE || fragment_own == VK_NULL_HANDLE) {
    SayOnceLocked(state, "sky: " + pair + " keeps Roblox's own shaders: the graphics driver did not take " + plan.fragment);
    return watched();
  }
  auto replacement = std::make_unique<Replacement>();
  replacement->sky = true;
  replacement->label = pair + " as " + plan.fragment;
  replacement->pictures = pictures;
  replacement->picture_stages = picture_stages;
  replacement->scene_values = plan.globals;
  replacement->main_view = !DrawsReflectedSky(fragment_name, depth_test);
  replacement->stages.assign(info.pStages, info.pStages + info.stageCount);
  replacement->values[0] = plan.rgbe ? 1 : 0;
  replacement->values[1] = plan.family == SkyFamily::kClassic ? (plan.vertex_colour ? 1 : 0) : (plan.linear ? 1 : 0);
  replacement->entries[0] = VkSpecializationMapEntry{0, 0, sizeof(std::int32_t)};
  replacement->entries[1] =
      VkSpecializationMapEntry{plan.family == SkyFamily::kClassic ? 1u : 2u, sizeof(std::int32_t), sizeof(std::int32_t)};
  replacement->specialization.mapEntryCount = 2;
  replacement->specialization.pMapEntries = replacement->entries;
  replacement->specialization.dataSize = sizeof(replacement->values);
  replacement->specialization.pData = replacement->values;
  replacement->stages[vertex].module = vertex_own;
  replacement->stages[vertex].pName = "main";
  replacement->stages[vertex].pSpecializationInfo = nullptr;
  replacement->stages[fragment].module = fragment_own;
  replacement->stages[fragment].pName = "main";
  replacement->stages[fragment].pSpecializationInfo = &replacement->specialization;
  return replacement;
}

void NoteReplacedLocked(Shaders& state, const Replacement& replacement, VkPipelineLayout layout, VkPipeline made) {
  if (!replacement.shaders.empty()) {
    SayOnceLocked(state, "shaders: " + replacement.shaders + " in " + replacement.label);
  }
  if (replacement.undrawn) {
    SayOnceLocked(state, "sky: " + state.sky + " leaves " + replacement.label +
                             " undrawn: Roblox lays it over the sky, which has its own sun, moon and stars");
  }
  if (!replacement.watch && !replacement.sky) return;
  SkyPipeline pipeline;
  pipeline.layout = layout;
  pipeline.label = replacement.label;
  pipeline.main_view = replacement.main_view;
  if (replacement.watch) {
    pipeline.watched = true;
    pipeline.drawn = true;
  } else {
    pipeline.pictures = replacement.pictures;
    pipeline.picture_stages = replacement.picture_stages;
    pipeline.scene_values = replacement.scene_values;
    SayOnceLocked(state, "sky: " + state.sky + " replaces " + pipeline.label);
  }
  state.sky_pipelines[Key(made)] = std::move(pipeline);
}

std::size_t KeptSlot(std::uint64_t key) { return static_cast<std::size_t>((key * 0x9E3779B97F4A7C15ull) >> 52); }

bool MayBeKept(VkPipeline pipeline) {
  const std::size_t slot = KeptSlot(Key(pipeline));
  return (g_kept_bits[slot >> 6].load(std::memory_order_acquire) & (1ull << (slot & 63))) != 0;
}

void RebuildKeptBitsLocked(const Shaders& state) {
  std::uint64_t bits[kKeptSlots / 64] = {};
  for (const auto& kept : state.kept) {
    const std::size_t slot = KeptSlot(kept.first);
    bits[slot >> 6] |= 1ull << (slot & 63);
  }
  for (std::size_t i = 0; i < kKeptSlots / 64; ++i) g_kept_bits[i].store(bits[i], std::memory_order_release);
}

template <typename Item>
const Item* CopyItems(const Item* from, std::uint32_t count, std::vector<Item>* to) {
  if (from == nullptr || count == 0) return nullptr;
  to->assign(from, from + count);
  return to->data();
}

template <typename Item>
const Item* CopyPart(const Item* from, Item* to) {
  if (from == nullptr) return nullptr;
  *to = *from;
  return to;
}

std::unique_ptr<KeptPipeline> CopyPipeline(VkDevice device, const VkGraphicsPipelineCreateInfo& info) {
  auto kept = std::make_unique<KeptPipeline>();
  kept->device = device;
  kept->info = info;
  kept->info.flags &= ~static_cast<VkPipelineCreateFlags>(VK_PIPELINE_CREATE_DERIVATIVE_BIT |
                                                          VK_PIPELINE_CREATE_FAIL_ON_PIPELINE_COMPILE_REQUIRED_BIT |
                                                          VK_PIPELINE_CREATE_EARLY_RETURN_ON_FAILURE_BIT);
  kept->info.basePipelineHandle = VK_NULL_HANDLE;
  kept->info.basePipelineIndex = -1;
  kept->info.pTessellationState = nullptr;
  kept->info.pStages = CopyItems(info.pStages, info.stageCount, &kept->stages);
  kept->stage_data.resize(info.stageCount);
  for (std::uint32_t s = 0; s < info.stageCount; ++s) {
    KeptStage& data = kept->stage_data[s];
    data.entry = info.pStages[s].pName;
    kept->stages[s].pName = data.entry.c_str();
    const VkSpecializationInfo* given = info.pStages[s].pSpecializationInfo;
    if (given == nullptr) continue;
    data.specialization = *given;
    data.specialization.pMapEntries = CopyItems(given->pMapEntries, given->mapEntryCount, &data.entries);
    const auto* bytes = static_cast<const unsigned char*>(given->pData);
    if (bytes != nullptr) data.data.assign(bytes, bytes + given->dataSize);
    data.specialization.pData = data.data.data();
    kept->stages[s].pSpecializationInfo = &data.specialization;
  }
  if (CopyPart(info.pDynamicState, &kept->dynamic) != nullptr) {
    kept->dynamic.pDynamicStates =
        CopyItems(info.pDynamicState->pDynamicStates, info.pDynamicState->dynamicStateCount, &kept->dynamic_states);
    kept->info.pDynamicState = &kept->dynamic;
  }
  const auto set_later = [&](VkDynamicState wanted) {
    return std::find(kept->dynamic_states.begin(), kept->dynamic_states.end(), wanted) != kept->dynamic_states.end();
  };
  if (CopyPart(info.pVertexInputState, &kept->vertex_input) != nullptr) {
    kept->vertex_input.pVertexBindingDescriptions =
        CopyItems(info.pVertexInputState->pVertexBindingDescriptions,
                  info.pVertexInputState->vertexBindingDescriptionCount, &kept->vertex_bindings);
    kept->vertex_input.pVertexAttributeDescriptions =
        CopyItems(info.pVertexInputState->pVertexAttributeDescriptions,
                  info.pVertexInputState->vertexAttributeDescriptionCount, &kept->vertex_attributes);
    kept->info.pVertexInputState = &kept->vertex_input;
  }
  kept->info.pInputAssemblyState = CopyPart(info.pInputAssemblyState, &kept->input_assembly);
  if (CopyPart(info.pViewportState, &kept->viewport) != nullptr) {
    kept->viewport.pViewports = set_later(VK_DYNAMIC_STATE_VIEWPORT)
                                    ? nullptr
                                    : CopyItems(info.pViewportState->pViewports, info.pViewportState->viewportCount,
                                                &kept->viewports);
    kept->viewport.pScissors = set_later(VK_DYNAMIC_STATE_SCISSOR)
                                   ? nullptr
                                   : CopyItems(info.pViewportState->pScissors, info.pViewportState->scissorCount,
                                               &kept->scissors);
    kept->info.pViewportState = &kept->viewport;
  }
  kept->info.pRasterizationState = CopyPart(info.pRasterizationState, &kept->rasterization);
  if (CopyPart(info.pMultisampleState, &kept->multisample) != nullptr) {
    kept->multisample.pSampleMask =
        CopyItems(info.pMultisampleState->pSampleMask,
                  (static_cast<std::uint32_t>(info.pMultisampleState->rasterizationSamples) + 31) / 32,
                  &kept->sample_mask);
    kept->info.pMultisampleState = &kept->multisample;
  }
  kept->info.pDepthStencilState = CopyPart(info.pDepthStencilState, &kept->depth_stencil);
  if (CopyPart(info.pColorBlendState, &kept->blend) != nullptr) {
    kept->blend.pAttachments = CopyItems(info.pColorBlendState->pAttachments, info.pColorBlendState->attachmentCount,
                                         &kept->blend_attachments);
    kept->info.pColorBlendState = &kept->blend;
  }
  return kept;
}

void HoldLocked(std::unordered_map<std::uint64_t, Held>* held, VkDevice device, std::uint64_t key) {
  Held& one = (*held)[key];
  one.device = device;
  ++one.count;
}

bool ReleaseLocked(std::unordered_map<std::uint64_t, Held>* held, std::uint64_t key) {
  const auto found = held->find(key);
  if (found == held->end() || --found->second.count > 0) return false;
  const bool let_go = found->second.let_go;
  held->erase(found);
  return let_go;
}

// Roblox may destroy what a pipeline was made from before the pipeline itself. That waits until the pipeline goes too.
bool KeepForLater(std::unordered_map<std::uint64_t, Held> Shaders::*held, std::uint64_t key) {
  if (!g_live.load(std::memory_order_acquire)) return false;
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  const auto found = (state.*held).find(key);
  if (found == (state.*held).end()) return false;
  found->second.let_go = true;
  return true;
}

void MoveTwinLocked(const Twin& twin, Retired* gone) {
  if (twin.pipeline != VK_NULL_HANDLE) gone->pipelines.push_back(twin.pipeline);
  for (const VkPipeline extra : twin.weather) {
    if (extra != VK_NULL_HANDLE) gone->pipelines.push_back(extra);
  }
}

void DestroyRetired(Retired* gone) {
  const PostVk host = HostPost();
  for (const VkPipeline pipeline : gone->pipelines) RISHADE_VK_HOST(vkDestroyPipeline)(gone->device, pipeline, nullptr);
  for (const VkShaderModule module : gone->modules) RISHADE_VK_HOST(vkDestroyShaderModule)(gone->device, module, nullptr);
  for (PostPictures& pictures : gone->pictures) FreePostPictures(host, gone->device, &pictures);
  for (PostDevice& post : gone->post) {
    for (const VkPipelineLayout layout : post.layouts) {
      RISHADE_VK_HOST(vkDestroyPipelineLayout)(gone->device, layout, nullptr);
    }
    FreePostShared(host, &post.shared);
  }
}

void RetireLocked(Shaders& state, Retired gone) {
  if (gone.pipelines.empty() && gone.modules.empty() && gone.post.empty() && gone.pictures.empty()) return;
  gone.since = std::chrono::steady_clock::now();
  state.retired.push_back(std::move(gone));
}

bool PostFitsLocked(const Shaders& state, const PostDevice& post) {
  return post.refused.empty() && post.shared.history == (state.look.motion_blur > 0.0f) &&
         post.shared.bloom == (state.look.bloom > 0.0f || state.look.Glow()) && post.shared.weather == state.scene_on;
}

// Every changed pipeline is made again the next time Roblox binds it. The graphics card may still be drawing with the
// old ones, so they are destroyed later.
void TurnLookLocked(Shaders& state) {
  ++state.look_number;
  std::map<VkDevice, Retired> gone;
  for (const auto& twin : state.twins) MoveTwinLocked(twin.second, &gone[twin.second.device]);
  state.twins.clear();
  g_twins.store(0, std::memory_order_release);
  for (auto it = state.own_modules.begin(); it != state.own_modules.end();) {
    if (it->first.second.rfind(kEditedModule, 0) != 0) {
      ++it;
      continue;
    }
    if (it->second != VK_NULL_HANDLE) {
      gone[reinterpret_cast<VkDevice>(static_cast<std::uintptr_t>(it->first.first))].modules.push_back(it->second);
    }
    it = state.own_modules.erase(it);
  }
  state.edited.clear();
  bool fits = true;
  for (const auto& post : state.post) fits = fits && (!post.second.tried || PostFitsLocked(state, post.second));
  if (!fits) {
    for (auto& joined : state.joined) gone[joined.second.device].pictures.push_back(std::move(joined.second.pictures));
    state.joined.clear();
    for (auto& post : state.post) {
      gone[reinterpret_cast<VkDevice>(static_cast<std::uintptr_t>(post.first))].post.push_back(std::move(post.second));
    }
    state.post.clear();
    state.join_layouts.clear();
    state.pending.clear();
    state.awaiting.clear();
    g_pending.store(0, std::memory_order_release);
    g_awaiting.store(0, std::memory_order_release);
  }
  for (auto& one : gone) {
    one.second.device = one.first;
    RetireLocked(state, std::move(one.second));
  }
}

void RenewPipeline(VkPipeline plain) {
  Shaders& state = State();
  std::lock_guard<std::mutex> one_at_a_time(g_renew_mutex);
  KeptPipeline* kept = nullptr;
  std::unique_ptr<Replacement> replacement;
  std::uint64_t number = 0;
  {
    std::lock_guard<std::mutex> lock(state.mutex);
    const auto found = state.kept.find(Key(plain));
    if (found == state.kept.end() || found->second->look_number == state.look_number) return;
    kept = found->second.get();
    number = state.look_number;
    replacement = PlanReplacementLocked(state, kept->device, kept->info);
  }
  VkGraphicsPipelineCreateInfo used = kept->info;
  VkPipeline made = VK_NULL_HANDLE;
  VkResult result = VK_SUCCESS;
  if (replacement != nullptr && !replacement->watch) {
    used.pStages = replacement->stages.data();
    result = RISHADE_VK_HOST(vkCreateGraphicsPipelines)(kept->device, VK_NULL_HANDLE, 1, &used, nullptr, &made);
    if (result != VK_SUCCESS) {
      if (made != VK_NULL_HANDLE) RISHADE_VK_HOST(vkDestroyPipeline)(kept->device, made, nullptr);
      made = VK_NULL_HANDLE;
      replacement.reset();
      used = kept->info;
    }
  }
  {
    std::lock_guard<std::mutex> lock(state.mutex);
    if (result != VK_SUCCESS) {
      SayOnceLocked(state, Format("sky: the graphics driver refused a changed pipeline (result %d); Roblox's own "
                                  "shaders are used for it",
                                  static_cast<int>(result)));
    }
    Retired gone;
    gone.device = kept->device;
    if (kept->changed != VK_NULL_HANDLE) gone.pipelines.push_back(kept->changed);
    const auto twin = state.twins.find(Key(plain));
    if (twin != state.twins.end()) {
      MoveTwinLocked(twin->second, &gone);
      state.twins.erase(twin);
      g_twins.store(BloomOfKeys(state.twins), std::memory_order_release);
    }
    RetireLocked(state, std::move(gone));
    kept->changed = made;
    kept->look_number = number;
    state.sky_pipelines.erase(Key(plain));
    if (replacement != nullptr) NoteReplacedLocked(state, *replacement, kept->info.layout, plain);
    RebuildBloomLocked(state);
  }
  MakeTwins(kept->device, VK_NULL_HANDLE, 1, &kept->info, &used, &plain, true);
}

VkPipeline LivePipeline(VkPipeline pipeline) {
  Shaders& state = State();
  for (int turn = 0; turn < 2; ++turn) {
    {
      std::lock_guard<std::mutex> lock(state.mutex);
      const auto found = state.kept.find(Key(pipeline));
      if (found == state.kept.end()) return pipeline;
      const KeptPipeline& kept = *found->second;
      const bool waits = !state.sky.empty() && SkyUsesMaps(state.sky) && state.maps.valid() &&
                         state.maps.wait_for(std::chrono::seconds(0)) != std::future_status::ready;
      if (turn == 1 || waits || kept.look_number == state.look_number) {
        return kept.changed != VK_NULL_HANDLE ? kept.changed : pipeline;
      }
    }
    RenewPipeline(pipeline);
  }
  return pipeline;
}

void KeepPipelines(VkDevice device, std::uint32_t count, const VkGraphicsPipelineCreateInfo* infos,
                   const VkPipeline* pipelines) {
  std::vector<VkPipeline> kept;
  {
    Shaders& state = State();
    std::lock_guard<std::mutex> lock(state.mutex);
    for (std::uint32_t i = 0; i < count; ++i) {
      if (pipelines[i] == VK_NULL_HANDLE || !ChangesLiveLocked(state, infos[i])) continue;
      for (std::uint32_t s = 0; s < infos[i].stageCount; ++s) {
        HoldLocked(&state.held_modules, device, Key(infos[i].pStages[s].module));
      }
      HoldLocked(&state.held_layouts, device, Key(infos[i].layout));
      HoldLocked(&state.held_passes, device, Key(infos[i].renderPass));
      state.kept[Key(pipelines[i])] = CopyPipeline(device, infos[i]);
      kept.push_back(pipelines[i]);
    }
    if (kept.empty()) return;
    RebuildKeptBitsLocked(state);
  }
  for (const VkPipeline pipeline : kept) LivePipeline(pipeline);
}

struct LetGo {
  std::vector<VkShaderModule> modules;
  VkPipelineLayout layout = VK_NULL_HANDLE;
  VkRenderPass pass = VK_NULL_HANDLE;
};

LetGo ForgetKeptPipeline(VkPipeline pipeline) {
  LetGo gone;
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  const auto found = state.kept.find(Key(pipeline));
  if (found == state.kept.end()) return gone;
  const KeptPipeline& kept = *found->second;
  if (kept.changed != VK_NULL_HANDLE) RISHADE_VK_HOST(vkDestroyPipeline)(kept.device, kept.changed, nullptr);
  for (const VkPipelineShaderStageCreateInfo& stage : kept.stages) {
    if (ReleaseLocked(&state.held_modules, Key(stage.module))) gone.modules.push_back(stage.module);
  }
  if (ReleaseLocked(&state.held_layouts, Key(kept.info.layout))) gone.layout = kept.info.layout;
  if (ReleaseLocked(&state.held_passes, Key(kept.info.renderPass))) gone.pass = kept.info.renderPass;
  state.kept.erase(found);
  RebuildKeptBitsLocked(state);
  return gone;
}

template <typename Handle, typename Destroy>
void DestroyHeldLocked(std::unordered_map<std::uint64_t, Held>* held, VkDevice device, Destroy destroy) {
  for (auto it = held->begin(); it != held->end();) {
    if (it->second.device != device) {
      ++it;
      continue;
    }
    if (it->second.let_go) destroy(device, reinterpret_cast<Handle>(static_cast<std::uintptr_t>(it->first)), nullptr);
    it = held->erase(it);
  }
}

void ForgetKeptDeviceLocked(Shaders& state, VkDevice device) {
  for (auto it = state.kept.begin(); it != state.kept.end();) {
    if (it->second->device != device) {
      ++it;
      continue;
    }
    if (it->second->changed != VK_NULL_HANDLE) RISHADE_VK_HOST(vkDestroyPipeline)(device, it->second->changed, nullptr);
    it = state.kept.erase(it);
  }
  RebuildKeptBitsLocked(state);
  for (auto it = state.retired.begin(); it != state.retired.end();) {
    if (it->device != device) {
      ++it;
      continue;
    }
    DestroyRetired(&*it);
    it = state.retired.erase(it);
  }
  DestroyHeldLocked<VkShaderModule>(&state.held_modules, device, RISHADE_VK_HOST(vkDestroyShaderModule));
  DestroyHeldLocked<VkPipelineLayout>(&state.held_layouts, device, RISHADE_VK_HOST(vkDestroyPipelineLayout));
  DestroyHeldLocked<VkRenderPass>(&state.held_passes, device, RISHADE_VK_HOST(vkDestroyRenderPass));
}

// What is watched from the start cannot be watched later: Roblox makes most of it once.
void SetWatchesLocked(Shaders& state) {
  const bool live = state.live_controls;
  const bool values = state.scene_on || state.fog_known || state.light_match.on;
  g_fog_wanted.store(state.fog_known, std::memory_order_release);
  g_values.store(values || live, std::memory_order_release);
  g_weather.store(state.scene_on || live, std::memory_order_release);
  g_scene_watch.store(values, std::memory_order_release);
  g_join.store(state.look.Twinned() || state.scene_on || live, std::memory_order_release);
  g_clock_wanted.store(!state.sky.empty() || live, std::memory_order_release);
  g_live.store(live, std::memory_order_release);
  g_active.store(state.trace || state.hide_interface || !state.sky.empty() || state.look.Any() || live,
                 std::memory_order_release);
}

void FindSceneNeedsLocked(Shaders& state) {
  state.scene_on = state.weather != WeatherKind::kNone || state.look.Scene();
  state.depth_wanted = state.weather_depth && (state.weather != WeatherKind::kNone || state.look.Depth());
  state.fog_known = !state.sky.empty() && SkyUsesMaps(state.sky) && SkyFogColour(state.sky, state.fog);
}

void StartSkyMapsLocked(Shaders& state) {
  if (state.sky.empty() || !SkyUsesMaps(state.sky) || state.maps.valid()) return;
  const std::uint32_t size = state.map_size;
  state.maps = std::async(std::launch::async, [size] {
                 return std::make_shared<const SkyMaps>(GenerateSkyMaps(size));
               }).share();
}

VkDescriptorSet PicturesFor(VkCommandBuffer commands, VkPipelineLayout layout) {
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  const auto tenure = state.tenures.find(Key(commands));
  if (tenure == state.tenures.end()) return VK_NULL_HANDLE;
  bool fits = layout == tenure->second.layout;
  if (!fits) {
    const auto known = state.layouts.find(Key(layout));
    fits = known != state.layouts.end() && known->second.shapes.size() >= 2 && known->second.shapes[1].one_picture &&
           known->second.shapes[1].picture_stages == tenure->second.picture_stages;
  }
  if (!fits) {
    SayOnceLocked(state, "sky: a set bound through another layout was left where the sky's pictures go");
    return VK_NULL_HANDLE;
  }
  SayOnceLocked(state, "sky: Roblox's sky picture gives way to RiShade's pictures as it is bound");
  return tenure->second.pictures;
}

void NameSetBufferLocked(Shaders& state, VkDescriptorSet set, const VkDescriptorBufferInfo& info) {
  const std::uint64_t key = Key(set);
  if (state.set_buffers.size() >= kMostSetBuffers && state.set_buffers.count(key) == 0) return;
  state.set_buffers[key] = SetBuffer{info.buffer, info.offset, info.range};
}

void RememberTemplate(VkDescriptorUpdateTemplate made, const VkDescriptorUpdateTemplateCreateInfo* info) {
  const bool fog = g_values.load(std::memory_order_relaxed);
  const bool join = g_join.load(std::memory_order_relaxed);
  if ((!fog && !join) || info == nullptr || made == VK_NULL_HANDLE ||
      info->templateType != VK_DESCRIPTOR_UPDATE_TEMPLATE_TYPE_DESCRIPTOR_SET || info->pDescriptorUpdateEntries == nullptr) {
    return;
  }
  for (std::uint32_t i = 0; i < info->descriptorUpdateEntryCount; ++i) {
    const VkDescriptorUpdateTemplateEntry& entry = info->pDescriptorUpdateEntries[i];
    if (entry.dstBinding != 0 || entry.dstArrayElement != 0 || entry.descriptorCount == 0) continue;
    Shaders& state = State();
    std::lock_guard<std::mutex> lock(state.mutex);
    if (fog && IsUniformBuffer(entry.descriptorType)) {
      state.templates[Key(made)] = TemplateFirst{entry.offset};
      RebuildTemplatesLocked(state);
    } else if (join && entry.descriptorType == VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER) {
      NamePictureTemplateLocked(Key(made), entry.offset);
    }
    return;
  }
}

void ForgetTemplate(VkDescriptorUpdateTemplate gone) {
  if (g_join.load(std::memory_order_relaxed) && PictureTemplateOffset(Key(gone)) != kNoOffset) {
    Shaders& state = State();
    std::lock_guard<std::mutex> lock(state.mutex);
    NamePictureTemplateLocked(Key(gone), kNoOffset);
  }
  if ((g_templates.load(std::memory_order_relaxed) & BloomBit(Key(gone))) == 0) return;
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  if (state.templates.erase(Key(gone)) != 0) RebuildTemplatesLocked(state);
}

void RememberTemplateUpdate(VkDescriptorSet set, VkDescriptorUpdateTemplate with, const void* data) {
  if (data != nullptr && g_join.load(std::memory_order_relaxed)) {
    const std::uint64_t offset = PictureTemplateOffset(Key(with));
    if (offset != kNoOffset) {
      VkDescriptorImageInfo info{};
      std::memcpy(&info, static_cast<const unsigned char*>(data) + offset, sizeof(info));
      if (ViewMayBeTarget(Key(info.imageView))) {
        Shaders& state = State();
        std::lock_guard<std::mutex> lock(state.mutex);
        NameSetPictureLocked(state, set, info);
      }
    }
  }
  if (!g_values.load(std::memory_order_relaxed)) return;
  const bool trace = g_trace.load(std::memory_order_relaxed);
  if (trace) g_template_updates.fetch_add(1, std::memory_order_relaxed);
  if (data == nullptr || (g_templates.load(std::memory_order_relaxed) & BloomBit(Key(with))) == 0) return;
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  const auto known = state.templates.find(Key(with));
  if (known == state.templates.end()) return;
  if (trace) g_template_names.fetch_add(1, std::memory_order_relaxed);
  VkDescriptorBufferInfo info{};
  std::memcpy(&info, static_cast<const unsigned char*>(data) + known->second.offset, sizeof(info));
  NameSetBufferLocked(state, set, info);
}

void TraceSceneValuesLocked(Shaders& state, VkCommandBuffer commands, VkPipelineLayout layout, std::uint64_t memory,
                            const unsigned char* block) {
  ++state.scene_calls;
  TracedValues& kept = state.traced_values[Key(commands)];
  kept.memory = memory;
  kept.at = block;
  kept.call = state.scene_calls;
  std::memcpy(kept.copy, block, sizeof(kept.copy));
  if (state.scene_calls > 8 && (state.scene_calls % 400 != 0 || state.scene_calls > 4000)) return;
  float values[82];
  std::memcpy(values, block, sizeof(values));
  const auto known = state.layouts.find(Key(layout));
  const double seconds = std::chrono::duration<double>(std::chrono::steady_clock::now() - state.start).count();
  Log("trace: scene values #%d (layout L%d) at %.3f s: clock %.4f, exposure %.3f", state.scene_calls,
      known == state.layouts.end() ? 0 : known->second.trace_id, seconds, values[79], values[81]);
  for (int row = 0; row < 13; ++row) {
    Log("trace: scene values #%d at %3d: %14.6f %14.6f %14.6f %14.6f", state.scene_calls, row * 16, values[row * 4],
        values[row * 4 + 1], values[row * 4 + 2], values[row * 4 + 3]);
  }
}

void TraceValuesAgain(VkCommandBuffer commands, const char* when, bool last) {
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  const auto kept = state.traced_values.find(Key(commands));
  if (kept == state.traced_values.end()) return;
  const auto mapped = state.memory_maps.find(kept->second.memory);
  if (mapped != state.memory_maps.end() && mapped->second.data != nullptr && kept->second.at >= mapped->second.data) {
    const std::size_t size = sizeof(kept->second.copy);
    std::size_t first = size;
    for (std::size_t i = 0; i < size; ++i) {
      if (kept->second.at[i] != kept->second.copy[i]) {
        first = i;
        break;
      }
    }
    const std::string key = std::string(when) + (first == size ? ": the same as when its set was bound"
                                                              : ": changed since its set was bound");
    const int seen = ++state.value_checks[key];
    if (seen <= 3) {
      Log("trace: scene values #%d at %s%s", kept->second.call, key.c_str(),
          first == size ? "" : Format(" (first at offset %zu)", first).c_str());
    }
  }
  if (last) state.traced_values.erase(kept);
}

void TracePassLocked(Shaders& state, VkRenderPass pass, const std::vector<std::string>& lines) {
  std::string shape;
  for (const std::string& line : lines) shape += line + "\n";
  const auto inserted = state.pass_shapes.emplace(shape, static_cast<int>(state.pass_shapes.size()) + 1);
  if (inserted.second) {
    for (const std::string& line : lines) Log("trace: render pass R%d %s", inserted.first->second, line.c_str());
  }
  state.pass_ids[Key(pass)] = inserted.first->second;
}

template <typename Reference>
std::string TraceReferences(const char* name, const Reference* references, std::uint32_t count) {
  std::string text;
  for (std::uint32_t i = 0; references != nullptr && i < count; ++i) {
    if (references[i].attachment == VK_ATTACHMENT_UNUSED) continue;
    text += Format(" %s a%u@%d", name, references[i].attachment, static_cast<int>(references[i].layout));
  }
  return text;
}

template <typename Attachment>
std::string TraceAttachment(std::uint32_t index, const Attachment& attachment) {
  return Format("attachment %u: format %d, %d samples, load %d store %d, stencil load %d store %d, layout %d > %d", index,
                static_cast<int>(attachment.format), static_cast<int>(attachment.samples),
                static_cast<int>(attachment.loadOp), static_cast<int>(attachment.storeOp),
                static_cast<int>(attachment.stencilLoadOp), static_cast<int>(attachment.stencilStoreOp),
                static_cast<int>(attachment.initialLayout), static_cast<int>(attachment.finalLayout));
}

template <typename Info>
void TracePass(VkRenderPass pass, const Info& info) {
  std::vector<std::string> lines;
  for (std::uint32_t i = 0; info.pAttachments != nullptr && i < info.attachmentCount; ++i) {
    lines.push_back(TraceAttachment(i, info.pAttachments[i]));
  }
  for (std::uint32_t i = 0; info.pSubpasses != nullptr && i < info.subpassCount; ++i) {
    const auto& subpass = info.pSubpasses[i];
    std::string line = Format("subpass %u:", i);
    line += TraceReferences("colour", subpass.pColorAttachments, subpass.colorAttachmentCount);
    line += TraceReferences("resolve", subpass.pResolveAttachments,
                            subpass.pResolveAttachments == nullptr ? 0 : subpass.colorAttachmentCount);
    line += TraceReferences("depth", subpass.pDepthStencilAttachment,
                            subpass.pDepthStencilAttachment == nullptr ? 0 : 1);
    line += TraceReferences("input", subpass.pInputAttachments, subpass.inputAttachmentCount);
    lines.push_back(line);
  }
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  TracePassLocked(state, pass, lines);
}

void TraceFrame(VkFramebuffer frame, const VkFramebufferCreateInfo& info) {
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  const auto pass = state.pass_ids.find(Key(info.renderPass));
  std::string shape = Format("for R%d, %u x %u:", pass == state.pass_ids.end() ? 0 : pass->second, info.width, info.height);
  for (std::uint32_t i = 0; info.pAttachments != nullptr && i < info.attachmentCount; ++i) {
    const auto view = state.traced_views.find(Key(info.pAttachments[i]));
    const auto image = view == state.traced_views.end() ? state.traced_images.end() : state.traced_images.find(view->second);
    if (image == state.traced_images.end()) {
      shape += " [not one Roblox made]";
    } else {
      shape += Format(" [format %d, %d samples, %u x %u, usage 0x%x]", static_cast<int>(image->second.format),
                      image->second.samples, image->second.extent.width, image->second.extent.height,
                      static_cast<unsigned>(image->second.usage));
    }
  }
  const auto inserted = state.frame_shapes.emplace(shape, static_cast<int>(state.frame_shapes.size()) + 1);
  if (inserted.second) Log("trace: framebuffer F%d %s", inserted.first->second, shape.c_str());
  state.frame_ids[Key(frame)] = inserted.first->second;
}

void TraceBegunPass(VkCommandBuffer commands, VkRenderPass pass, VkFramebuffer frame) {
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  const auto pass_id = state.pass_ids.find(Key(pass));
  const auto frame_id = state.frame_ids.find(Key(frame));
  const std::uint64_t marker = (1ull << 63) |
                               (static_cast<std::uint64_t>(pass_id == state.pass_ids.end() ? 0 : pass_id->second) << 20) |
                               static_cast<std::uint64_t>(frame_id == state.frame_ids.end() ? 0 : frame_id->second);
  std::vector<std::uint64_t>& order = state.bound[Key(commands)];
  if (order.size() < 512) order.push_back(marker);
}

unsigned char* SceneBlockLocked(Shaders& state, VkDescriptorSet set, std::uint32_t dynamic_offset,
                                std::uint64_t* memory, const char** why, VkDeviceSize* room) {
  const auto named = state.set_buffers.find(Key(set));
  if (named == state.set_buffers.end()) {
    *why = "the set that names the scene's values was not seen";
    return nullptr;
  }
  const auto placed = state.buffer_places.find(Key(named->second.buffer));
  if (placed == state.buffer_places.end()) {
    *why = "the buffer of the scene's values was not seen";
    return nullptr;
  }
  const auto mapped = state.memory_maps.find(Key(placed->second.memory));
  if (mapped == state.memory_maps.end() || mapped->second.data == nullptr) {
    *why = "the scene's values are not kept in mapped memory";
    return nullptr;
  }
  const VkDeviceSize in_buffer = named->second.offset + dynamic_offset;
  const VkDeviceSize in_memory = placed->second.offset + in_buffer;
  const bool range_fits = named->second.range == VK_WHOLE_SIZE || named->second.range >= kSceneBytes;
  const bool map_fits = in_memory >= mapped->second.offset &&
                        (mapped->second.size == VK_WHOLE_SIZE ||
                         in_memory - mapped->second.offset + kSceneBytes <= mapped->second.size);
  if (!range_fits || !map_fits) {
    *why = "the scene's values lie outside what is mapped";
    return nullptr;
  }
  *memory = Key(placed->second.memory);
  if (room != nullptr) {
    const VkDeviceSize mapped_room = mapped->second.size == VK_WHOLE_SIZE
                                         ? VK_WHOLE_SIZE
                                         : mapped->second.size - (in_memory - mapped->second.offset);
    const VkDeviceSize named_room = named->second.range == VK_WHOLE_SIZE ? mapped_room : named->second.range;
    *room = named_room == VK_WHOLE_SIZE ? kSceneBytes : std::min(named_room, mapped_room);
  }
  return mapped->second.data + (in_memory - mapped->second.offset);
}

void NoteSkyInPassLocked(Shaders& state, VkCommandBuffer commands) {
  Recording& recording = RecordingFor(commands);
  recording.sky_in_pass = true;
  const auto extent = state.frame_extents.find(Key(recording.frame));
  if (extent != state.frame_extents.end()) recording.scene_extent = extent->second;
  if (!state.depth_wanted || recording.depth != VK_NULL_HANDLE) return;
  const auto held = state.frame_depths.find(Key(recording.frame));
  const auto pass = state.passes.find(Key(recording.pass));
  if (held == state.frame_depths.end() || pass == state.passes.end() || pass->second.depth < 0) return;
  const auto image = state.depth_images.find(held->second);
  if (image == state.depth_images.end()) return;
  if (!image->second.readable) {
    SayOnceLocked(state, "weather: the game's depth picture is not read: it was made in a way that cannot be read");
    return;
  }
  if (!pass->second.depth_kept) {
    SayOnceLocked(state, "weather: the game's depth picture is not read: the game does not keep it after its scene");
    return;
  }
  recording.depth = reinterpret_cast<VkImage>(static_cast<std::uintptr_t>(held->second));
  recording.depth_layout = pass->second.depth_last;
  recording.depth_lent = false;
}

void MatchFogLocked(Shaders& state, unsigned char* block) {
  float plain = 0.0f;
  float exposure = 0.0f;
  float own[3] = {0.0f, 0.0f, 0.0f};
  std::memcpy(&plain, block + kFogParamsEnd, sizeof(plain));
  std::memcpy(&exposure, block + kExposure, sizeof(exposure));
  std::memcpy(own, block + kFogColour, sizeof(own));
  if (!(plain != 0.0f)) {
    SayOnceLocked(state, "sky: this game's haze takes its colour from the sky's own picture");
    return;
  }
  if (!std::isfinite(exposure) || exposure < 0.001f || exposure > 1000.0f) return;
  float wanted[3];
  for (int i = 0; i < 3; ++i) wanted[i] = SkyFogValue(state.fog[i], exposure);
  if (std::memcmp(own, wanted, sizeof(wanted)) == 0) return;
  std::memcpy(block + kFogColour, wanted, sizeof(wanted));
  SayOnceLocked(state, Format("sky: plain fog takes the sky's colour; how far it lets one see is the game's (its own "
                              "colour was %.3f %.3f %.3f, exposure %.2f)",
                              own[0], own[1], own[2], exposure));
}

void MatchLightLocked(Shaders& state, unsigned char* block, VkDeviceSize room) {
  LitBlock now;
  std::memcpy(now.lamp, block + kLampColourAt, sizeof(now.lamp));
  std::memcpy(now.ambient, block + kAmbientAt, sizeof(now.ambient));
  std::memcpy(now.sky, block + kSkyAmbientAt, sizeof(now.sky));
  float exposure = 0.0f;
  std::memcpy(&exposure, block + kExposure, sizeof(exposure));
  for (int i = 0; i < 3; ++i) {
    if (!std::isfinite(now.lamp[i]) || !std::isfinite(now.ambient[i]) || !std::isfinite(now.sky[i])) return;
  }
  if (!std::isfinite(exposure) || exposure < 0.001f || exposure > 1000.0f) return;
  const auto known = state.lit_blocks.find(block);
  const bool seen = known != state.lit_blocks.end();
  const bool lamp_done = seen && std::memcmp(now.lamp, known->second.lamp, sizeof(now.lamp)) == 0;
  const bool ambient_done = seen && std::memcmp(now.ambient, known->second.ambient, sizeof(now.ambient)) == 0;
  const bool sky_done = seen && std::memcmp(now.sky, known->second.sky, sizeof(now.sky)) == 0;
  if (lamp_done && ambient_done && sky_done) return;
  const float scale = 4.0f * exposure;
  LitBlock made = now;
  if (!lamp_done) SkyLitValue(state.light_match, now.lamp, true, scale, made.lamp);
  if (!ambient_done) SkyLitValue(state.light_match, now.ambient, false, scale, made.ambient);
  if (!sky_done) SkyLitValue(state.light_match, now.sky, false, scale, made.sky);
  std::memcpy(block + kLampColourAt, made.lamp, sizeof(made.lamp));
  std::memcpy(block + kAmbientAt, made.ambient, sizeof(made.ambient));
  std::memcpy(block + kSkyAmbientAt, made.sky, sizeof(made.sky));
  if (room >= kAmbientCubeEnd && !ambient_done) {
    for (std::size_t at = kAmbientNoCubeAt; at < kAmbientCubeEnd; at += 16) {
      float one[3];
      float lit[3];
      std::memcpy(one, block + at, sizeof(one));
      if (!std::isfinite(one[0]) || !std::isfinite(one[1]) || !std::isfinite(one[2])) continue;
      SkyLitValue(state.light_match, one, false, scale, lit);
      std::memcpy(block + at, lit, sizeof(lit));
    }
  }
  if (state.lit_blocks.size() >= kMostLitBlocks) state.lit_blocks.clear();
  state.lit_blocks[block] = made;
  SayOnceLocked(state, Format("sky: the game's light follows the sky, never brighter than the game set it: its lamp "
                              "%.2f %.2f %.2f becomes %.2f %.2f %.2f, its ambient light %.2f %.2f %.2f becomes %.2f "
                              "%.2f %.2f",
                              now.lamp[0], now.lamp[1], now.lamp[2], made.lamp[0], made.lamp[1], made.lamp[2],
                              now.ambient[0], now.ambient[1], now.ambient[2], made.ambient[0], made.ambient[1],
                              made.ambient[2]));
}

void CommitScene(VkCommandBuffer commands, Recording* recording) {
  recording->sky_in_pass = false;
  if (!g_scene_watch.load(std::memory_order_relaxed)) return;
  const VkDescriptorSet set = recording->globals_set;
  if (set == VK_NULL_HANDLE) return;
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  const char* why = "";
  std::uint64_t memory = 0;
  VkDeviceSize room = 0;
  unsigned char* block = SceneBlockLocked(state, set, recording->globals_offset, &memory, &why, &room);
  if (block == nullptr) {
    recording->scene = nullptr;
    if (state.scene_on) SayOnceLocked(state, SceneTag(state) + " waits: " + why);
    if (state.fog_known) SayOnceLocked(state, std::string("sky: plain fog keeps the game's colour: ") + why);
    return;
  }
  if (state.trace) TraceSceneValuesLocked(state, commands, recording->globals_layout, memory, block);
  if (state.fog_known) MatchFogLocked(state, block);
  if (state.light_match.on) MatchLightLocked(state, block, room);
  if (state.scene_on) {
    recording->scene = block;
    recording->scene_memory = memory;
  }
}

}

std::vector<std::string> SkyShaderNames() {
  std::vector<std::string> names;
  for (const DataEntry& entry : Data().entries) names.push_back(entry.name);
  return names;
}

SkyShaderCode FindSkyShader(std::string_view name) {
  const ShaderData& data = Data();
  for (const DataEntry& entry : data.entries) {
    if (entry.name == name) return SkyShaderCode{data.words.data() + entry.offset / 4, entry.size, entry.maps};
  }
  return {};
}

std::vector<std::string> SkyNames() {
  constexpr std::string_view suffix = ".classic_globals";
  std::vector<std::string> names;
  for (const DataEntry& entry : Data().entries) {
    if (entry.name.size() > suffix.size() &&
        std::string_view(entry.name).substr(entry.name.size() - suffix.size()) == suffix) {
      names.push_back(entry.name.substr(0, entry.name.size() - suffix.size()));
    }
  }
  return names;
}

bool IsSkyName(std::string_view name) {
  const std::vector<std::string> names = SkyNames();
  return std::find(names.begin(), names.end(), name) != names.end();
}

bool SkyUsesMaps(std::string_view name) { return FindSkyShader(std::string(name) + ".classic_globals").maps; }

bool SkyFogColour(std::string_view sky, float shown[3]) {
  struct Fog {
    std::string_view sky;
    float shown[3];
  };
  static constexpr Fog kFog[] = {
      {"clear", {0.81f, 0.88f, 0.91f}},  {"clouds", {0.84f, 0.88f, 0.89f}}, {"sunset", {0.75f, 0.60f, 0.37f}},
      {"rain", {0.45f, 0.49f, 0.55f}},   {"storm", {0.24f, 0.28f, 0.33f}},  {"snow", {0.79f, 0.81f, 0.84f}},
      {"aurora", {0.15f, 0.20f, 0.25f}}, {"dusk", {0.64f, 0.48f, 0.47f}},
  };
  for (const Fog& fog : kFog) {
    if (fog.sky != sky) continue;
    std::copy(std::begin(fog.shown), std::end(fog.shown), shown);
    return true;
  }
  return false;
}

float SkyFogValue(float shown, float exposure) {
  const double y = std::clamp(static_cast<double>(shown), 0.0, 0.990);
  const double a = 1.0 - y;
  const double b = 1.29738 - 1.23941 * y;
  const double c = 0.39093 * y;
  const double x = (2.0 * c) / (b + std::sqrt(b * b + 4.0 * a * c));
  return static_cast<float>((x * 0.25) / std::max(static_cast<double>(exposure), 0.001));
}

bool PlanSkyPipeline(std::string_view sky, std::string_view vertex_shader, std::string_view fragment_shader,
                     bool depth_test, SkyPlan* plan) {
  *plan = SkyPlan{};
  if (sky.empty()) return false;
  std::string kind;
  if (vertex_shader == kClassicVertex && OneOf(fragment_shader, kClassicFragments)) {
    plan->family = SkyFamily::kClassic;
    plan->vertex = "classic_vertex";
    plan->globals = !Contains(fragment_shader, "Linear");
    plan->reflection = DrawsReflectedSky(fragment_shader, depth_test);
    plan->vertex_colour = plan->globals || Contains(fragment_shader, "VColor");
    kind = plan->globals ? "classic_globals" : "classic_plain";
  } else if (vertex_shader == kAtmosphereVertex && OneOf(fragment_shader, kAtmosphereFragments)) {
    plan->family = SkyFamily::kAtmosphere;
    plan->vertex = "adv_vertex";
    plan->globals = true;
    plan->params_in_fragment = true;
    plan->reflection =
        DrawsReflectedSky(fragment_shader, depth_test) || (depth_test && Contains(fragment_shader, "Env"));
    plan->linear = Contains(fragment_shader, "Linear");
    kind = "adv";
  } else {
    return false;
  }
  plan->rgbe = Contains(fragment_shader, "RGBE");
  plan->fragment = std::string(sky) + "." + kind + (plan->reflection ? "_env" : "");
  plan->maps = FindSkyShader(plan->fragment).maps;
  return true;
}

bool SkyPlanFits(const SkyPlan& plan, const std::vector<SkyBinding>& buffers, const std::vector<SkyBinding>& textures,
                 const std::vector<std::uint32_t>& vertex_locations, std::string* why) {
  why->clear();
  const SkyBinding* params = FindBinding(buffers, 1);
  const SkyBinding* globals = FindBinding(buffers, 0);
  const SkyBinding* texture = FindBinding(textures, 0);
  const auto has_location = [&vertex_locations](std::uint32_t location) {
    return std::find(vertex_locations.begin(), vertex_locations.end(), location) != vertex_locations.end();
  };
  if (plan.family == SkyFamily::kNone) {
    *why = "it is not a sky";
  } else if (params == nullptr || !IsUniformBuffer(params->type) || (params->stages & VK_SHADER_STAGE_VERTEX_BIT) == 0) {
    *why = "the vertex shader is not given the sky's values";
  } else if (plan.params_in_fragment && (params->stages & VK_SHADER_STAGE_FRAGMENT_BIT) == 0) {
    *why = "the pixel shader is not given the sky's values";
  } else if (plan.globals && (globals == nullptr || !IsUniformBuffer(globals->type) ||
                              (globals->stages & VK_SHADER_STAGE_FRAGMENT_BIT) == 0)) {
    *why = "the pixel shader is not given the scene's values";
  } else if (texture == nullptr || texture->type != VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER ||
             (texture->stages & VK_SHADER_STAGE_FRAGMENT_BIT) == 0) {
    *why = "the pixel shader is not given the sky's picture";
  } else if (!has_location(0) || !has_location(4) || (plan.family == SkyFamily::kClassic && !has_location(2))) {
    *why = "the sky's vertices are laid out differently";
  }
  return why->empty();
}

SkyPaint SkyPaintFor(const SkyPlan& plan, bool blended, VkBlendFactor source, VkBlendFactor destination,
                     VkBlendOp operation) {
  if (!plan.maps || !blended) return SkyPaint::kSky;
  const bool covers = operation == VK_BLEND_OP_ADD &&
                      (source == VK_BLEND_FACTOR_ONE || source == VK_BLEND_FACTOR_SRC_ALPHA) &&
                      (destination == VK_BLEND_FACTOR_ONE_MINUS_SRC_ALPHA || destination == VK_BLEND_FACTOR_ZERO);
  return covers ? SkyPaint::kSky : SkyPaint::kNothing;
}

bool SkyShaderIsKnown(std::string_view name, const ShaderInterface& shader, std::string* why) {
  why->clear();
  const bool classic_vertex = name == kClassicVertex;
  const bool atmosphere_vertex = name == kAtmosphereVertex;
  const bool classic_fragment = OneOf(name, kClassicFragments);
  const bool atmosphere_fragment = OneOf(name, kAtmosphereFragments);
  if (!classic_vertex && !atmosphere_vertex && !classic_fragment && !atmosphere_fragment) {
    *why = "not a sky shader";
    return false;
  }
  const bool atmosphere = atmosphere_vertex || atmosphere_fragment;
  const bool vertex = classic_vertex || atmosphere_vertex;
  const std::vector<ShaderVarying> between =
      atmosphere ? std::vector<ShaderVarying>{{0, 3}, {1, 2}, {2, 4}} : std::vector<ShaderVarying>{{0, 2}, {1, 4}};
  const std::vector<ShaderVarying> attributes =
      atmosphere ? std::vector<ShaderVarying>{{0, 3}, {4, 2}, {5, 4}} : std::vector<ShaderVarying>{{0, 4}, {2, 4}, {4, 2}};
  const std::vector<std::uint32_t> params_offsets =
      atmosphere ? std::vector<std::uint32_t>(std::begin(kAtmosphereParams), std::end(kAtmosphereParams))
                 : std::vector<std::uint32_t>(std::begin(kClassicParams), std::end(kClassicParams));
  const ShaderBlock* globals = FindShaderBlock(shader, 0, 0);
  const ShaderBlock* params = FindShaderBlock(shader, 0, 1);
  const bool wants_params = vertex || atmosphere_fragment;
  const bool wants_globals = atmosphere_fragment || (classic_fragment && !Contains(name, "Linear"));
  const auto globals_known = [globals] {
    return globals != nullptr && globals->offsets.size() >= std::size(kGlobalsOffsets) &&
           std::equal(std::begin(kGlobalsOffsets), std::end(kGlobalsOffsets), globals->offsets.begin());
  };
  if (vertex && shader.inputs != attributes) {
    *why = "its vertices are laid out differently";
  } else if (vertex && shader.outputs != between) {
    *why = "it hands other values to the pixel shader";
  } else if (!vertex && shader.inputs != between) {
    *why = "it takes other values from the vertex shader";
  } else if (!vertex && shader.outputs != std::vector<ShaderVarying>{{0, 4}}) {
    *why = "it writes something other than one colour";
  } else if (wants_params && (params == nullptr || params->offsets != params_offsets)) {
    *why = "the sky's values are laid out differently";
  } else if (!wants_params && params != nullptr) {
    *why = "it reads the sky's values";
  } else if (wants_globals && !globals_known()) {
    *why = "the scene's values are laid out differently";
  } else if (!wants_globals && globals != nullptr) {
    *why = "it reads the scene's values";
  } else if (!vertex && shader.textures != std::vector<ShaderTexture>{{1, 0}}) {
    *why = "it reads other pictures";
  } else if (vertex && !shader.textures.empty()) {
    *why = "it reads pictures";
  }
  return why->empty();
}

bool SkyLightFor(std::string_view sky, SkyLight* light) {
  struct Entry {
    std::string_view sky;
    float lamp[3];
    float ambient[3];
  };
  static constexpr Entry kEntries[] = {
      {"rain", {0.30f, 0.33f, 0.38f}, {0.72f, 0.76f, 0.84f}},  {"storm", {0.14f, 0.16f, 0.20f}, {0.52f, 0.56f, 0.66f}},
      {"snow", {0.55f, 0.58f, 0.64f}, {0.92f, 0.95f, 1.00f}},  {"sunset", {0.95f, 0.66f, 0.42f}, {0.85f, 0.74f, 0.70f}},
      {"dusk", {0.55f, 0.36f, 0.30f}, {0.60f, 0.52f, 0.62f}},  {"aurora", {0.10f, 0.14f, 0.22f}, {0.22f, 0.30f, 0.42f}},
  };
  for (const Entry& entry : kEntries) {
    if (entry.sky != sky) continue;
    if (light != nullptr) {
      light->on = true;
      for (int i = 0; i < 3; ++i) {
        light->lamp[i] = entry.lamp[i];
        light->ambient[i] = entry.ambient[i];
      }
      light->lamp_floor = 0.06f;
      light->ambient_floor = 0.10f;
    }
    return true;
  }
  return false;
}

void SkyLitValue(const SkyLight& light, const float original[3], bool lamp, float scale, float out[3]) {
  const float* share = lamp ? light.lamp : light.ambient;
  const float most = std::max(share[0], std::max(share[1], share[2]));
  const float floor_level = (lamp ? light.lamp_floor : light.ambient_floor) / std::max(scale, 1.0e-6f);
  for (int i = 0; i < 3; ++i) {
    const float held = std::max(original[i], 0.0f);
    const float tinted = held * share[i];
    const float least = std::min(held, floor_level * (most > 0.0f ? share[i] / most : 1.0f));
    out[i] = light.on ? std::min(held, std::max(tinted, least)) : original[i];
  }
}

void SetSkyInGame(bool in_game) {
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  g_in_game.store(in_game || state.everywhere, std::memory_order_release);
}

SkyClock SkyClockAt(double seconds) {
  const double wrapped = std::fmod(std::max(seconds, 0.0), kClockWrapSeconds);
  SkyClock clock;
  clock.turn = static_cast<float>(0.5 - 0.5 * std::cos(kTau * wrapped / kTurnSeconds));
  clock.pace = static_cast<float>(wrapped * kPacePerSecond);
  clock.seconds = static_cast<float>(wrapped);
  return clock;
}

void ConfigureSkyShaders(const SkyOptions& options) {
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  state.trace = options.trace_pipelines;
  state.hide_interface = options.hide_interface;
  state.keep_interface_boxes = options.keep_interface_boxes;
  state.look = options.look;
  state.clock_rate = options.clock_rate > 0.0 ? options.clock_rate : 1.0;
  state.weather = WeatherKind::kNone;
  state.weather_depth = options.weather == 1;
  state.scene_on = false;
  state.depth_wanted = false;
  state.fog_known = false;
  state.everywhere = options.everywhere;
  state.live_controls = options.live_controls;
  state.light_match = SkyLight();
  state.lit_blocks.clear();
  state.own_images.clear();
  state.own_views.clear();
  state.shown_frames.clear();
  state.frame_extents.clear();
  state.shown_steps = 0;
  state.other_steps = 0;
  for (auto& slot : g_scene_layouts) slot.store(0, std::memory_order_release);
  state.binds_since_weather = kWeatherSkyBinds;
  state.weather_slot = 0;
  state.passes.clear();
  state.frame_depths.clear();
  state.depth_images.clear();
  state.depth_views.clear();
  state.last_pass_code.clear();
  state.edited.clear();
  state.pipeline_labels.clear();
  state.bound.clear();
  state.bind_orders.clear();
  state.sky.clear();
  state.names.clear();
  state.meanings.clear();
  state.classic_changed.clear();
  state.atmosphere_changed.clear();
  state.start = std::chrono::steady_clock::now();
  state.maps = std::shared_future<std::shared_ptr<const SkyMaps>>();
  state.map_size = options.map_size != 0 ? options.map_size : kSkyMapSize;
  if (!options.sky.empty()) {
    if (IsSkyName(options.sky)) {
      state.sky = options.sky;
    } else {
      Log("sky: \"%.40s\" is not a sky RiShade has; Roblox's own sky stays", options.sky.c_str());
    }
  }
  const bool wanted = state.trace || state.hide_interface || !state.sky.empty() || state.look.Any() || state.live_controls;
  if (wanted) {
    std::size_t pos = 0;
    bool classic_vertex = false;
    bool atmosphere_vertex = false;
    while (pos < options.shader_pack.size()) {
      std::size_t sep = options.shader_pack.find(L':', pos);
      std::wstring one_pack = sep == std::wstring::npos
          ? options.shader_pack.substr(pos)
          : options.shader_pack.substr(pos, sep - pos);
      pos = sep == std::wstring::npos ? options.shader_pack.size() : sep + 1;
      if (one_pack.empty()) continue;
      std::string bytes;
      std::vector<ShaderPackEntry> entries;
      if (ReadWholeFile(one_pack, kLargestShaderPack, &bytes) &&
          ReadShaderPack(bytes, &entries)) {
      for (const ShaderPackEntry& entry : entries) {
        const CodeKey key{HashShaderCode(bytes.data() + entry.offset, entry.size), entry.size};
        const bool classic = entry.name == kClassicVertex || OneOf(entry.name, kClassicFragments);
        const bool atmosphere = entry.name == kAtmosphereVertex || OneOf(entry.name, kAtmosphereFragments);
        classic_vertex = classic_vertex || entry.name == kClassicVertex;
        atmosphere_vertex = atmosphere_vertex || entry.name == kAtmosphereVertex;
        auto [name, inserted] = state.names.emplace(key, entry.name);
        if (!inserted) {
          if (classic || atmosphere) {
            name->second = entry.name;
            state.meanings[HashShaderMeaning(bytes.data() + entry.offset, entry.size)] = entry.name;
          }
          continue;
        }
        state.meanings.emplace(HashShaderMeaning(bytes.data() + entry.offset, entry.size), entry.name);
        if (!classic && !atmosphere) continue;
        std::vector<std::uint32_t> words(entry.size / 4);
        std::memcpy(words.data(), bytes.data() + entry.offset, words.size() * 4);
        ShaderInterface shader;
        std::string why;
        if (!ReadShaderInterface(words.data(), words.size(), &shader)) why = "it cannot be read";
        if (why.empty()) SkyShaderIsKnown(entry.name, shader, &why);
        std::string& changed = classic ? state.classic_changed : state.atmosphere_changed;
        if (!why.empty() && changed.empty()) changed = entry.name + ": " + why;
      }
      }
    }
    if (!classic_vertex && state.classic_changed.empty()) state.classic_changed = "SkyVS is missing";
    if (!atmosphere_vertex && state.atmosphere_changed.empty()) state.atmosphere_changed = "AdvSkyVS is missing";
    if (!state.names.empty() && options.weather != 0) state.weather = WeatherKindFor(state.sky);
    if (state.weather != WeatherKind::kNone) {
      Log("weather: %s falls over the whole picture, not only in the sky; it goes into the step Roblox finishes the "
          "game's picture with, before its interface is drawn%s",
          WeatherName(state.weather), state.weather_depth ? "" : " (test switch: the game's depth picture is not read)");
    }
    if (state.names.empty()) {
      Log("sky: Roblox's shader pack could not be read, so its shaders cannot be told apart; nothing is changed");
      state.sky.clear();
      state.hide_interface = false;
      state.look = ShaderLook();
      state.live_controls = false;
    } else if (!state.sky.empty()) {
      Log("sky: %s is chosen; Roblox's sky shaders are replaced when it builds its sky pipelines (%zu shaders known)",
          state.sky.c_str(), state.names.size());
      if (!state.classic_changed.empty()) {
        Log("sky: skies without an Atmosphere keep Roblox's own: %s", state.classic_changed.c_str());
      }
      if (!state.atmosphere_changed.empty()) {
        Log("sky: skies with an Atmosphere keep Roblox's own: %s", state.atmosphere_changed.c_str());
      }
    }
    if (state.hide_interface) {
      Log(state.keep_interface_boxes ? "sky: test switch: of Roblox's interface only the boxes are drawn"
                                     : "sky: test switch: Roblox's interface is not drawn");
    }
    if (state.look.Plain() || state.look.Joined()) {
      LastPassDone all;
      all.sharpen = all.colour = all.vignette = all.bloom = all.motion_blur = true;
      Log("shaders: %s; they go into the step Roblox finishes the game's picture with, before its interface is drawn",
          ShaderLookText(state.look, all).c_str());
    }
    if (state.look.Scene()) {
      Log("shaders: %s; they are worked out from the game's own picture and its depth picture in the same step, in a "
          "game only",
          SceneLookText(state.look).c_str());
    }
  }
  FindSceneNeedsLocked(state);
  state.set_buffers.clear();
  state.buffer_places.clear();
  state.memory_maps.clear();
  state.templates.clear();
  RebuildTemplatesLocked(state);
  if (options.light_match && !state.sky.empty() && SkyLightFor(state.sky, &state.light_match)) {
    Log("sky: the game's light is dimmed and tinted toward %s where it is brighter than that sky's light",
        state.sky.c_str());
  }
  g_in_game.store(true, std::memory_order_release);
  StartSkyMapsLocked(state);
  g_trace.store(state.trace, std::memory_order_release);
  SetWatchesLocked(state);
}

void UpdateSkyShaderLook(const ShaderLook& look) {
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  if (!state.live_controls) return;
  const ShaderLook before = state.look;
  const bool scene = state.scene_on;
  const bool depth = state.depth_wanted;
  state.look = look;
  FindSceneNeedsLocked(state);
  SetWatchesLocked(state);
  // The other strengths are handed to the shaders each frame.
  const bool same = before.sharpen == look.sharpen && before.vibrance == look.vibrance &&
                    before.contrast == look.contrast && before.warmth == look.warmth &&
                    before.vignette == look.vignette && before.bloom == look.bloom &&
                    before.motion_blur == look.motion_blur && before.Glow() == look.Glow() &&
                    scene == state.scene_on && depth == state.depth_wanted;
  if (!same) TurnLookLocked(state);
}

void UpdateSkyShaderSky(std::string_view sky) {
  if (!sky.empty() && !IsSkyName(sky)) return;
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  if (!state.live_controls || state.sky == sky) return;
  state.sky.assign(sky);
  state.weather = WeatherKindFor(state.sky);
  state.light_match = SkyLight();
  FindSceneNeedsLocked(state);
  StartSkyMapsLocked(state);
  SetWatchesLocked(state);
  TurnLookLocked(state);
}

void SweepSkyLeftovers() {
  if (!g_live.load(std::memory_order_acquire)) return;
  std::vector<Retired> gone;
  {
    Shaders& state = State();
    std::lock_guard<std::mutex> lock(state.mutex);
    const auto now = std::chrono::steady_clock::now();
    for (auto it = state.retired.begin(); it != state.retired.end();) {
      if (now - it->since < kRetiredFor) {
        ++it;
        continue;
      }
      gone.push_back(std::move(*it));
      it = state.retired.erase(it);
    }
  }
  for (Retired& one : gone) DestroyRetired(&one);
}

void RememberSkyDevice(VkDevice device, VkPhysicalDevice physical_device,
                       const VkPhysicalDeviceMemoryProperties& memory) {
  if (!g_active.load(std::memory_order_acquire) || device == VK_NULL_HANDLE) return;
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  DeviceInfo info;
  info.physical = physical_device;
  info.memory = memory;
  state.devices[Key(device)] = std::move(info);
}

void ForgetSkyDevice(VkDevice device) {
  if (!g_active.load(std::memory_order_acquire)) return;
  Shaders& state = State();
  std::vector<VkShaderModule> modules;
  {
    std::lock_guard<std::mutex> lock(state.mutex);
    for (auto it = state.own_modules.begin(); it != state.own_modules.end();) {
      if (it->first.first == Key(device)) {
        if (it->second != VK_NULL_HANDLE) modules.push_back(it->second);
        it = state.own_modules.erase(it);
      } else {
        ++it;
      }
    }
    ForgetKeptDeviceLocked(state, device);
    state.sky_pipelines.clear();
    RebuildBloomLocked(state);
    state.pipeline_labels.clear();
    state.bound.clear();
    const PostVk host = HostPost();
    for (auto& twin : state.twins) {
      if (twin.second.device != device) continue;
      if (twin.second.pipeline != VK_NULL_HANDLE) RISHADE_VK_HOST(vkDestroyPipeline)(device, twin.second.pipeline, nullptr);
      for (const VkPipeline extra : twin.second.weather) {
        if (extra != VK_NULL_HANDLE) RISHADE_VK_HOST(vkDestroyPipeline)(device, extra, nullptr);
      }
    }
    state.twins.clear();
    for (auto& image : state.depth_images) {
      if (image.second.own != VK_NULL_HANDLE) {
        RISHADE_VK_HOST(vkDestroyImageView)(image.second.device, image.second.own, nullptr);
      }
    }
    state.depth_images.clear();
    state.depth_views.clear();
    state.frame_depths.clear();
    state.passes.clear();
    g_twins.store(0, std::memory_order_release);
    for (auto& joined : state.joined) FreePostPictures(host, joined.second.device, &joined.second.pictures);
    state.joined.clear();
    const auto post = state.post.find(Key(device));
    if (post != state.post.end()) {
      for (const VkPipelineLayout layout : post->second.layouts) {
        RISHADE_VK_HOST(vkDestroyPipelineLayout)(device, layout, nullptr);
      }
      FreePostShared(host, &post->second.shared);
      state.post.erase(post);
    }
    state.join_layouts.clear();
    state.target_images.clear();
    state.target_views.clear();
    RebuildViewBitsLocked(state);
    state.set_pictures.clear();
    state.frames.clear();
    state.pending.clear();
    state.awaiting.clear();
    state.secondary.clear();
    g_pending.store(0, std::memory_order_release);
    g_awaiting.store(0, std::memory_order_release);
    g_secondary.store(0, std::memory_order_release);
    for (TemplateSlot& slot : g_picture_templates) {
      slot.key.store(0, std::memory_order_release);
      slot.offset.store(kNoOffset, std::memory_order_release);
    }
    if (state.trace) {
      Log("trace: %llu sets filled from templates, %llu of them named a buffer first (%zu sets, %zu templates kept)",
          static_cast<unsigned long long>(g_template_updates.exchange(0)),
          static_cast<unsigned long long>(g_template_names.exchange(0)), state.set_buffers.size(),
          state.templates.size());
    }
    state.tenures.clear();
    RebuildTenuresLocked(state);
    state.set_buffers.clear();
    state.buffer_places.clear();
    state.memory_maps.clear();
    state.templates.clear();
    RebuildTemplatesLocked(state);
    for (auto it = state.queues.begin(); it != state.queues.end();) {
      it = it->second.device == device ? state.queues.erase(it) : std::next(it);
    }
    const auto known = state.devices.find(Key(device));
    if (known != state.devices.end()) {
      ReleaseMapsLocked(device, &known->second);
      state.devices.erase(known);
    }
    NoteUploadsLocked(state);
  }
  for (const VkShaderModule module : modules) RISHADE_VK_HOST(vkDestroyShaderModule)(device, module, nullptr);
}

namespace {

void TraceBoundPipeline(VkCommandBuffer commands, VkPipeline pipeline) {
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  std::vector<std::uint64_t>& order = state.bound[Key(commands)];
  if (order.size() < 512) order.push_back(Key(pipeline));
}

void TraceBindOrder(VkCommandBuffer commands) {
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  const auto recorded = state.bound.find(Key(commands));
  if (recorded == state.bound.end()) return;
  std::string order;
  std::string last;
  int repeats = 0;
  const auto flush = [&order, &last, &repeats] {
    if (last.empty()) return;
    if (!order.empty()) order += " > ";
    order += last;
    if (repeats > 1) order += Format(" x%d", repeats);
  };
  for (const std::uint64_t pipeline : recorded->second) {
    const auto label = state.pipeline_labels.find(pipeline);
    const std::string name = (pipeline >> 63) != 0
                                 ? Format("[R%d F%d]", static_cast<int>((pipeline >> 20) & 0xFFFFF),
                                          static_cast<int>(pipeline & 0xFFFFF))
                                 : label == state.pipeline_labels.end() ? std::string("?") : label->second;
    if (name == last) {
      ++repeats;
      continue;
    }
    flush();
    last = name;
    repeats = 1;
  }
  flush();
  state.bound.erase(recorded);
  if (order.empty() || state.bind_orders.size() >= 48 || !state.bind_orders.insert(order).second) return;
  for (std::size_t at = 0; at < order.size(); at += 900) {
    Log("trace: one command buffer binds%s %s", at == 0 ? ":" : " (on):", order.substr(at, 900).c_str());
  }
}

}

void ForgetSkyCommands(VkCommandBuffer commands) {
  if (g_trace.load(std::memory_order_relaxed)) TraceBindOrder(commands);
  if (g_join.load(std::memory_order_relaxed) || g_scene_watch.load(std::memory_order_relaxed)) {
    if (Recording* known = FindRecording(commands)) *known = Recording{commands, 0, VK_NULL_HANDLE};
    const std::uint64_t bit = BloomBit(Key(commands));
    if (((g_pending.load(std::memory_order_relaxed) | g_awaiting.load(std::memory_order_relaxed)) & bit) != 0) {
      Shaders& state = State();
      std::lock_guard<std::mutex> lock(state.mutex);
      if (state.pending.erase(Key(commands)) != 0) g_pending.store(BloomOfKeys(state.pending), std::memory_order_release);
      if (state.awaiting.erase(Key(commands)) != 0) {
        g_awaiting.store(BloomOfKeys(state.awaiting), std::memory_order_release);
      }
    }
  }
  if ((g_tenures.load(std::memory_order_relaxed) & BloomBit(Key(commands))) == 0) return;
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  if (state.tenures.erase(Key(commands)) != 0) RebuildTenuresLocked(state);
}

void RememberSkyBuffer(VkBuffer buffer, VkDeviceMemory memory, VkDeviceSize offset) {
  if (!g_values.load(std::memory_order_relaxed)) return;
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  state.buffer_places[Key(buffer)] = BufferPlace{memory, offset};
}

void ForgetSkyBuffer(VkBuffer buffer) {
  if (!g_values.load(std::memory_order_relaxed)) return;
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  state.buffer_places.erase(Key(buffer));
}

void RememberSkyMemory(VkDeviceMemory memory, VkDeviceSize offset, VkDeviceSize size, void* data) {
  if (!g_values.load(std::memory_order_relaxed)) return;
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  state.memory_maps[Key(memory)] = MemoryMap{static_cast<unsigned char*>(data), offset, size};
}

void ForgetSkyMemory(VkDeviceMemory memory) {
  if (!g_values.load(std::memory_order_relaxed)) return;
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  state.memory_maps.erase(Key(memory));
}

void RememberSkyTarget(VkImage image, const VkImageCreateInfo& info) {
  if (g_trace.load(std::memory_order_relaxed) && image != VK_NULL_HANDLE &&
      (info.usage & (VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT | VK_IMAGE_USAGE_DEPTH_STENCIL_ATTACHMENT_BIT)) != 0) {
    Shaders& state = State();
    std::lock_guard<std::mutex> lock(state.mutex);
    state.traced_images[Key(image)] = TracedImage{info.format, VkExtent2D{info.extent.width, info.extent.height},
                                                  static_cast<int>(info.samples), info.usage};
    const std::string shape = Format("format %d, %u x %u, %d samples, %u levels, %u layers, usage 0x%x, flags 0x%x",
                                     static_cast<int>(info.format), info.extent.width, info.extent.height,
                                     static_cast<int>(info.samples), info.mipLevels, info.arrayLayers,
                                     static_cast<unsigned>(info.usage), static_cast<unsigned>(info.flags));
    if (state.image_shapes.size() < 200 && state.image_shapes.insert(shape).second) {
      Log("trace: target image: %s", shape.c_str());
    }
  }
  if (g_weather.load(std::memory_order_relaxed) && image != VK_NULL_HANDLE &&
      (info.usage & VK_IMAGE_USAGE_DEPTH_STENCIL_ATTACHMENT_BIT) != 0 && info.imageType == VK_IMAGE_TYPE_2D &&
      info.arrayLayers == 1 && DepthFormat(info.format)) {
    DepthImage depth;
    depth.format = info.format;
    depth.extent = VkExtent2D{info.extent.width, info.extent.height};
    depth.samples = static_cast<int>(info.samples);
    depth.readable = (info.usage & VK_IMAGE_USAGE_SAMPLED_BIT) != 0 && info.mipLevels == 1;
    Shaders& state = State();
    std::lock_guard<std::mutex> lock(state.mutex);
    DropDepthLocked(state, Key(image));
    state.depth_images[Key(image)] = depth;
  }
  const VkImageUsageFlags drawn = VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT | VK_IMAGE_USAGE_DEPTH_STENCIL_ATTACHMENT_BIT;
  if (g_join.load(std::memory_order_relaxed) && image != VK_NULL_HANDLE && (info.usage & drawn) != 0) {
    Shaders& state = State();
    std::lock_guard<std::mutex> lock(state.mutex);
    state.own_images.insert(Key(image));
  }
  const VkImageUsageFlags wanted = VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT | VK_IMAGE_USAGE_SAMPLED_BIT;
  if (!g_join.load(std::memory_order_relaxed) || image == VK_NULL_HANDLE || (info.usage & wanted) != wanted) return;
  TargetImage target;
  target.format = info.format;
  target.extent = VkExtent2D{info.extent.width, info.extent.height};
  target.plain = info.imageType == VK_IMAGE_TYPE_2D && info.samples == VK_SAMPLE_COUNT_1_BIT;
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  state.target_images[Key(image)] = target;
}

void ForgetSkyTarget(VkImage image) {
  if (g_trace.load(std::memory_order_relaxed)) {
    Shaders& state = State();
    std::lock_guard<std::mutex> lock(state.mutex);
    state.traced_images.erase(Key(image));
  }
  if (g_weather.load(std::memory_order_relaxed)) {
    Shaders& state = State();
    std::lock_guard<std::mutex> lock(state.mutex);
    DropDepthLocked(state, Key(image));
  }
  if (!g_join.load(std::memory_order_relaxed)) return;
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  state.own_images.erase(Key(image));
  if (state.target_images.erase(Key(image)) == 0) return;
  std::vector<std::uint64_t> views;
  for (const auto& view : state.target_views) {
    if (view.second.image == Key(image)) views.push_back(view.first);
  }
  for (const std::uint64_t view : views) DropViewLocked(state, view);
}

void RememberSkyView(VkImageView view, const VkImageViewCreateInfo& info) {
  if (g_trace.load(std::memory_order_relaxed) && view != VK_NULL_HANDLE) {
    Shaders& state = State();
    std::lock_guard<std::mutex> lock(state.mutex);
    if (state.traced_images.count(Key(info.image)) != 0) {
      state.traced_views[Key(view)] = Key(info.image);
    } else {
      state.traced_views.erase(Key(view));
    }
  }
  if (g_weather.load(std::memory_order_relaxed) && view != VK_NULL_HANDLE) {
    Shaders& state = State();
    std::lock_guard<std::mutex> lock(state.mutex);
    if (state.depth_images.count(Key(info.image)) != 0 && info.viewType == VK_IMAGE_VIEW_TYPE_2D) {
      state.depth_views[Key(view)] = Key(info.image);
    } else {
      state.depth_views.erase(Key(view));
    }
  }
  if (!g_join.load(std::memory_order_relaxed) || view == VK_NULL_HANDLE) return;
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  if (state.own_images.count(Key(info.image)) != 0) {
    state.own_views.insert(Key(view));
  } else {
    state.own_views.erase(Key(view));
  }
  const auto image = state.target_images.find(Key(info.image));
  if (image == state.target_images.end()) return;
  const std::uint32_t level = std::min<std::uint32_t>(info.subresourceRange.baseMipLevel, 30);
  TargetView made;
  made.image = Key(info.image);
  made.format = info.format;
  made.extent = VkExtent2D{std::max<std::uint32_t>(1, image->second.extent.width >> level),
                           std::max<std::uint32_t>(1, image->second.extent.height >> level)};
  made.plain = image->second.plain && info.viewType == VK_IMAGE_VIEW_TYPE_2D &&
               (info.subresourceRange.aspectMask & VK_IMAGE_ASPECT_COLOR_BIT) != 0;
  DropPicturesLocked(state, Key(view));
  state.target_views[Key(view)] = made;
  const std::size_t slot = ViewSlot(Key(view));
  g_view_bits[slot >> 6].fetch_or(1ull << (slot & 63), std::memory_order_release);
}

void RememberSkyCommandLevel(VkCommandBufferLevel level, std::uint32_t count, const VkCommandBuffer* commands) {
  if (!g_join.load(std::memory_order_relaxed) || commands == nullptr) return;
  const bool secondary = level == VK_COMMAND_BUFFER_LEVEL_SECONDARY;
  if (!secondary && g_secondary.load(std::memory_order_relaxed) == 0) return;
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  for (std::uint32_t i = 0; i < count; ++i) {
    if (secondary) {
      state.secondary.insert(Key(commands[i]));
    } else {
      state.secondary.erase(Key(commands[i]));
    }
  }
  std::uint64_t bits = 0;
  for (const std::uint64_t key : state.secondary) bits |= BloomBit(key);
  g_secondary.store(bits, std::memory_order_release);
}

bool WidenSkyTarget(VkDevice device, const VkImageCreateInfo& info, VkImageCreateInfo* wider) {
  if (!g_weather.load(std::memory_order_relaxed) || wider == nullptr) return false;
  const VkImageUsageFlags refused = VK_IMAGE_USAGE_SAMPLED_BIT | VK_IMAGE_USAGE_TRANSIENT_ATTACHMENT_BIT;
  if ((info.usage & VK_IMAGE_USAGE_DEPTH_STENCIL_ATTACHMENT_BIT) == 0 || (info.usage & refused) != 0 ||
      info.imageType != VK_IMAGE_TYPE_2D || info.tiling != VK_IMAGE_TILING_OPTIMAL || info.arrayLayers != 1 ||
      info.mipLevels != 1 || !DepthFormat(info.format)) {
    return false;
  }
  VkPhysicalDevice card = VK_NULL_HANDLE;
  {
    Shaders& state = State();
    std::lock_guard<std::mutex> lock(state.mutex);
    if (!state.weather_depth) return false;
    const auto known = state.devices.find(Key(device));
    if (known == state.devices.end()) return false;
    card = known->second.physical;
  }
  const VkImageUsageFlags usage = info.usage | VK_IMAGE_USAGE_SAMPLED_BIT;
  VkImageFormatProperties limits{};
  if (RISHADE_VK_HOST(vkGetPhysicalDeviceImageFormatProperties)(card, info.format, info.imageType, info.tiling, usage,
                                                              info.flags, &limits) != VK_SUCCESS) {
    return false;
  }
  if ((limits.sampleCounts & static_cast<VkSampleCountFlags>(info.samples)) == 0 ||
      info.extent.width > limits.maxExtent.width || info.extent.height > limits.maxExtent.height) {
    return false;
  }
  *wider = info;
  wider->usage = usage;
  return true;
}

bool SkySubmitsWatched() {
  return g_awaiting.load(std::memory_order_relaxed) != 0 || g_trace.load(std::memory_order_relaxed);
}

void NoteSkySubmitted(VkCommandBuffer commands) {
  if (g_trace.load(std::memory_order_relaxed)) TraceValuesAgain(commands, "its submit", true);
  if ((g_awaiting.load(std::memory_order_relaxed) & BloomBit(Key(commands))) == 0) return;
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  const auto found = state.awaiting.find(Key(commands));
  if (found == state.awaiting.end()) return;
  for (const AwaitedPicture& awaited : found->second) {
    const auto joined = state.joined.find(awaited.view);
    if (joined == state.joined.end()) continue;
    if (awaited.history == 0 || awaited.history == 1) joined->second.filled[awaited.history] = true;
    if (awaited.bloom) joined->second.glowing = true;
  }
  state.awaiting.erase(found);
  g_awaiting.store(BloomOfKeys(state.awaiting), std::memory_order_release);
}

void SendSkyMaps(VkQueue queue) {
  if (!g_upload_pending.load(std::memory_order_acquire)) return;
  Shaders& state = State();
  std::lock_guard<std::mutex> lock(state.mutex);
  const auto known = state.queues.find(Key(queue));
  if (known == state.queues.end()) return;
  const VkDevice device = known->second.device;
  const std::uint32_t family = known->second.family;
  const auto found = state.devices.find(Key(device));
  if (found == state.devices.end() || !found->second.upload_pending) return;
  DeviceInfo& info = found->second;
  if (info.families.empty()) {
    std::uint32_t count = 0;
    RISHADE_VK_HOST(vkGetPhysicalDeviceQueueFamilyProperties)(info.physical, &count, nullptr);
    std::vector<VkQueueFamilyProperties> families(count);
    if (count != 0) RISHADE_VK_HOST(vkGetPhysicalDeviceQueueFamilyProperties)(info.physical, &count, families.data());
    for (std::uint32_t i = 0; i < count && i < families.size(); ++i) info.families.push_back(families[i].queueFlags);
  }
  if (family >= info.families.size() || (info.families[family] & VK_QUEUE_GRAPHICS_BIT) == 0) return;
  const auto started = std::chrono::steady_clock::now();
  const std::string failed = UploadMapsLocked(device, queue, family, &info);
  NoteUploadsLocked(state);
  if (failed.empty()) {
    Log("sky: its pictures are in the graphics card's memory (%.1f ms)",
        std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - started).count());
  } else {
    SayOnceLocked(state, "sky: its pictures could not be sent to the graphics card: " + failed);
  }
}

}

namespace vk = rishade::vulkan;

extern "C" {

RISHADE_SYSV VkResult rishade_vk_intercept_vkCreateShaderModule(VkDevice device,
                                                              const VkShaderModuleCreateInfo* pCreateInfo,
                                                              const VkAllocationCallbacks*,
                                                              VkShaderModule* pShaderModule) {
  const VkResult result = RISHADE_VK_HOST(vkCreateShaderModule)(device, pCreateInfo, nullptr, pShaderModule);
  if (result != VK_SUCCESS || !vk::g_active.load(std::memory_order_acquire) || pCreateInfo == nullptr ||
      pCreateInfo->pCode == nullptr || pShaderModule == nullptr) {
    return result;
  }
  const vk::CodeKey key{vk::HashShaderCode(pCreateInfo->pCode, pCreateInfo->codeSize),
                        static_cast<std::uint32_t>(pCreateInfo->codeSize)};
  const std::uint64_t meaning = vk::HashShaderMeaning(pCreateInfo->pCode, pCreateInfo->codeSize);
  vk::Shaders& state = vk::State();
  std::lock_guard<std::mutex> lock(state.mutex);
  const std::string* name = nullptr;
  if (const auto named = state.names.find(key); named != state.names.end()) {
    name = &named->second;
  } else if (const auto meant = state.meanings.find(meaning); meant != state.meanings.end()) {
    name = &meant->second;
  }
  if (name != nullptr) {
    state.modules[vk::Key(*pShaderModule)] = *name;
    if ((state.look.Any() || state.weather != vk::WeatherKind::kNone || state.live_controls) &&
        vk::IsLastPassShader(*name) && pCreateInfo->codeSize % 4 == 0) {
      state.last_pass_code[vk::Key(*pShaderModule)].assign(pCreateInfo->pCode,
                                                           pCreateInfo->pCode + pCreateInfo->codeSize / 4);
    }
  }
  return result;
}

RISHADE_SYSV void rishade_vk_intercept_vkDestroyShaderModule(VkDevice device, VkShaderModule shaderModule,
                                                           const VkAllocationCallbacks*) {
  if (vk::KeepForLater(&vk::Shaders::held_modules, vk::Key(shaderModule))) return;
  if (vk::g_active.load(std::memory_order_acquire)) {
    vk::Shaders& state = vk::State();
    std::lock_guard<std::mutex> lock(state.mutex);
    state.modules.erase(vk::Key(shaderModule));
    state.last_pass_code.erase(vk::Key(shaderModule));
  }
  RISHADE_VK_HOST(vkDestroyShaderModule)(device, shaderModule, nullptr);
}

RISHADE_SYSV VkResult rishade_vk_intercept_vkCreateDescriptorSetLayout(VkDevice device,
                                                                     const VkDescriptorSetLayoutCreateInfo* pCreateInfo,
                                                                     const VkAllocationCallbacks*,
                                                                     VkDescriptorSetLayout* pSetLayout) {
  const VkResult result = RISHADE_VK_HOST(vkCreateDescriptorSetLayout)(device, pCreateInfo, nullptr, pSetLayout);
  if (result != VK_SUCCESS || !vk::g_active.load(std::memory_order_acquire) || pCreateInfo == nullptr ||
      pSetLayout == nullptr) {
    return result;
  }
  vk::SetShape made;
  made.known = true;
  std::string shape;
  for (std::uint32_t i = 0; i < pCreateInfo->bindingCount; ++i) {
    const VkDescriptorSetLayoutBinding& binding = pCreateInfo->pBindings[i];
    made.bindings.push_back(vk::SkyBinding{binding.binding, binding.descriptorType, binding.stageFlags});
    shape += vk::Format("%sb%u type%d x%u %s", i == 0 ? "" : "; ", binding.binding,
                        static_cast<int>(binding.descriptorType), binding.descriptorCount,
                        vk::Stages(binding.stageFlags).c_str());
  }
  if (pCreateInfo->flags == 0 && pCreateInfo->pNext == nullptr && pCreateInfo->bindingCount == 1) {
    const VkDescriptorSetLayoutBinding& only = pCreateInfo->pBindings[0];
    made.one_picture = only.binding == 0 && only.descriptorType == VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER &&
                       only.descriptorCount == 1 && only.pImmutableSamplers == nullptr;
    if (made.one_picture) made.picture_stages = only.stageFlags;
  }
  vk::Shaders& state = vk::State();
  std::lock_guard<std::mutex> lock(state.mutex);
  state.set_layouts[vk::Key(*pSetLayout)] = std::move(made);
  if (state.trace) {
    const auto inserted = state.set_shapes.emplace(shape, static_cast<int>(state.set_shapes.size()) + 1);
    if (inserted.second) vk::Log("trace: set layout S%d: %s", inserted.first->second, shape.c_str());
    state.set_ids[vk::Key(*pSetLayout)] = inserted.first->second;
  }
  return result;
}

RISHADE_SYSV void rishade_vk_intercept_vkDestroyDescriptorSetLayout(VkDevice device,
                                                                  VkDescriptorSetLayout descriptorSetLayout,
                                                                  const VkAllocationCallbacks*) {
  if (vk::g_active.load(std::memory_order_acquire)) {
    vk::Shaders& state = vk::State();
    std::lock_guard<std::mutex> lock(state.mutex);
    state.set_layouts.erase(vk::Key(descriptorSetLayout));
    state.set_ids.erase(vk::Key(descriptorSetLayout));
  }
  RISHADE_VK_HOST(vkDestroyDescriptorSetLayout)(device, descriptorSetLayout, nullptr);
}

RISHADE_SYSV VkResult rishade_vk_intercept_vkCreatePipelineLayout(VkDevice device,
                                                                const VkPipelineLayoutCreateInfo* pCreateInfo,
                                                                const VkAllocationCallbacks*,
                                                                VkPipelineLayout* pPipelineLayout) {
  if (!vk::g_active.load(std::memory_order_acquire) || pCreateInfo == nullptr || pPipelineLayout == nullptr) {
    return RISHADE_VK_HOST(vkCreatePipelineLayout)(device, pCreateInfo, nullptr, pPipelineLayout);
  }
  VkPipelineLayoutCreateInfo info = *pCreateInfo;
  const VkPushConstantRange range{VK_SHADER_STAGE_FRAGMENT_BIT, 0, vk::kClockBytes};
  bool clock = false;
  if (vk::g_clock_wanted.load(std::memory_order_acquire) && pCreateInfo->pushConstantRangeCount == 0) {
    info.pushConstantRangeCount = 1;
    info.pPushConstantRanges = &range;
    clock = true;
  }
  VkResult result = RISHADE_VK_HOST(vkCreatePipelineLayout)(device, &info, nullptr, pPipelineLayout);
  if (result != VK_SUCCESS && clock) {
    clock = false;
    result = RISHADE_VK_HOST(vkCreatePipelineLayout)(device, pCreateInfo, nullptr, pPipelineLayout);
  }
  if (result != VK_SUCCESS) return result;
  vk::LayoutInfo layout;
  layout.clock = clock;
  for (std::uint32_t i = 0; i < pCreateInfo->setLayoutCount; ++i) {
    layout.sets.push_back(vk::Key(pCreateInfo->pSetLayouts[i]));
    layout.set_handles.push_back(pCreateInfo->pSetLayouts[i]);
  }
  if (clock) {
    layout.pushes.push_back(range);
  } else if (pCreateInfo->pPushConstantRanges != nullptr) {
    layout.pushes.assign(pCreateInfo->pPushConstantRanges,
                         pCreateInfo->pPushConstantRanges + pCreateInfo->pushConstantRangeCount);
  }
  vk::Shaders& state = vk::State();
  std::lock_guard<std::mutex> lock(state.mutex);
  for (const std::uint64_t set : layout.sets) {
    const auto known = state.set_layouts.find(set);
    layout.shapes.push_back(known == state.set_layouts.end() ? vk::SetShape{} : known->second);
  }
  if (state.trace) {
    std::string shape = "sets";
    for (const std::uint64_t set : layout.sets) {
      const auto known = state.set_ids.find(set);
      shape += known == state.set_ids.end() ? std::string(" S?") : vk::Format(" S%d", known->second);
    }
    for (std::uint32_t i = 0; i < pCreateInfo->pushConstantRangeCount; ++i) {
      const VkPushConstantRange& pushed = pCreateInfo->pPushConstantRanges[i];
      shape += vk::Format("; push %s %u+%u", vk::Stages(pushed.stageFlags).c_str(), pushed.offset, pushed.size);
    }
    const auto inserted = state.layout_shapes.emplace(shape, static_cast<int>(state.layout_shapes.size()) + 1);
    if (inserted.second) vk::Log("trace: pipeline layout L%d: %s", inserted.first->second, shape.c_str());
    layout.trace_id = inserted.first->second;
  }
  if (!layout.shapes.empty()) {
    for (const vk::SkyBinding& binding : layout.shapes[0].bindings) {
      if (binding.binding == 0 && binding.type == VK_DESCRIPTOR_TYPE_UNIFORM_BUFFER_DYNAMIC) {
        vk::NameSceneLayout(vk::Key(*pPipelineLayout));
      }
    }
  }
  state.layouts[vk::Key(*pPipelineLayout)] = std::move(layout);
  return result;
}

RISHADE_SYSV void rishade_vk_intercept_vkDestroyPipelineLayout(VkDevice device, VkPipelineLayout pipelineLayout,
                                                             const VkAllocationCallbacks*) {
  if (vk::KeepForLater(&vk::Shaders::held_layouts, vk::Key(pipelineLayout))) return;
  if (vk::g_active.load(std::memory_order_acquire)) {
    vk::Shaders& state = vk::State();
    std::lock_guard<std::mutex> lock(state.mutex);
    state.layouts.erase(vk::Key(pipelineLayout));
    state.join_layouts.erase(vk::Key(pipelineLayout));
    vk::ForgetSceneLayout(vk::Key(pipelineLayout));
    bool forgotten = false;
    for (auto it = state.sky_pipelines.begin(); it != state.sky_pipelines.end();) {
      if (it->second.layout == pipelineLayout) {
        it = state.sky_pipelines.erase(it);
        forgotten = true;
      } else {
        ++it;
      }
    }
    if (forgotten) vk::RebuildBloomLocked(state);
    bool left = false;
    for (auto it = state.tenures.begin(); it != state.tenures.end();) {
      if (it->second.layout == pipelineLayout) {
        it = state.tenures.erase(it);
        left = true;
      } else {
        ++it;
      }
    }
    if (left) vk::RebuildTenuresLocked(state);
  }
  RISHADE_VK_HOST(vkDestroyPipelineLayout)(device, pipelineLayout, nullptr);
}

static VkResult MakeGraphicsPipelines(VkDevice device, VkPipelineCache pipelineCache, uint32_t createInfoCount,
                                      const VkGraphicsPipelineCreateInfo* pCreateInfos, VkPipeline* pPipelines) {
  if (!vk::g_active.load(std::memory_order_acquire) || pCreateInfos == nullptr || pPipelines == nullptr ||
      createInfoCount == 0) {
    return RISHADE_VK_HOST(vkCreateGraphicsPipelines)(device, pipelineCache, createInfoCount, pCreateInfos, nullptr,
                                                     pPipelines);
  }
  std::vector<std::unique_ptr<vk::Replacement>> replacements(createInfoCount);
  std::vector<VkGraphicsPipelineCreateInfo> infos;
  vk::Shaders& state = vk::State();
  {
    std::lock_guard<std::mutex> lock(state.mutex);
    for (std::uint32_t i = 0; i < createInfoCount; ++i) {
      if (state.trace) {
        const std::string shape = vk::PipelineShape(state, pCreateInfos[i]);
        if (state.pipeline_shapes.size() < 4096 && state.pipeline_shapes.insert(shape).second) {
          vk::Log("trace: pipeline %s", shape.c_str());
        }
      }
      if (vk::ChangesLiveLocked(state, pCreateInfos[i])) continue;
      replacements[i] = vk::PlanReplacementLocked(state, device, pCreateInfos[i]);
      if (replacements[i] == nullptr) continue;
      if (infos.empty()) infos.assign(pCreateInfos, pCreateInfos + createInfoCount);
      infos[i].pStages = replacements[i]->stages.data();
    }
  }
  if (infos.empty()) {
    const VkResult plain = RISHADE_VK_HOST(vkCreateGraphicsPipelines)(device, pipelineCache, createInfoCount,
                                                                    pCreateInfos, nullptr, pPipelines);
    if (plain == VK_SUCCESS && vk::g_trace.load(std::memory_order_relaxed)) {
      std::lock_guard<std::mutex> lock(state.mutex);
      for (std::uint32_t i = 0; i < createInfoCount; ++i) {
        state.pipeline_labels[vk::Key(pPipelines[i])] = vk::PipelineNames(state, pCreateInfos[i]);
      }
    }
    if (plain == VK_SUCCESS) {
      vk::MakeTwins(device, pipelineCache, createInfoCount, pCreateInfos, pCreateInfos, pPipelines, false);
    }
    return plain;
  }
  const VkResult result =
      RISHADE_VK_HOST(vkCreateGraphicsPipelines)(device, pipelineCache, createInfoCount, infos.data(), nullptr, pPipelines);
  if (result != VK_SUCCESS) {
    for (std::uint32_t i = 0; i < createInfoCount; ++i) {
      if (pPipelines[i] != VK_NULL_HANDLE) RISHADE_VK_HOST(vkDestroyPipeline)(device, pPipelines[i], nullptr);
      pPipelines[i] = VK_NULL_HANDLE;
    }
    {
      std::lock_guard<std::mutex> lock(state.mutex);
      vk::SayOnceLocked(state, vk::Format("sky: the graphics driver refused a changed pipeline (result %d); "
                                          "Roblox's own shaders are used for it",
                                          static_cast<int>(result)));
    }
    return RISHADE_VK_HOST(vkCreateGraphicsPipelines)(device, pipelineCache, createInfoCount, pCreateInfos, nullptr,
                                                     pPipelines);
  }
  std::unique_lock<std::mutex> lock(state.mutex);
  for (std::uint32_t i = 0; i < createInfoCount; ++i) {
    if (pPipelines[i] == VK_NULL_HANDLE) continue;
    if (state.trace) state.pipeline_labels[vk::Key(pPipelines[i])] = vk::PipelineNames(state, pCreateInfos[i]);
    if (replacements[i] != nullptr) {
      vk::NoteReplacedLocked(state, *replacements[i], pCreateInfos[i].layout, pPipelines[i]);
    }
  }
  vk::RebuildBloomLocked(state);
  lock.unlock();
  vk::MakeTwins(device, pipelineCache, createInfoCount, pCreateInfos, infos.data(), pPipelines, false);
  return result;
}

RISHADE_SYSV VkResult rishade_vk_intercept_vkCreateGraphicsPipelines(VkDevice device, VkPipelineCache pipelineCache,
                                                                   uint32_t createInfoCount,
                                                                   const VkGraphicsPipelineCreateInfo* pCreateInfos,
                                                                   const VkAllocationCallbacks*,
                                                                   VkPipeline* pPipelines) {
  const VkResult result = MakeGraphicsPipelines(device, pipelineCache, createInfoCount, pCreateInfos, pPipelines);
  if (result == VK_SUCCESS && vk::g_live.load(std::memory_order_acquire) && pCreateInfos != nullptr) {
    vk::KeepPipelines(device, createInfoCount, pCreateInfos, pPipelines);
  }
  if (result == VK_SUCCESS && vk::PresentStretchWanted()) {
    vk::NoteWindowSizePipelines(createInfoCount, pCreateInfos, pPipelines);
  }
  return result;
}

RISHADE_SYSV void rishade_vk_intercept_vkDestroyRenderPass(VkDevice device, VkRenderPass renderPass,
                                                         const VkAllocationCallbacks*);

RISHADE_SYSV void rishade_vk_intercept_vkDestroyPipeline(VkDevice device, VkPipeline pipeline,
                                                       const VkAllocationCallbacks*) {
  vk::ForgetWindowSizePipeline(pipeline);
  if (vk::MayBeKept(pipeline)) {
    const vk::LetGo gone = vk::ForgetKeptPipeline(pipeline);
    for (const VkShaderModule module : gone.modules) rishade_vk_intercept_vkDestroyShaderModule(device, module, nullptr);
    if (gone.layout != VK_NULL_HANDLE) rishade_vk_intercept_vkDestroyPipelineLayout(device, gone.layout, nullptr);
    if (gone.pass != VK_NULL_HANDLE) rishade_vk_intercept_vkDestroyRenderPass(device, gone.pass, nullptr);
  }
  if ((vk::g_bloom.load(std::memory_order_acquire) & vk::BloomBit(vk::Key(pipeline))) != 0) {
    vk::Shaders& state = vk::State();
    std::lock_guard<std::mutex> lock(state.mutex);
    if (state.sky_pipelines.erase(vk::Key(pipeline)) != 0) vk::RebuildBloomLocked(state);
  }
  if ((vk::g_twins.load(std::memory_order_acquire) & vk::BloomBit(vk::Key(pipeline))) != 0) {
    vk::Shaders& state = vk::State();
    std::lock_guard<std::mutex> lock(state.mutex);
    const auto twin = state.twins.find(vk::Key(pipeline));
    if (twin != state.twins.end()) {
      if (twin->second.pipeline != VK_NULL_HANDLE) {
        RISHADE_VK_HOST(vkDestroyPipeline)(twin->second.device, twin->second.pipeline, nullptr);
      }
      for (const VkPipeline extra : twin->second.weather) {
        if (extra != VK_NULL_HANDLE) RISHADE_VK_HOST(vkDestroyPipeline)(twin->second.device, extra, nullptr);
      }
      state.twins.erase(twin);
      vk::g_twins.store(vk::BloomOfKeys(state.twins), std::memory_order_release);
    }
  }
  RISHADE_VK_HOST(vkDestroyPipeline)(device, pipeline, nullptr);
}

RISHADE_SYSV void rishade_vk_intercept_vkCmdBindPipeline(VkCommandBuffer commandBuffer,
                                                       VkPipelineBindPoint pipelineBindPoint, VkPipeline pipeline) {
  const bool live = pipelineBindPoint == VK_PIPELINE_BIND_POINT_GRAPHICS && vk::MayBeKept(pipeline);
  RISHADE_VK_HOST(vkCmdBindPipeline)(commandBuffer, pipelineBindPoint, live ? vk::LivePipeline(pipeline) : pipeline);
  if (pipelineBindPoint != VK_PIPELINE_BIND_POINT_GRAPHICS) return;
  vk::NoteWindowSizeBind(commandBuffer, pipeline);
  if (vk::g_join.load(std::memory_order_relaxed)) vk::NoteBoundPipeline(commandBuffer, pipeline);
  if (vk::g_trace.load(std::memory_order_relaxed)) vk::TraceBoundPipeline(commandBuffer, pipeline);
  const std::uint64_t bloom = vk::g_bloom.load(std::memory_order_relaxed);
  const bool sky = (bloom & vk::BloomBit(vk::Key(pipeline))) != 0;
  const bool held = (vk::g_tenures.load(std::memory_order_relaxed) & vk::BloomBit(vk::Key(commandBuffer))) != 0;
  if (!sky && !held) return;
  VkPipelineLayout layout = VK_NULL_HANDLE;
  VkDescriptorSet pictures = VK_NULL_HANDLE;
  double seconds = 0.0;
  float over_all = 0.0f;
  {
    vk::Shaders& state = vk::State();
    std::lock_guard<std::mutex> lock(state.mutex);
    const auto found = state.sky_pipelines.find(vk::Key(pipeline));
    const bool with_pictures = found != state.sky_pipelines.end() && found->second.pictures != VK_NULL_HANDLE;
    if (with_pictures) {
      state.tenures[vk::Key(commandBuffer)] =
          vk::Tenure{found->second.layout, found->second.pictures, found->second.picture_stages,
                     found->second.scene_values, found->second.main_view};
      vk::RebuildTenuresLocked(state);
    } else if (held && state.tenures.erase(vk::Key(commandBuffer)) != 0) {
      vk::RebuildTenuresLocked(state);
    }
    if (found == state.sky_pipelines.end()) return;
    if (found->second.main_view) vk::NoteSkyInPassLocked(state, commandBuffer);
    if (found->second.watched) return;
    layout = found->second.layout;
    pictures = found->second.pictures;
    const auto now = std::chrono::steady_clock::now();
    seconds = std::chrono::duration<double>(now - state.start).count() * state.clock_rate;
    if (found->second.main_view) {
      if (state.binds_since_weather < vk::kWeatherSkyBinds) {
        over_all = 1.0f;
        ++state.binds_since_weather;
      }
    }
    if (state.trace && found->second.main_view && ++state.sky_binds % 240 == 1) {
      vk::Log("trace: sky bind %d at %.2f s: its own rain or snow is %s", state.sky_binds, seconds,
              over_all > 0.5f ? "left out" : "drawn");
    }
    if (!found->second.drawn) {
      found->second.drawn = true;
      vk::SayOnceLocked(state, "sky: first draw through " + found->second.label);
    }
  }
  const vk::SkyClock clock = vk::SkyClockAt(seconds);
  const float values[4] = {clock.turn, clock.pace, clock.seconds, over_all};
  RISHADE_VK_HOST(vkCmdPushConstants)(commandBuffer, layout, VK_SHADER_STAGE_FRAGMENT_BIT, 0, vk::kClockBytes, values);
  if (pictures != VK_NULL_HANDLE) {
    RISHADE_VK_HOST(vkCmdBindDescriptorSets)(commandBuffer, VK_PIPELINE_BIND_POINT_GRAPHICS, layout, 1, 1, &pictures, 0,
                                            nullptr);
  }
}

RISHADE_SYSV void rishade_vk_intercept_vkCmdBindDescriptorSets(VkCommandBuffer commandBuffer,
                                                             VkPipelineBindPoint pipelineBindPoint,
                                                             VkPipelineLayout layout, uint32_t firstSet,
                                                             uint32_t descriptorSetCount,
                                                             const VkDescriptorSet* pDescriptorSets,
                                                             uint32_t dynamicOffsetCount,
                                                             const uint32_t* pDynamicOffsets) {
  const auto host = RISHADE_VK_HOST(vkCmdBindDescriptorSets);
  if (vk::g_join.load(std::memory_order_relaxed) && pipelineBindPoint == VK_PIPELINE_BIND_POINT_GRAPHICS &&
      pDescriptorSets != nullptr && firstSet <= 1 && descriptorSetCount > 1 - firstSet) {
    vk::RecordingFor(commandBuffer).textures = vk::Key(pDescriptorSets[1 - firstSet]);
  }
  const bool held = (vk::g_tenures.load(std::memory_order_relaxed) & vk::BloomBit(vk::Key(commandBuffer))) != 0 &&
                    pipelineBindPoint == VK_PIPELINE_BIND_POINT_GRAPHICS && pDescriptorSets != nullptr &&
                    descriptorSetCount != 0;
  if (vk::g_scene_watch.load(std::memory_order_relaxed) && pipelineBindPoint == VK_PIPELINE_BIND_POINT_GRAPHICS &&
      pDescriptorSets != nullptr && descriptorSetCount != 0 && firstSet == 0 && dynamicOffsetCount != 0 &&
      pDynamicOffsets != nullptr && vk::IsSceneLayout(vk::Key(layout))) {
    vk::Recording& recording = vk::RecordingFor(commandBuffer);
    recording.globals_set = pDescriptorSets[0];
    recording.globals_layout = layout;
    recording.globals_offset = pDynamicOffsets[0];
  }
  if (held && firstSet <= 1 && descriptorSetCount > 1 - firstSet) {
    const VkDescriptorSet pictures = vk::PicturesFor(commandBuffer, layout);
    if (pictures != VK_NULL_HANDLE) {
      VkDescriptorSet few[8];
      std::vector<VkDescriptorSet> many;
      VkDescriptorSet* sets = few;
      if (descriptorSetCount > std::size(few)) {
        many.assign(pDescriptorSets, pDescriptorSets + descriptorSetCount);
        sets = many.data();
      } else {
        std::copy(pDescriptorSets, pDescriptorSets + descriptorSetCount, few);
      }
      sets[1 - firstSet] = pictures;
      host(commandBuffer, pipelineBindPoint, layout, firstSet, descriptorSetCount, sets, dynamicOffsetCount,
           pDynamicOffsets);
      return;
    }
  }
  host(commandBuffer, pipelineBindPoint, layout, firstSet, descriptorSetCount, pDescriptorSets, dynamicOffsetCount,
       pDynamicOffsets);
}

RISHADE_SYSV void rishade_vk_intercept_vkUpdateDescriptorSets(VkDevice device, uint32_t descriptorWriteCount,
                                                            const VkWriteDescriptorSet* pDescriptorWrites,
                                                            uint32_t descriptorCopyCount,
                                                            const VkCopyDescriptorSet* pDescriptorCopies) {
  RISHADE_VK_HOST(vkUpdateDescriptorSets)(device, descriptorWriteCount, pDescriptorWrites, descriptorCopyCount,
                                         pDescriptorCopies);
  if (vk::g_active.load(std::memory_order_relaxed)) {
    vk::Shaders& traced = vk::State();
    std::lock_guard<std::mutex> lock(traced.mutex);
    for (uint32_t i = 0; traced.trace && pDescriptorWrites != nullptr && i < descriptorWriteCount; ++i) {
      if (traced.traced_updates >= 60) break;
      ++traced.traced_updates;
      vk::Log("trace: set written: binding %u, type %d, %u descriptors, element %u", pDescriptorWrites[i].dstBinding,
              static_cast<int>(pDescriptorWrites[i].descriptorType), pDescriptorWrites[i].descriptorCount,
              pDescriptorWrites[i].dstArrayElement);
    }
  }
  if (vk::g_join.load(std::memory_order_relaxed)) {
    for (uint32_t i = 0; pDescriptorWrites != nullptr && i < descriptorWriteCount; ++i) {
      const VkWriteDescriptorSet& write = pDescriptorWrites[i];
      if (write.dstBinding != 0 || write.dstArrayElement != 0 || write.descriptorCount == 0 ||
          write.descriptorType != VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER || write.pImageInfo == nullptr ||
          !vk::ViewMayBeTarget(vk::Key(write.pImageInfo[0].imageView))) {
        continue;
      }
      vk::Shaders& state = vk::State();
      std::lock_guard<std::mutex> lock(state.mutex);
      vk::NameSetPictureLocked(state, write.dstSet, write.pImageInfo[0]);
    }
  }
  if (!vk::g_values.load(std::memory_order_relaxed)) return;
  bool first = false;
  for (uint32_t i = 0; pDescriptorWrites != nullptr && i < descriptorWriteCount; ++i) {
    first = first || (pDescriptorWrites[i].dstBinding == 0 && pDescriptorWrites[i].dstArrayElement == 0 &&
                      pDescriptorWrites[i].descriptorCount != 0);
  }
  for (uint32_t i = 0; pDescriptorCopies != nullptr && i < descriptorCopyCount; ++i) {
    first = first || pDescriptorCopies[i].dstBinding == 0;
  }
  if (!first) return;
  vk::Shaders& state = vk::State();
  std::lock_guard<std::mutex> lock(state.mutex);
  for (uint32_t i = 0; pDescriptorWrites != nullptr && i < descriptorWriteCount; ++i) {
    const VkWriteDescriptorSet& write = pDescriptorWrites[i];
    if (write.dstBinding != 0 || write.dstArrayElement != 0 || write.descriptorCount == 0) continue;
    const std::uint64_t set = vk::Key(write.dstSet);
    if (vk::IsUniformBuffer(write.descriptorType) && write.pBufferInfo != nullptr) {
      vk::NameSetBufferLocked(state, write.dstSet, write.pBufferInfo[0]);
    } else {
      state.set_buffers.erase(set);
    }
  }
  for (uint32_t i = 0; pDescriptorCopies != nullptr && i < descriptorCopyCount; ++i) {
    if (pDescriptorCopies[i].dstBinding == 0) state.set_buffers.erase(vk::Key(pDescriptorCopies[i].dstSet));
  }
}

RISHADE_SYSV VkResult rishade_vk_intercept_vkCreateDescriptorUpdateTemplate(
    VkDevice device, const VkDescriptorUpdateTemplateCreateInfo* pCreateInfo, const VkAllocationCallbacks*,
    VkDescriptorUpdateTemplate* pDescriptorUpdateTemplate) {
  const VkResult result =
      RISHADE_VK_HOST(vkCreateDescriptorUpdateTemplate)(device, pCreateInfo, nullptr, pDescriptorUpdateTemplate);
  if (result == VK_SUCCESS && pDescriptorUpdateTemplate != nullptr) {
    vk::RememberTemplate(*pDescriptorUpdateTemplate, pCreateInfo);
  }
  return result;
}

RISHADE_SYSV VkResult rishade_vk_intercept_vkCreateDescriptorUpdateTemplateKHR(
    VkDevice device, const VkDescriptorUpdateTemplateCreateInfo* pCreateInfo, const VkAllocationCallbacks*,
    VkDescriptorUpdateTemplate* pDescriptorUpdateTemplate) {
  const VkResult result =
      RISHADE_VK_HOST(vkCreateDescriptorUpdateTemplateKHR)(device, pCreateInfo, nullptr, pDescriptorUpdateTemplate);
  if (result == VK_SUCCESS && pDescriptorUpdateTemplate != nullptr) {
    vk::RememberTemplate(*pDescriptorUpdateTemplate, pCreateInfo);
  }
  return result;
}

RISHADE_SYSV void rishade_vk_intercept_vkDestroyDescriptorUpdateTemplate(
    VkDevice device, VkDescriptorUpdateTemplate descriptorUpdateTemplate, const VkAllocationCallbacks*) {
  vk::ForgetTemplate(descriptorUpdateTemplate);
  RISHADE_VK_HOST(vkDestroyDescriptorUpdateTemplate)(device, descriptorUpdateTemplate, nullptr);
}

RISHADE_SYSV void rishade_vk_intercept_vkDestroyDescriptorUpdateTemplateKHR(
    VkDevice device, VkDescriptorUpdateTemplate descriptorUpdateTemplate, const VkAllocationCallbacks*) {
  vk::ForgetTemplate(descriptorUpdateTemplate);
  RISHADE_VK_HOST(vkDestroyDescriptorUpdateTemplateKHR)(device, descriptorUpdateTemplate, nullptr);
}

RISHADE_SYSV void rishade_vk_intercept_vkUpdateDescriptorSetWithTemplate(VkDevice device, VkDescriptorSet descriptorSet,
                                                                       VkDescriptorUpdateTemplate descriptorUpdateTemplate,
                                                                       const void* pData) {
  RISHADE_VK_HOST(vkUpdateDescriptorSetWithTemplate)(device, descriptorSet, descriptorUpdateTemplate, pData);
  vk::RememberTemplateUpdate(descriptorSet, descriptorUpdateTemplate, pData);
}

RISHADE_SYSV void rishade_vk_intercept_vkUpdateDescriptorSetWithTemplateKHR(
    VkDevice device, VkDescriptorSet descriptorSet, VkDescriptorUpdateTemplate descriptorUpdateTemplate,
    const void* pData) {
  RISHADE_VK_HOST(vkUpdateDescriptorSetWithTemplateKHR)(device, descriptorSet, descriptorUpdateTemplate, pData);
  vk::RememberTemplateUpdate(descriptorSet, descriptorUpdateTemplate, pData);
}

RISHADE_SYSV void rishade_vk_intercept_vkGetDeviceQueue(VkDevice device, uint32_t queueFamilyIndex, uint32_t queueIndex,
                                                      VkQueue* pQueue) {
  RISHADE_VK_HOST(vkGetDeviceQueue)(device, queueFamilyIndex, queueIndex, pQueue);
  if (pQueue == nullptr || *pQueue == VK_NULL_HANDLE || !vk::g_active.load(std::memory_order_acquire)) return;
  vk::Shaders& state = vk::State();
  std::lock_guard<std::mutex> lock(state.mutex);
  state.queues[vk::Key(*pQueue)] = vk::QueueInfo{device, queueFamilyIndex};
}

RISHADE_SYSV void rishade_vk_intercept_vkGetDeviceQueue2(VkDevice device, const VkDeviceQueueInfo2* pQueueInfo,
                                                       VkQueue* pQueue) {
  RISHADE_VK_HOST(vkGetDeviceQueue2)(device, pQueueInfo, pQueue);
  if (pQueueInfo == nullptr || pQueue == nullptr || *pQueue == VK_NULL_HANDLE ||
      !vk::g_active.load(std::memory_order_acquire)) {
    return;
  }
  vk::Shaders& state = vk::State();
  std::lock_guard<std::mutex> lock(state.mutex);
  state.queues[vk::Key(*pQueue)] = vk::QueueInfo{device, pQueueInfo->queueFamilyIndex};
}

RISHADE_SYSV void rishade_vk_intercept_vkDestroyImageView(VkDevice device, VkImageView imageView,
                                                        const VkAllocationCallbacks*) {
  vk::ForgetWindowSizeView(imageView);
  if (vk::g_join.load(std::memory_order_relaxed)) {
    vk::Shaders& state = vk::State();
    std::lock_guard<std::mutex> lock(state.mutex);
    state.own_views.erase(vk::Key(imageView));
    if (vk::ViewMayBeTarget(vk::Key(imageView))) vk::DropViewLocked(state, vk::Key(imageView));
    for (auto it = state.joined.begin(); it != state.joined.end();) {
      if (it->second.device == device && it->second.pictures.scene_view == imageView) {
        if (RISHADE_VK_HOST(vkDeviceWaitIdle)) RISHADE_VK_HOST(vkDeviceWaitIdle)(device);
        vk::FreePostPictures(vk::HostPost(), device, &it->second.pictures);
        it = state.joined.erase(it);
      } else {
        ++it;
      }
    }
  }
  if (vk::g_weather.load(std::memory_order_relaxed)) {
    vk::Shaders& state = vk::State();
    std::lock_guard<std::mutex> lock(state.mutex);
    state.depth_views.erase(vk::Key(imageView));
  }
  RISHADE_VK_HOST(vkDestroyImageView)(device, imageView, nullptr);
}

RISHADE_SYSV VkResult rishade_vk_intercept_vkCreateFramebuffer(VkDevice device, const VkFramebufferCreateInfo* pCreateInfo,
                                                             const VkAllocationCallbacks*,
                                                             VkFramebuffer* pFramebuffer) {
  VkResult result = VK_SUCCESS;
  if (pCreateInfo == nullptr || !vk::CreateWindowSizeFrame(device, *pCreateInfo, pFramebuffer, &result)) {
    result = RISHADE_VK_HOST(vkCreateFramebuffer)(device, pCreateInfo, nullptr, pFramebuffer);
  }
  if (result == VK_SUCCESS && vk::g_trace.load(std::memory_order_relaxed) && pCreateInfo != nullptr &&
      pFramebuffer != nullptr && (pCreateInfo->flags & VK_FRAMEBUFFER_CREATE_IMAGELESS_BIT) == 0) {
    vk::TraceFrame(*pFramebuffer, *pCreateInfo);
  }
  if (result == VK_SUCCESS && vk::g_weather.load(std::memory_order_relaxed) && pCreateInfo != nullptr &&
      pFramebuffer != nullptr) {
    vk::RememberWeatherFrame(*pFramebuffer, *pCreateInfo);
  }
  if (result != VK_SUCCESS || !vk::g_join.load(std::memory_order_relaxed) || pCreateInfo == nullptr ||
      pFramebuffer == nullptr || pCreateInfo->pAttachments == nullptr ||
      (pCreateInfo->flags & VK_FRAMEBUFFER_CREATE_IMAGELESS_BIT) != 0) {
    return result;
  }
  std::vector<std::uint64_t> views;
  for (uint32_t i = 0; i < pCreateInfo->attachmentCount; ++i) {
    if (vk::ViewMayBeTarget(vk::Key(pCreateInfo->pAttachments[i]))) views.push_back(vk::Key(pCreateInfo->pAttachments[i]));
  }
  vk::Shaders& state = vk::State();
  std::lock_guard<std::mutex> lock(state.mutex);
  bool shown = false;
  for (uint32_t i = 0; i < pCreateInfo->attachmentCount; ++i) {
    shown = shown || state.own_views.count(vk::Key(pCreateInfo->pAttachments[i])) == 0;
  }
  if (shown) {
    state.shown_frames.insert(vk::Key(*pFramebuffer));
  } else {
    state.shown_frames.erase(vk::Key(*pFramebuffer));
  }
  state.frame_extents[vk::Key(*pFramebuffer)] = VkExtent2D{pCreateInfo->width, pCreateInfo->height};
  if (views.empty()) {
    state.frames.erase(vk::Key(*pFramebuffer));
  } else {
    state.frames[vk::Key(*pFramebuffer)] = std::move(views);
  }
  return result;
}

RISHADE_SYSV void rishade_vk_intercept_vkDestroyFramebuffer(VkDevice device, VkFramebuffer framebuffer,
                                                          const VkAllocationCallbacks*) {
  vk::ForgetWindowSizeFrame(framebuffer);
  if (vk::g_join.load(std::memory_order_relaxed)) {
    vk::Shaders& state = vk::State();
    std::lock_guard<std::mutex> lock(state.mutex);
    state.frames.erase(vk::Key(framebuffer));
    state.frame_depths.erase(vk::Key(framebuffer));
    state.shown_frames.erase(vk::Key(framebuffer));
    state.frame_extents.erase(vk::Key(framebuffer));
  }
  RISHADE_VK_HOST(vkDestroyFramebuffer)(device, framebuffer, nullptr);
}

RISHADE_SYSV void rishade_vk_intercept_vkCmdBeginRenderPass(VkCommandBuffer commandBuffer,
                                                          const VkRenderPassBeginInfo* pRenderPassBegin,
                                                          VkSubpassContents contents) {
  if (vk::g_pending.load(std::memory_order_relaxed) != 0) vk::NotePassBegun(commandBuffer, pRenderPassBegin);
  if (vk::g_trace.load(std::memory_order_relaxed) && pRenderPassBegin != nullptr) {
    vk::TraceBegunPass(commandBuffer, pRenderPassBegin->renderPass, pRenderPassBegin->framebuffer);
  }
  if (vk::g_join.load(std::memory_order_relaxed) || vk::g_scene_watch.load(std::memory_order_relaxed)) {
    vk::NoteWeatherPass(commandBuffer, pRenderPassBegin);
  }
  VkRenderPassBeginInfo larger;
  if (pRenderPassBegin != nullptr && vk::BeginWindowSizePass(commandBuffer, *pRenderPassBegin, &larger)) {
    RISHADE_VK_HOST(vkCmdBeginRenderPass)(commandBuffer, &larger, contents);
    vk::WindowSizePassBegun(commandBuffer);
    return;
  }
  RISHADE_VK_HOST(vkCmdBeginRenderPass)(commandBuffer, pRenderPassBegin, contents);
}

RISHADE_SYSV void rishade_vk_intercept_vkCmdBeginRenderPass2(VkCommandBuffer commandBuffer,
                                                           const VkRenderPassBeginInfo* pRenderPassBegin,
                                                           const VkSubpassBeginInfo* pSubpassBeginInfo) {
  if (vk::g_pending.load(std::memory_order_relaxed) != 0) vk::NotePassBegun(commandBuffer, pRenderPassBegin);
  if (vk::g_trace.load(std::memory_order_relaxed) && pRenderPassBegin != nullptr) {
    vk::TraceBegunPass(commandBuffer, pRenderPassBegin->renderPass, pRenderPassBegin->framebuffer);
  }
  if (vk::g_join.load(std::memory_order_relaxed) || vk::g_scene_watch.load(std::memory_order_relaxed)) {
    vk::NoteWeatherPass(commandBuffer, pRenderPassBegin);
  }
  VkRenderPassBeginInfo larger;
  if (pRenderPassBegin != nullptr && vk::BeginWindowSizePass(commandBuffer, *pRenderPassBegin, &larger)) {
    RISHADE_VK_HOST(vkCmdBeginRenderPass2)(commandBuffer, &larger, pSubpassBeginInfo);
    vk::WindowSizePassBegun(commandBuffer);
    return;
  }
  RISHADE_VK_HOST(vkCmdBeginRenderPass2)(commandBuffer, pRenderPassBegin, pSubpassBeginInfo);
}

RISHADE_SYSV void rishade_vk_intercept_vkCmdBeginRenderPass2KHR(VkCommandBuffer commandBuffer,
                                                              const VkRenderPassBeginInfo* pRenderPassBegin,
                                                              const VkSubpassBeginInfo* pSubpassBeginInfo) {
  if (vk::g_pending.load(std::memory_order_relaxed) != 0) vk::NotePassBegun(commandBuffer, pRenderPassBegin);
  if (vk::g_trace.load(std::memory_order_relaxed) && pRenderPassBegin != nullptr) {
    vk::TraceBegunPass(commandBuffer, pRenderPassBegin->renderPass, pRenderPassBegin->framebuffer);
  }
  if (vk::g_join.load(std::memory_order_relaxed) || vk::g_scene_watch.load(std::memory_order_relaxed)) {
    vk::NoteWeatherPass(commandBuffer, pRenderPassBegin);
  }
  VkRenderPassBeginInfo larger;
  if (pRenderPassBegin != nullptr && vk::BeginWindowSizePass(commandBuffer, *pRenderPassBegin, &larger)) {
    RISHADE_VK_HOST(vkCmdBeginRenderPass2KHR)(commandBuffer, &larger, pSubpassBeginInfo);
    vk::WindowSizePassBegun(commandBuffer);
    return;
  }
  RISHADE_VK_HOST(vkCmdBeginRenderPass2KHR)(commandBuffer, pRenderPassBegin, pSubpassBeginInfo);
}

RISHADE_SYSV void rishade_vk_intercept_vkCmdBeginRendering(VkCommandBuffer commandBuffer,
                                                         const VkRenderingInfo* pRenderingInfo) {
  if (vk::g_pending.load(std::memory_order_relaxed) != 0) vk::NoteRenderingBegun(commandBuffer, pRenderingInfo);
  if (vk::g_join.load(std::memory_order_relaxed) || vk::g_scene_watch.load(std::memory_order_relaxed)) {
    vk::NoteWeatherRendering(commandBuffer);
  }
  if (pRenderingInfo != nullptr) vk::NoteWindowSizeRendering(*pRenderingInfo);
  RISHADE_VK_HOST(vkCmdBeginRendering)(commandBuffer, pRenderingInfo);
}

RISHADE_SYSV void rishade_vk_intercept_vkCmdBeginRenderingKHR(VkCommandBuffer commandBuffer,
                                                            const VkRenderingInfo* pRenderingInfo) {
  if (vk::g_pending.load(std::memory_order_relaxed) != 0) vk::NoteRenderingBegun(commandBuffer, pRenderingInfo);
  if (vk::g_join.load(std::memory_order_relaxed) || vk::g_scene_watch.load(std::memory_order_relaxed)) {
    vk::NoteWeatherRendering(commandBuffer);
  }
  if (pRenderingInfo != nullptr) vk::NoteWindowSizeRendering(*pRenderingInfo);
  RISHADE_VK_HOST(vkCmdBeginRenderingKHR)(commandBuffer, pRenderingInfo);
}

RISHADE_SYSV void rishade_vk_intercept_vkCmdPipelineBarrier(VkCommandBuffer commandBuffer,
                                                          VkPipelineStageFlags srcStageMask,
                                                          VkPipelineStageFlags dstStageMask,
                                                          VkDependencyFlags dependencyFlags,
                                                          uint32_t memoryBarrierCount,
                                                          const VkMemoryBarrier* pMemoryBarriers,
                                                          uint32_t bufferMemoryBarrierCount,
                                                          const VkBufferMemoryBarrier* pBufferMemoryBarriers,
                                                          uint32_t imageMemoryBarrierCount,
                                                          const VkImageMemoryBarrier* pImageMemoryBarriers) {
  if ((vk::g_pending.load(std::memory_order_relaxed) & vk::BloomBit(vk::Key(commandBuffer))) != 0) {
    for (uint32_t i = 0; pImageMemoryBarriers != nullptr && i < imageMemoryBarrierCount; ++i) {
      vk::NoteImageChanged(commandBuffer, pImageMemoryBarriers[i].image);
    }
  }
  if (vk::g_weather.load(std::memory_order_relaxed)) {
    for (uint32_t i = 0; pImageMemoryBarriers != nullptr && i < imageMemoryBarrierCount; ++i) {
      vk::NoteWeatherBarrier(commandBuffer, pImageMemoryBarriers[i].image, pImageMemoryBarriers[i].newLayout);
    }
  }
  RISHADE_VK_HOST(vkCmdPipelineBarrier)(commandBuffer, srcStageMask, dstStageMask, dependencyFlags, memoryBarrierCount,
                                       pMemoryBarriers, bufferMemoryBarrierCount, pBufferMemoryBarriers,
                                       imageMemoryBarrierCount, pImageMemoryBarriers);
}

RISHADE_SYSV void rishade_vk_intercept_vkCmdPipelineBarrier2(VkCommandBuffer commandBuffer,
                                                           const VkDependencyInfo* pDependencyInfo) {
  if (pDependencyInfo != nullptr &&
      (vk::g_pending.load(std::memory_order_relaxed) & vk::BloomBit(vk::Key(commandBuffer))) != 0) {
    for (uint32_t i = 0; pDependencyInfo->pImageMemoryBarriers != nullptr && i < pDependencyInfo->imageMemoryBarrierCount;
         ++i) {
      vk::NoteImageChanged(commandBuffer, pDependencyInfo->pImageMemoryBarriers[i].image);
    }
  }
  if (pDependencyInfo != nullptr && vk::g_weather.load(std::memory_order_relaxed)) {
    for (uint32_t i = 0; pDependencyInfo->pImageMemoryBarriers != nullptr && i < pDependencyInfo->imageMemoryBarrierCount;
         ++i) {
      vk::NoteWeatherBarrier(commandBuffer, pDependencyInfo->pImageMemoryBarriers[i].image,
                             pDependencyInfo->pImageMemoryBarriers[i].newLayout);
    }
  }
  RISHADE_VK_HOST(vkCmdPipelineBarrier2)(commandBuffer, pDependencyInfo);
}

RISHADE_SYSV void rishade_vk_intercept_vkCmdPipelineBarrier2KHR(VkCommandBuffer commandBuffer,
                                                              const VkDependencyInfo* pDependencyInfo) {
  if (pDependencyInfo != nullptr &&
      (vk::g_pending.load(std::memory_order_relaxed) & vk::BloomBit(vk::Key(commandBuffer))) != 0) {
    for (uint32_t i = 0; pDependencyInfo->pImageMemoryBarriers != nullptr && i < pDependencyInfo->imageMemoryBarrierCount;
         ++i) {
      vk::NoteImageChanged(commandBuffer, pDependencyInfo->pImageMemoryBarriers[i].image);
    }
  }
  if (pDependencyInfo != nullptr && vk::g_weather.load(std::memory_order_relaxed)) {
    for (uint32_t i = 0; pDependencyInfo->pImageMemoryBarriers != nullptr && i < pDependencyInfo->imageMemoryBarrierCount;
         ++i) {
      vk::NoteWeatherBarrier(commandBuffer, pDependencyInfo->pImageMemoryBarriers[i].image,
                             pDependencyInfo->pImageMemoryBarriers[i].newLayout);
    }
  }
  RISHADE_VK_HOST(vkCmdPipelineBarrier2KHR)(commandBuffer, pDependencyInfo);
}

RISHADE_SYSV void rishade_vk_intercept_vkCmdDraw(VkCommandBuffer commandBuffer, uint32_t vertexCount,
                                               uint32_t instanceCount, uint32_t firstVertex, uint32_t firstInstance) {
  if (vk::g_join.load(std::memory_order_relaxed)) {
    vk::JoinedDraw joined;
    if (vk::BeginJoinedDraw(commandBuffer, &joined)) {
      RISHADE_VK_HOST(vkCmdBindPipeline)(commandBuffer, VK_PIPELINE_BIND_POINT_GRAPHICS, joined.twin);
      RISHADE_VK_HOST(vkCmdBindDescriptorSets)(commandBuffer, VK_PIPELINE_BIND_POINT_GRAPHICS, joined.layout,
                                              joined.set, 1, &joined.pictures, joined.offsets, &joined.offset);
      RISHADE_VK_HOST(vkCmdDraw)(commandBuffer, vertexCount, instanceCount, firstVertex, firstInstance);
      RISHADE_VK_HOST(vkCmdBindPipeline)(commandBuffer, VK_PIPELINE_BIND_POINT_GRAPHICS, joined.plain);
      return;
    }
  }
  RISHADE_VK_HOST(vkCmdDraw)(commandBuffer, vertexCount, instanceCount, firstVertex, firstInstance);
}

RISHADE_SYSV void rishade_vk_intercept_vkCmdDrawIndexed(VkCommandBuffer commandBuffer, uint32_t indexCount,
                                                      uint32_t instanceCount, uint32_t firstIndex,
                                                      int32_t vertexOffset, uint32_t firstInstance) {
  if (vk::g_join.load(std::memory_order_relaxed)) {
    vk::JoinedDraw joined;
    if (vk::BeginJoinedDraw(commandBuffer, &joined)) {
      RISHADE_VK_HOST(vkCmdBindPipeline)(commandBuffer, VK_PIPELINE_BIND_POINT_GRAPHICS, joined.twin);
      RISHADE_VK_HOST(vkCmdBindDescriptorSets)(commandBuffer, VK_PIPELINE_BIND_POINT_GRAPHICS, joined.layout,
                                              joined.set, 1, &joined.pictures, joined.offsets, &joined.offset);
      RISHADE_VK_HOST(vkCmdDrawIndexed)(commandBuffer, indexCount, instanceCount, firstIndex, vertexOffset,
                                       firstInstance);
      RISHADE_VK_HOST(vkCmdBindPipeline)(commandBuffer, VK_PIPELINE_BIND_POINT_GRAPHICS, joined.plain);
      return;
    }
  }
  RISHADE_VK_HOST(vkCmdDrawIndexed)(commandBuffer, indexCount, instanceCount, firstIndex, vertexOffset, firstInstance);
}

RISHADE_SYSV VkResult rishade_vk_intercept_vkEndCommandBuffer(VkCommandBuffer commandBuffer) {
  if (vk::g_trace.load(std::memory_order_relaxed)) {
    vk::TraceValuesAgain(commandBuffer, "the end of its command buffer", false);
  }
  if (vk::g_scene_watch.load(std::memory_order_relaxed)) {
    vk::Recording* recording = vk::FindRecording(commandBuffer);
    if (recording != nullptr && recording->sky_in_pass) vk::CommitScene(commandBuffer, recording);
  }
  if (vk::g_weather.load(std::memory_order_relaxed)) vk::ReturnWeatherDepth(commandBuffer);
  if ((vk::g_pending.load(std::memory_order_relaxed) & vk::BloomBit(vk::Key(commandBuffer))) != 0) {
    vk::AppendPost(commandBuffer);
  }
  return RISHADE_VK_HOST(vkEndCommandBuffer)(commandBuffer);
}

RISHADE_SYSV VkResult rishade_vk_intercept_vkCreateRenderPass(VkDevice device, const VkRenderPassCreateInfo* pCreateInfo,
                                                            const VkAllocationCallbacks*, VkRenderPass* pRenderPass) {
  const auto host = RISHADE_VK_HOST(vkCreateRenderPass);
  VkRenderPassCreateInfo kept_info{};
  std::vector<VkAttachmentDescription> kept;
  const VkRenderPassCreateInfo* used = pCreateInfo;
  if (pCreateInfo != nullptr && vk::g_weather.load(std::memory_order_relaxed) &&
      vk::KeepSceneDepth(*pCreateInfo, &kept)) {
    kept_info = *pCreateInfo;
    kept_info.pAttachments = kept.data();
    used = &kept_info;
  }
  VkResult result = host(device, used, nullptr, pRenderPass);
  if (result != VK_SUCCESS && used != pCreateInfo) {
    used = pCreateInfo;
    result = host(device, used, nullptr, pRenderPass);
  }
  if (result == VK_SUCCESS && vk::g_trace.load(std::memory_order_relaxed) && pCreateInfo != nullptr &&
      pRenderPass != nullptr) {
    vk::TracePass(*pRenderPass, *pCreateInfo);
  }
  if (result == VK_SUCCESS && vk::g_weather.load(std::memory_order_relaxed) && used != nullptr &&
      pRenderPass != nullptr) {
    vk::RememberPass(*pRenderPass, *used);
  }
  return result;
}

RISHADE_SYSV VkResult rishade_vk_intercept_vkCreateRenderPass2(VkDevice device, const VkRenderPassCreateInfo2* pCreateInfo,
                                                             const VkAllocationCallbacks*, VkRenderPass* pRenderPass) {
  const auto host = RISHADE_VK_HOST(vkCreateRenderPass2);
  VkRenderPassCreateInfo2 kept_info{};
  std::vector<VkAttachmentDescription2> kept;
  const VkRenderPassCreateInfo2* used = pCreateInfo;
  if (pCreateInfo != nullptr && vk::g_weather.load(std::memory_order_relaxed) &&
      vk::KeepSceneDepth(*pCreateInfo, &kept)) {
    kept_info = *pCreateInfo;
    kept_info.pAttachments = kept.data();
    used = &kept_info;
  }
  VkResult result = host(device, used, nullptr, pRenderPass);
  if (result != VK_SUCCESS && used != pCreateInfo) {
    used = pCreateInfo;
    result = host(device, used, nullptr, pRenderPass);
  }
  if (result == VK_SUCCESS && vk::g_trace.load(std::memory_order_relaxed) && pCreateInfo != nullptr &&
      pRenderPass != nullptr) {
    vk::TracePass(*pRenderPass, *pCreateInfo);
  }
  if (result == VK_SUCCESS && vk::g_weather.load(std::memory_order_relaxed) && used != nullptr &&
      pRenderPass != nullptr) {
    vk::RememberPass(*pRenderPass, *used);
  }
  return result;
}

RISHADE_SYSV VkResult rishade_vk_intercept_vkCreateRenderPass2KHR(VkDevice device,
                                                                const VkRenderPassCreateInfo2* pCreateInfo,
                                                                const VkAllocationCallbacks*,
                                                                VkRenderPass* pRenderPass) {
  const auto host = RISHADE_VK_HOST(vkCreateRenderPass2KHR);
  VkRenderPassCreateInfo2 kept_info{};
  std::vector<VkAttachmentDescription2> kept;
  const VkRenderPassCreateInfo2* used = pCreateInfo;
  if (pCreateInfo != nullptr && vk::g_weather.load(std::memory_order_relaxed) &&
      vk::KeepSceneDepth(*pCreateInfo, &kept)) {
    kept_info = *pCreateInfo;
    kept_info.pAttachments = kept.data();
    used = &kept_info;
  }
  VkResult result = host(device, used, nullptr, pRenderPass);
  if (result != VK_SUCCESS && used != pCreateInfo) {
    used = pCreateInfo;
    result = host(device, used, nullptr, pRenderPass);
  }
  if (result == VK_SUCCESS && vk::g_trace.load(std::memory_order_relaxed) && pCreateInfo != nullptr &&
      pRenderPass != nullptr) {
    vk::TracePass(*pRenderPass, *pCreateInfo);
  }
  if (result == VK_SUCCESS && vk::g_weather.load(std::memory_order_relaxed) && used != nullptr &&
      pRenderPass != nullptr) {
    vk::RememberPass(*pRenderPass, *used);
  }
  return result;
}

RISHADE_SYSV void rishade_vk_intercept_vkDestroyRenderPass(VkDevice device, VkRenderPass renderPass,
                                                         const VkAllocationCallbacks*) {
  if (vk::KeepForLater(&vk::Shaders::held_passes, vk::Key(renderPass))) return;
  if (vk::g_trace.load(std::memory_order_relaxed)) {
    vk::Shaders& state = vk::State();
    std::lock_guard<std::mutex> lock(state.mutex);
    state.pass_ids.erase(vk::Key(renderPass));
  }
  if (vk::g_weather.load(std::memory_order_relaxed)) {
    vk::Shaders& state = vk::State();
    std::lock_guard<std::mutex> lock(state.mutex);
    state.passes.erase(vk::Key(renderPass));
  }
  RISHADE_VK_HOST(vkDestroyRenderPass)(device, renderPass, nullptr);
}

}
