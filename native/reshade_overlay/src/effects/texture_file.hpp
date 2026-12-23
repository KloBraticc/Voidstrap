#ifndef TEXTURE_FILE_HPP_INCLUDED
#define TEXTURE_FILE_HPP_INCLUDED

#include <cstdint>
#include <string>
#include <vector>

#include "effect_module.hpp"

namespace vkBasalt
{
    struct TextureSize
    {
        uint32_t width  = 1;
        uint32_t height = 1;
        uint32_t depth  = 1;

        auto operator<=>(const TextureSize&) const = default;
    };

    struct TextureFile
    {
        TextureSize          size;
        std::vector<uint8_t> pixels;
    };

    uint32_t    texelSize(reshadefx::texture_format format);
    std::string findTextureFile(const std::string& name, const std::vector<std::string>& directories);
    TextureFile readTextureFile(const std::string& path);

    std::vector<uint8_t> loadTexturePixels(const std::string& path, reshadefx::texture_format format, const TextureSize& size);
} // namespace vkBasalt

#endif // TEXTURE_FILE_HPP_INCLUDED
