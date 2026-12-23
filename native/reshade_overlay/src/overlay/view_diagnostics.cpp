#include "imgui_overlay.hpp"

#include <algorithm>
#include <filesystem>
#include <fstream>
#include <numeric>

#include "swapchain_renderer.hpp"

#include "imgui/imgui.h"

namespace vkBasalt
{
    namespace
    {
        constexpr auto gpuReadInterval = std::chrono::milliseconds(500);

        long long readNumber(const std::string& path)
        {
            std::ifstream file(path);
            long long     value = -1;
            return file >> value ? value : -1;
        }

        std::string findGpuDirectory(uint32_t vendor)
        {
            std::error_code error;
            for (std::filesystem::directory_iterator entry("/sys/class/drm", error), end; !error && entry != end; entry.increment(error))
            {
                const std::string directory = entry->path().string() + "/device";
                std::string       text;
                std::ifstream     file(directory + "/vendor");
                if (file >> text && std::strtoul(text.c_str(), nullptr, 16) == vendor && readNumber(directory + "/gpu_busy_percent") >= 0)
                    return directory;
            }
            return "";
        }
    } // namespace

    void ImGuiOverlay::readGpuUsage()
    {
        const auto now = Clock::now();
        if (now < nextGpuRead)
            return;
        nextGpuRead = now + gpuReadInterval;
        if (!gpuSearched)
        {
            gpuSearched  = true;
            gpuDirectory = findGpuDirectory(pLogicalDevice->properties.vendorID);
        }
        if (gpuDirectory.empty())
            return;
        gpuUsage       = static_cast<int>(readNumber(gpuDirectory + "/gpu_busy_percent"));
        gpuMemoryUsed  = readNumber(gpuDirectory + "/mem_info_vram_used");
        gpuMemoryTotal = readNumber(gpuDirectory + "/mem_info_vram_total");
    }

    void ImGuiOverlay::drawStatistics(const std::vector<EffectTiming>& timings)
    {
        readGpuUsage();
        const float total   = std::accumulate(frameTimes.begin(), frameTimes.end(), 0.0f);
        const auto  count   = frameHistorySize - static_cast<size_t>(std::count(frameTimes.begin(), frameTimes.end(), 0.0f));
        const float average = count > 0 ? total / static_cast<float>(count) : 0.0f;
        const float slowest = *std::max_element(frameTimes.begin(), frameTimes.end());

        ImGui::Text("%s", pLogicalDevice->properties.deviceName);
        ImGui::Text("%.1f FPS, %.2f ms on average, %.2f ms at most", average > 0.0f ? 1000.0f / average : 0.0f, average, slowest);
        ImGui::PlotLines("##frameTimes",
                         frameTimes.data(),
                         static_cast<int>(frameTimes.size()),
                         static_cast<int>(nextFrameTime),
                         nullptr,
                         0.0f,
                         std::max(slowest * 1.1f, 1.0f),
                         ImVec2(-1.0f, 90.0f));
        if (gpuUsage >= 0)
            ImGui::Text("GPU usage: %d%%", gpuUsage);
        if (gpuMemoryUsed >= 0 && gpuMemoryTotal > 0)
            ImGui::Text("GPU memory: %lld of %lld MB", gpuMemoryUsed >> 20, gpuMemoryTotal >> 20);

        ImGui::SeparatorText("GPU time per effect");
        if (timings.empty())
        {
            ImGui::TextDisabled("No effects are running");
            return;
        }
        if (!ImGui::BeginTable("Timings", 2, ImGuiTableFlags_RowBg | ImGuiTableFlags_BordersInnerV))
            return;
        float sum = 0.0f;
        for (const auto& timing : timings)
        {
            sum += timing.milliseconds;
            ImGui::TableNextColumn();
            ImGui::TextUnformatted(displayName(timing.name).c_str());
            ImGui::TableNextColumn();
            ImGui::Text("%.3f ms", timing.milliseconds);
        }
        ImGui::TableNextColumn();
        ImGui::TextUnformatted("Total");
        ImGui::TableNextColumn();
        ImGui::Text("%.3f ms", sum);
        ImGui::EndTable();
    }
} // namespace vkBasalt
