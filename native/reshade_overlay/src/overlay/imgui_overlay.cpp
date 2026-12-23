#include "imgui_overlay.hpp"

#include <algorithm>
#include <cstring>

#include "config_serializer.hpp"
#include "settings_manager.hpp"
#include "swapchain_renderer.hpp"

#include "imgui/imgui.h"
#include "imgui/backends/imgui_impl_vulkan.h"
#include "imgui/imfilebrowser.h"

#include <X11/keysym.h>

namespace vkBasalt
{
    namespace
    {
        constexpr auto     ownerTimeout  = std::chrono::milliseconds(500);
        constexpr uint32_t fewestImages  = 2;
        constexpr uint32_t descriptorMax = 100;

        const LogicalDevice* functionOwner = nullptr;

        void missingFunction()
        {
        }

        PFN_vkVoidFunction findFunction(const char* name, void* userData)
        {
            const auto* device = static_cast<const LogicalDevice*>(userData);
            if (std::strcmp(name, "vkGetPhysicalDeviceMemoryProperties") == 0)
                return reinterpret_cast<PFN_vkVoidFunction>(device->vki.GetPhysicalDeviceMemoryProperties);
            if (std::strcmp(name, "vkGetPhysicalDeviceProperties") == 0)
                return reinterpret_cast<PFN_vkVoidFunction>(device->vki.GetPhysicalDeviceProperties);
            if (std::strcmp(name, "vkGetPhysicalDeviceQueueFamilyProperties") == 0)
                return reinterpret_cast<PFN_vkVoidFunction>(device->vki.GetPhysicalDeviceQueueFamilyProperties);
            const bool isInstanceFunction = std::strstr(name, "PhysicalDevice") != nullptr || std::strstr(name, "Surface") != nullptr
                                            || std::strstr(name, "Instance") != nullptr;
            const auto function = isInstanceFunction ? nullptr : device->vkd.GetDeviceProcAddr(device->device, name);
            return function != nullptr ? function : missingFunction;
        }

        void checkResult(VkResult result)
        {
            checkVulkan(result, "Drawing the menu");
        }

        std::string layoutFile()
        {
            const std::string directory = ConfigSerializer::getBaseConfigDir();
            return directory.empty() ? "" : directory + "/imgui.ini";
        }

        ImGuiKey menuKey(uint32_t symbol)
        {
            if (symbol >= XK_a && symbol <= XK_z)
                return static_cast<ImGuiKey>(ImGuiKey_A + (symbol - XK_a));
            if (symbol >= XK_0 && symbol <= XK_9)
                return static_cast<ImGuiKey>(ImGuiKey_0 + (symbol - XK_0));
            switch (symbol)
            {
                case XK_Tab: return ImGuiKey_Tab;
                case XK_Left: return ImGuiKey_LeftArrow;
                case XK_Right: return ImGuiKey_RightArrow;
                case XK_Up: return ImGuiKey_UpArrow;
                case XK_Down: return ImGuiKey_DownArrow;
                case XK_Page_Up: return ImGuiKey_PageUp;
                case XK_Page_Down: return ImGuiKey_PageDown;
                case XK_Home: return ImGuiKey_Home;
                case XK_End: return ImGuiKey_End;
                case XK_Insert: return ImGuiKey_Insert;
                case XK_Delete: return ImGuiKey_Delete;
                case XK_BackSpace: return ImGuiKey_Backspace;
                case XK_space: return ImGuiKey_Space;
                case XK_Return: return ImGuiKey_Enter;
                case XK_KP_Enter: return ImGuiKey_KeypadEnter;
                case XK_Escape: return ImGuiKey_Escape;
                case XK_Shift_L: return ImGuiKey_LeftShift;
                case XK_Shift_R: return ImGuiKey_RightShift;
                case XK_Control_L: return ImGuiKey_LeftCtrl;
                case XK_Control_R: return ImGuiKey_RightCtrl;
                case XK_Alt_L: return ImGuiKey_LeftAlt;
                case XK_Alt_R: return ImGuiKey_RightAlt;
                default: return ImGuiKey_None;
            }
        }

        ImGuiKey modifierOf(ImGuiKey key)
        {
            switch (key)
            {
                case ImGuiKey_LeftShift:
                case ImGuiKey_RightShift: return ImGuiMod_Shift;
                case ImGuiKey_LeftCtrl:
                case ImGuiKey_RightCtrl: return ImGuiMod_Ctrl;
                case ImGuiKey_LeftAlt:
                case ImGuiKey_RightAlt: return ImGuiMod_Alt;
                default: return ImGuiKey_None;
            }
        }
    } // namespace

    ImGuiOverlay::ImGuiOverlay(LogicalDevice* pLogicalDevice)
        : pLogicalDevice(pLogicalDevice), session(EffectSession::instance()), objects(pLogicalDevice)
    {
        IMGUI_CHECKVERSION();
        context = ImGui::CreateContext();
        ImGui::SetCurrentContext(context);
        ImGuiIO& io        = ImGui::GetIO();
        io.IniFilename     = nullptr;
        io.LogFilename     = nullptr;
        io.MouseDrawCursor = true;
        io.ConfigFlags |= ImGuiConfigFlags_DockingEnable;
        if (const std::string file = layoutFile(); !file.empty())
            ImGui::LoadIniSettingsFromDisk(file.c_str());

        ImGui::StyleColorsDark();
        ImGuiStyle& style    = ImGui::GetStyle();
        style.Alpha          = 0.9f;
        style.WindowRounding = 5.0f;
    }

    ImGuiOverlay::~ImGuiOverlay()
    {
        ImGui::SetCurrentContext(context);
        stopBackend();
        if (const std::string file = layoutFile(); !file.empty())
            ImGui::SaveIniSettingsToDisk(file.c_str());
        ImGui::DestroyContext(context);
        ImGui::SetCurrentContext(nullptr);
        if (functionOwner == pLogicalDevice)
            functionOwner = nullptr;
        session.setMenuVisible(false);
    }

    bool ImGuiOverlay::claim(uint64_t wanted)
    {
        const auto now = Clock::now();
        if (owner != wanted && owner != 0 && now - lastDrawn < ownerTimeout)
            return false;
        if (owner != wanted && backendReady)
        {
            ImGui::SetCurrentContext(context);
            stopBackend();
        }
        owner     = wanted;
        lastDrawn = now;
        return true;
    }

    void ImGuiOverlay::release(uint64_t unwanted)
    {
        if (owner == unwanted)
            owner = 0;
    }

    void ImGuiOverlay::stopBackend()
    {
        if (!backendReady)
            return;
        if (functionOwner != pLogicalDevice)
            ImGui_ImplVulkan_LoadFunctions(VK_API_VERSION_1_0, findFunction, pLogicalDevice);
        functionOwner = pLogicalDevice;
        DeviceQueue*                           queue = pLogicalDevice->findQueue(backendQueue);
        std::unique_lock<std::recursive_mutex> queueLock;
        if (pLogicalDevice->guardsQueues && queue != nullptr)
            queueLock = std::unique_lock<std::recursive_mutex>(queue->submissionMutex);
        pLogicalDevice->vkd.QueueWaitIdle(backendQueue);
        ImGui_ImplVulkan_Shutdown();
        backendReady = false;
    }

    VkRenderPass ImGuiOverlay::renderPassFor(VkFormat format)
    {
        const auto [entry, isNew] = renderPasses.try_emplace(format, VK_NULL_HANDLE);
        if (entry->second == VK_NULL_HANDLE)
        {
            RenderPassDescription description;
            description.colorFormats = {format};
            entry->second            = objects.createRenderPass(description);
        }
        return entry->second;
    }

    void ImGuiOverlay::prepare(const DeviceQueue& queue, VkFormat format, uint32_t imageCount)
    {
        ImGui::SetCurrentContext(context);
        imageCount = std::max(imageCount, fewestImages);
        if (backendReady && (backendQueue != queue.queue || backendFormat != format || backendImages != imageCount))
            stopBackend();
        if (functionOwner != pLogicalDevice)
        {
            ImGui_ImplVulkan_LoadFunctions(VK_API_VERSION_1_0, findFunction, pLogicalDevice);
            functionOwner = pLogicalDevice;
        }
        if (backendReady)
            return;

        ImGui_ImplVulkan_InitInfo info   = {};
        info.ApiVersion                  = VK_API_VERSION_1_0;
        info.Instance                    = pLogicalDevice->instance;
        info.PhysicalDevice              = pLogicalDevice->physicalDevice;
        info.Device                      = pLogicalDevice->device;
        info.QueueFamily                 = queue.familyIndex;
        info.Queue                       = queue.queue;
        info.DescriptorPoolSize          = descriptorMax;
        info.MinImageCount               = fewestImages;
        info.ImageCount                  = imageCount;
        info.PipelineCache               = pLogicalDevice->pipelineCache;
        info.PipelineInfoMain.RenderPass = renderPassFor(format);
        info.CheckVkResultFn             = checkResult;
        if (!ImGui_ImplVulkan_Init(&info))
            throw VulkanError("Starting the menu", VK_ERROR_INITIALIZATION_FAILED);
        backendReady  = true;
        backendQueue  = queue.queue;
        backendFormat = format;
        backendImages = imageCount;
    }

    void ImGuiOverlay::sendInput()
    {
        ImGuiIO&          io    = ImGui::GetIO();
        const InputState& state = session.gameInput().state();
        io.AddMousePosEvent(state.mouseX, state.mouseY);
        for (const InputEvent& event : session.gameInput().events())
        {
            switch (event.kind)
            {
                case InputEvent::Kind::Character: io.AddInputCharacter(event.code); break;
                case InputEvent::Kind::Button: io.AddMouseButtonEvent(static_cast<int>(event.code), event.down); break;
                case InputEvent::Kind::Wheel: io.AddMouseWheelEvent(0.0f, event.wheel); break;
                case InputEvent::Kind::Key:
                {
                    const ImGuiKey key = menuKey(event.code);
                    if (key == ImGuiKey_None)
                        break;
                    if (modifierOf(key) != ImGuiKey_None)
                        io.AddKeyEvent(modifierOf(key), event.down);
                    io.AddKeyEvent(key, event.down);
                    break;
                }
            }
        }
    }

    void ImGuiOverlay::buildFrame(VkExtent2D extent, const std::vector<EffectTiming>& timings)
    {
        static Clock::time_point lastFrame = {};
        ImGuiIO&                 io        = ImGui::GetIO();
        const auto               now       = Clock::now();
        const float              seconds   = std::chrono::duration<float>(now - lastFrame).count();
        lastFrame                          = now;
        io.DeltaTime                       = std::clamp(seconds, 0.0001f, 0.25f);
        io.DisplaySize                     = ImVec2(static_cast<float>(extent.width), static_cast<float>(extent.height));
        frameTimes[nextFrameTime]          = io.DeltaTime * 1000.0f;
        nextFrameTime                      = (nextFrameTime + 1) % frameHistorySize;
        if (seconds > 0.25f)
            io.ClearInputKeys();
        sendInput();

        ImGui_ImplVulkan_NewFrame();
        ImGui::NewFrame();
        try
        {
            drawWindows(timings);
        }
        catch (const std::exception& e)
        {
            Logger::err(std::string("the menu could not be drawn: ") + e.what());
        }
        ImGui::Render();
        session.setKeysCaptured(session.menuVisible() && (io.WantTextInput || listeningFor != KeyBinding::None));
    }

    void ImGuiOverlay::draw(VkCommandBuffer commandBuffer, VkRenderPass renderPass, VkFramebuffer framebuffer, VkExtent2D extent)
    {
        VkRenderPassBeginInfo info = {};
        info.sType                 = VK_STRUCTURE_TYPE_RENDER_PASS_BEGIN_INFO;
        info.renderPass            = renderPass;
        info.framebuffer           = framebuffer;
        info.renderArea.extent     = extent;
        pLogicalDevice->vkd.CmdBeginRenderPass(commandBuffer, &info, VK_SUBPASS_CONTENTS_INLINE);
        ImGui_ImplVulkan_RenderDrawData(ImGui::GetDrawData(), commandBuffer);
        pLogicalDevice->vkd.CmdEndRenderPass(commandBuffer);
    }

    void ImGuiOverlay::drawWindows(const std::vector<EffectTiming>& timings)
    {
        const ImGuiViewport* viewport = ImGui::GetMainViewport();
        const ImVec2         size(std::clamp(viewport->WorkSize.x * 0.42f, 520.0f, 900.0f), std::clamp(viewport->WorkSize.y * 0.75f, 420.0f, 1000.0f));
        ImGui::SetNextWindowPos(ImVec2(viewport->WorkPos.x + 40.0f, viewport->WorkPos.y + 40.0f), ImGuiCond_FirstUseEver);
        ImGui::SetNextWindowSize(size, ImGuiCond_FirstUseEver);
        ImGui::SetNextWindowSizeConstraints(ImVec2(460.0f, 360.0f), ImVec2(FLT_MAX, FLT_MAX));

        statisticsVisible = false;
        if (ImGui::Begin("ReShade##voidstrap", nullptr, ImGuiWindowFlags_NoCollapse | ImGuiWindowFlags_NoDocking) && ImGui::BeginTabBar("ReShadeTabs"))
        {
            if (ImGui::BeginTabItem("Home"))
            {
                switch (homeView)
                {
                    case HomeView::Effects: drawHome(); break;
                    case HomeView::AddEffects: drawAddEffects(); break;
                    case HomeView::Configs: drawConfigs(); break;
                }
                ImGui::EndTabItem();
            }
            if (ImGui::BeginTabItem("Shaders"))
            {
                drawShaders();
                ImGui::EndTabItem();
            }
            const bool settingsOpen = ImGui::BeginTabItem("Settings");
            if (settingsOpen)
            {
                drawSettings();
                ImGui::EndTabItem();
            }
            else
            {
                listeningFor = KeyBinding::None;
            }
            if (ImGui::BeginTabItem("Statistics"))
            {
                statisticsVisible = true;
                drawStatistics(timings);
                ImGui::EndTabItem();
            }
            ImGui::EndTabBar();
        }
        ImGui::End();
        if (settingsManager.getShowDebugWindow())
            drawDebugWindow();
    }
} // namespace vkBasalt
