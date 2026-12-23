#ifndef IMGUI_OVERLAY_HPP_INCLUDED
#define IMGUI_OVERLAY_HPP_INCLUDED

#include <array>
#include <chrono>
#include <map>
#include <memory>
#include <string>
#include <vector>

#include "device_objects.hpp"
#include "effect_session.hpp"
#include "logger.hpp"
#include "logical_device.hpp"

struct ImGuiContext;

namespace ImGui
{
    class FileBrowser;
}

namespace vkBasalt
{
    struct EffectTiming;

    class ImGuiOverlay
    {
    public:
        explicit ImGuiOverlay(LogicalDevice* pLogicalDevice);
        ~ImGuiOverlay();

        bool         claim(uint64_t owner);
        void         release(uint64_t owner);
        void         prepare(const DeviceQueue& queue, VkFormat format, uint32_t imageCount);
        VkRenderPass renderPassFor(VkFormat format);
        void         buildFrame(VkExtent2D extent, const std::vector<EffectTiming>& timings);
        void         draw(VkCommandBuffer commandBuffer, VkRenderPass renderPass, VkFramebuffer framebuffer, VkExtent2D extent);
        bool         showsTimings() const { return statisticsVisible && session.menuVisible(); }

    private:
        using Clock = std::chrono::steady_clock;

        enum class HomeView
        {
            Effects,
            AddEffects,
            Configs,
        };

        enum class KeyBinding
        {
            None,
            Toggle,
            Reload,
            Overlay,
        };

        static constexpr size_t frameHistorySize = 300;

        LogicalDevice*                   pLogicalDevice;
        EffectSession&                   session;
        DeviceObjects                    objects;
        ImGuiContext*                    context = nullptr;
        std::map<VkFormat, VkRenderPass> renderPasses;

        bool              backendReady  = false;
        VkQueue           backendQueue  = VK_NULL_HANDLE;
        VkFormat          backendFormat = VK_FORMAT_UNDEFINED;
        uint32_t          backendImages = 0;
        uint64_t          owner         = 0;
        Clock::time_point lastDrawn     = {};

        HomeView                        homeView          = HomeView::Effects;
        bool                            statisticsVisible = false;
        std::array<char, 128>           configName        = {};
        std::string                     shownConfig;
        std::string                     message;
        std::array<char, 128>           effectSearch = {};
        std::array<char, 128>           addSearch    = {};
        size_t                          insertPosition = 0;
        std::vector<std::string>        configNames;
        std::string                     defaultConfig;
        KeyBinding                      listeningFor = KeyBinding::None;
        std::unique_ptr<ShaderManagerConfig>         shaderPaths;
        std::unique_ptr<ImGui::FileBrowser>          directoryBrowser;
        std::unique_ptr<EffectLibrary::TestState>    shaderTest;
        std::array<float, frameHistorySize> frameTimes    = {};
        size_t                              nextFrameTime = 0;
        Clock::time_point                   nextGpuRead   = {};
        std::string                         gpuDirectory;
        bool                                gpuSearched = false;
        int                                 gpuUsage    = -1;
        long long                           gpuMemoryUsed  = -1;
        long long                           gpuMemoryTotal = -1;
        std::vector<LogEntry>               logEntries;
        Clock::time_point                   nextLogRead = {};
        std::array<char, 128>               logSearch   = {};
        int                                 lowestLogLevel = 0;

        void stopBackend();
        void sendInput();
        void drawWindows(const std::vector<EffectTiming>& timings);

        void drawHome();
        void drawConfigBar();
        void drawEffectList();
        void drawActiveEffects();
        bool drawActiveEffect(size_t index, std::vector<std::string>& names);
        void drawEffectDetails(EffectConfig& effect);
        void drawTechniques(EffectConfig& effect);
        void drawDefinitions(EffectConfig& effect);
        void drawAddEffects();
        void addEffect(const std::string& name, const std::string& source);
        void drawConfigs();
        void refreshConfigs();
        void drawSettings();
        void drawKeyBinding(KeyBinding binding, const char* label, const std::string& key);
        void drawShaders();
        void drawShaderTest();
        void rescanShaders();
        void drawStatistics(const std::vector<EffectTiming>& timings);
        void readGpuUsage();
        void drawDebugWindow();
        void drawLog();
    };
} // namespace vkBasalt

#endif // IMGUI_OVERLAY_HPP_INCLUDED
