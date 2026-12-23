#include "imgui_overlay.hpp"

#include <algorithm>
#include <cstdlib>
#include <filesystem>

#include "config_serializer.hpp"

#include "imgui/imgui.h"
#include "imgui/imfilebrowser.h"

namespace vkBasalt
{
    namespace
    {
        bool drawPathList(const char* label, std::vector<std::string>& paths)
        {
            if (!ImGui::TreeNode(label, "%s (%zu)", label, paths.size()))
                return false;
            size_t removed = paths.size();
            for (size_t i = 0; i < paths.size(); i++)
            {
                ImGui::PushID(static_cast<int>(i));
                if (ImGui::SmallButton("X"))
                    removed = i;
                ImGui::SameLine();
                ImGui::TextUnformatted(paths[i].c_str());
                ImGui::PopID();
            }
            const bool changed = removed < paths.size();
            if (changed)
                paths.erase(paths.begin() + static_cast<std::ptrdiff_t>(removed));
            ImGui::TreePop();
            return changed;
        }
    } // namespace

    void ImGuiOverlay::rescanShaders()
    {
        shaderPaths->discoveredShaderPaths.clear();
        shaderPaths->discoveredTexturePaths.clear();
        for (const auto& directory : shaderPaths->parentDirectories)
            ConfigSerializer::scanForShaders(directory, *shaderPaths);
    }

    void ImGuiOverlay::drawShaders()
    {
        if (!shaderPaths)
            shaderPaths = std::make_unique<ShaderManagerConfig>(ConfigSerializer::loadShaderManagerConfig());
        bool changed = false;

        ImGui::BeginChild("ShadersContent");
        if (const char* voidstrap = std::getenv("VOIDSTRAP_RESHADE_DIR"))
            ImGui::TextWrapped("Voidstrap's shaders: %s", voidstrap);
        ImGui::SeparatorText("Your shader folders");
        if (ImGui::Button("Add Folder..."))
        {
            if (!directoryBrowser)
                directoryBrowser = std::make_unique<ImGui::FileBrowser>(ImGuiFileBrowserFlags_SelectDirectory | ImGuiFileBrowserFlags_HideRegularFiles
                                                                        | ImGuiFileBrowserFlags_CloseOnEsc);
            const char* home = std::getenv("HOME");
            directoryBrowser->SetTitle("Add Shader Folder");
            directoryBrowser->SetPwd(home != nullptr ? home : "/");
            directoryBrowser->Open();
        }
        ImGui::SameLine();
        if (ImGui::Button("Rescan All"))
        {
            rescanShaders();
            changed = true;
        }
        if (drawPathList("Folders", shaderPaths->parentDirectories))
        {
            rescanShaders();
            changed = true;
        }
        changed |= drawPathList("Discovered Shader Paths", shaderPaths->discoveredShaderPaths);
        changed |= drawPathList("Discovered Texture Paths", shaderPaths->discoveredTexturePaths);
        ImGui::SeparatorText("Test");
        drawShaderTest();
        ImGui::EndChild();

        if (directoryBrowser)
        {
            directoryBrowser->Display();
            if (directoryBrowser->HasSelected())
            {
                const std::string selected = directoryBrowser->GetSelected().string();
                directoryBrowser->ClearSelected();
                auto& directories = shaderPaths->parentDirectories;
                if (std::find(directories.begin(), directories.end(), selected) == directories.end())
                {
                    directories.push_back(selected);
                    rescanShaders();
                    changed = true;
                }
            }
        }
        if (!changed)
            return;
        ConfigSerializer::saveShaderManagerConfig(*shaderPaths);
        session.shaderPathsChanged();
    }

    void ImGuiOverlay::drawShaderTest()
    {
        if (shaderTest)
            pLogicalDevice->effectLibrary->readTest(*shaderTest);
        const bool running = shaderTest && shaderTest->remaining > 0;
        ImGui::BeginDisabled(running);
        if (ImGui::Button("Test All Shaders"))
        {
            shaderTest = std::make_unique<EffectLibrary::TestState>();
            pLogicalDevice->effectLibrary->startTest(findShaderFiles());
        }
        ImGui::EndDisabled();
        if (!shaderTest)
            return;

        const auto& results = shaderTest->results;
        const float total   = static_cast<float>(results.size() + shaderTest->remaining);
        if (running)
            ImGui::ProgressBar(static_cast<float>(results.size()) / total);
        const auto failed = std::count_if(results.begin(), results.end(), [](const ShaderTestResult& result) { return !result.error.empty(); });
        ImGui::Text("%zu tested, %zu failed", results.size(), static_cast<size_t>(failed));
        for (const auto& result : results)
        {
            if (result.error.empty())
                continue;
            if (ImGui::TreeNode(result.path.c_str(), "%s", std::filesystem::path(result.path).filename().c_str()))
            {
                ImGui::TextWrapped("%s", result.error.c_str());
                ImGui::TreePop();
            }
        }
    }
} // namespace vkBasalt
