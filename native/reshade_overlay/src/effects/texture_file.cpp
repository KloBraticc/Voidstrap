#include "texture_file.hpp"

#include <algorithm>
#include <bit>
#include <climits>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <filesystem>
#include <memory>
#include <stdexcept>

extern "C"
{
#include "stb_image.h"
#include "stb_image_dds.h"
#include "stb_image_resize.h"
}

#include "lut_cube.hpp"
#include "util.hpp"

namespace vkBasalt
{
    namespace
    {
        using Format = reshadefx::texture_format;

        constexpr long     largestFile   = 512L * 1024 * 1024;
        constexpr uint32_t largestSide   = 16384;
        constexpr uint64_t largestTexels = 16384ull * 8192;

        enum class Encoding
        {
            Unorm8,
            Unorm16,
            Half,
            Float,
            Integer,
            Rgb10A2,
            Rg11B10Float,
        };

        struct Layout
        {
            uint32_t components;
            Encoding encoding;
            uint32_t texelBytes;
        };

        struct DecodedImage
        {
            TextureSize          size;
            std::vector<uint8_t> bytes;
            std::vector<float>   floats;
        };

        Layout layoutOf(Format format)
        {
            switch (format)
            {
                case Format::r8: return {1, Encoding::Unorm8, 1};
                case Format::r16: return {1, Encoding::Unorm16, 2};
                case Format::r16f: return {1, Encoding::Half, 2};
                case Format::r32f: return {1, Encoding::Float, 4};
                case Format::r32u:
                case Format::r32i: return {1, Encoding::Integer, 4};
                case Format::rg8: return {2, Encoding::Unorm8, 2};
                case Format::rg16: return {2, Encoding::Unorm16, 4};
                case Format::rg16f: return {2, Encoding::Half, 4};
                case Format::rg32f: return {2, Encoding::Float, 8};
                case Format::rgba16: return {4, Encoding::Unorm16, 8};
                case Format::rgba16f: return {4, Encoding::Half, 8};
                case Format::rgba32f: return {4, Encoding::Float, 16};
                case Format::rgba32u:
                case Format::rgba32i: return {4, Encoding::Integer, 16};
                case Format::rgb10a2: return {4, Encoding::Rgb10A2, 4};
                case Format::rg11b10f: return {3, Encoding::Rg11B10Float, 4};
                default: return {4, Encoding::Unorm8, 4};
            }
        }

        std::vector<uint8_t> readFile(const std::string& path)
        {
            const std::unique_ptr<FILE, int (*)(FILE*)> file(std::fopen(path.c_str(), "rb"), &std::fclose);
            if (!file || std::fseek(file.get(), 0, SEEK_END) != 0)
                throw std::runtime_error("the file could not be opened");
            const long size = std::ftell(file.get());
            if (size <= 0 || size > largestFile)
                throw std::runtime_error("the file size is not supported");
            std::rewind(file.get());

            std::vector<uint8_t> data(static_cast<size_t>(size));
            if (std::fread(data.data(), 1, data.size(), file.get()) != data.size())
                throw std::runtime_error("the file could not be read");
            return data;
        }

        void checkSize(uint64_t width, uint64_t height)
        {
            if (width == 0 || height == 0 || width > largestSide || height > largestSide || width * height > largestTexels)
                throw std::runtime_error("the image size is not supported");
        }

        void checkDds(const std::vector<uint8_t>& file)
        {
            constexpr size_t headerSize = 128;
            const auto       word       = [&file](size_t offset) {
                uint32_t value = 0;
                std::memcpy(&value, file.data() + offset, sizeof(value));
                return value;
            };
            if (file.size() < headerSize)
                throw std::runtime_error("the DDS header is not complete");
            checkSize(word(16), word(12));

            const uint32_t pixelFlags = word(80);
            const uint32_t bitCount   = word(88);
            const bool     compressed = (pixelFlags & 0x4) != 0;
            const bool     cubeMap    = (word(112) & 0x200) != 0;
            if (cubeMap || word(28) > 16 || (!compressed && bitCount != 0 && bitCount != 24 && bitCount != 32))
                throw std::runtime_error("this kind of DDS file is not supported");
        }

        template<typename Component>
        std::vector<Component> takePixels(Component* pixels, int width, int height)
        {
            const std::unique_ptr<Component, void (*)(void*)> owner(pixels, &stbi_image_free);
            if (!owner)
                throw std::runtime_error("the image could not be decoded");
            checkSize(static_cast<uint64_t>(std::max(width, 0)), static_cast<uint64_t>(std::max(height, 0)));
            return std::vector<Component>(pixels, pixels + static_cast<size_t>(width) * height * 4);
        }

        DecodedImage decode(const std::string& path, bool wantsFloats)
        {
            const std::vector<uint8_t> file = readFile(path);
            DecodedImage               image;
            if (toLower(std::filesystem::path(path).extension().string()) == ".cube")
            {
                LutCube cube = parseLutCube(std::string(file.begin(), file.end()));
                image.size   = {cube.width, cube.height, cube.depth};
                image.floats = std::move(cube.colors);
                return image;
            }

            const int length   = static_cast<int>(file.size());
            int       width    = 0;
            int       height   = 0;
            int       channels = 0;
            if (stbi_dds_test_memory(file.data(), length))
            {
                checkDds(file);
                stbi_uc* pixels = stbi_dds_load_from_memory(file.data(), length, &width, &height, &channels, STBI_rgb_alpha);
                image.bytes     = takePixels(pixels, width, height);
            }
            else
            {
                if (!stbi_info_from_memory(file.data(), length, &width, &height, &channels))
                    throw std::runtime_error("the image format is not supported");
                checkSize(static_cast<uint64_t>(std::max(width, 0)), static_cast<uint64_t>(std::max(height, 0)));
                if (wantsFloats && stbi_is_hdr_from_memory(file.data(), length))
                    image.floats = takePixels(stbi_loadf_from_memory(file.data(), length, &width, &height, &channels, STBI_rgb_alpha), width, height);
                else
                    image.bytes = takePixels(stbi_load_from_memory(file.data(), length, &width, &height, &channels, STBI_rgb_alpha), width, height);
            }
            image.size = {static_cast<uint32_t>(width), static_cast<uint32_t>(height), 1};
            return image;
        }

        std::vector<float> toFloats(const std::vector<uint8_t>& bytes)
        {
            std::vector<float> floats(bytes.size());
            std::transform(bytes.begin(), bytes.end(), floats.begin(), [](uint8_t value) { return static_cast<float>(value) / 255.0f; });
            return floats;
        }

        std::vector<uint8_t> toBytes(const std::vector<float>& floats)
        {
            std::vector<uint8_t> bytes(floats.size());
            std::transform(floats.begin(), floats.end(), bytes.begin(), [](float value) {
                return static_cast<uint8_t>(std::clamp(value, 0.0f, 1.0f) * 255.0f + 0.5f);
            });
            return bytes;
        }

        void resize(DecodedImage& image, const TextureSize& size)
        {
            if (image.size == size)
                return;
            if (image.size.depth != size.depth)
                throw std::runtime_error("the image has a different depth than the texture");

            const int    width        = static_cast<int>(image.size.width);
            const int    height       = static_cast<int>(image.size.height);
            const int    outputWidth  = static_cast<int>(size.width);
            const int    outputHeight = static_cast<int>(size.height);
            const size_t values       = static_cast<size_t>(size.width) * size.height * 4;
            int          resized      = 0;
            if (size.depth != 1)
                throw std::runtime_error("the image has a different size than the texture");
            if (image.floats.empty())
            {
                std::vector<uint8_t> output(values);
                resized     = stbir_resize_uint8(image.bytes.data(), width, height, 0, output.data(), outputWidth, outputHeight, 0, 4);
                image.bytes = std::move(output);
            }
            else
            {
                std::vector<float> output(values);
                resized      = stbir_resize_float(image.floats.data(), width, height, 0, output.data(), outputWidth, outputHeight, 0, 4);
                image.floats = std::move(output);
            }
            if (!resized)
                throw std::runtime_error("the image could not be resized");
            image.size = size;
        }

        uint32_t smallFloat(float value, uint32_t mantissaBits)
        {
            if (!(value > 0.0f))
                return 0;
            const uint32_t bits     = std::bit_cast<uint32_t>(std::min(value, 65024.0f));
            const int32_t  exponent = static_cast<int32_t>(bits >> 23) - 127 + 15;
            const uint32_t mantissa = (bits & 0x7FFFFF) | 0x800000;
            if (exponent >= 1)
                return (static_cast<uint32_t>(exponent) << mantissaBits) | ((mantissa & 0x7FFFFF) >> (23 - mantissaBits));
            const uint32_t shift = 24 - mantissaBits + static_cast<uint32_t>(-exponent);
            return shift < 32 ? mantissa >> shift : 0;
        }

        void encode(uint8_t* output, const Layout& layout, const float* color)
        {
            const auto unorm = [color](uint32_t component, float scale) {
                return static_cast<uint32_t>(std::clamp(color[component], 0.0f, 1.0f) * scale + 0.5f);
            };
            const auto write = [output](uint32_t index, auto value) { std::memcpy(output + index * sizeof(value), &value, sizeof(value)); };
            switch (layout.encoding)
            {
                case Encoding::Rgb10A2: write(0, unorm(0, 1023.0f) | unorm(1, 1023.0f) << 10 | unorm(2, 1023.0f) << 20 | unorm(3, 3.0f) << 30); return;
                case Encoding::Rg11B10Float: write(0, smallFloat(color[0], 6) | smallFloat(color[1], 6) << 11 | smallFloat(color[2], 5) << 22); return;
                default: break;
            }
            for (uint32_t i = 0; i < layout.components; i++)
            {
                switch (layout.encoding)
                {
                    case Encoding::Unorm16: write(i, static_cast<uint16_t>(unorm(i, 65535.0f))); break;
                    case Encoding::Half:
                        write(i, static_cast<uint16_t>(smallFloat(std::abs(color[i]), 10) | (std::signbit(color[i]) ? 0x8000u : 0u)));
                        break;
                    case Encoding::Float: write(i, color[i]); break;
                    case Encoding::Integer: write(i, unorm(i, 255.0f)); break;
                    default: write(i, static_cast<uint8_t>(unorm(i, 255.0f))); break;
                }
            }
        }
    } // namespace

    uint32_t texelSize(Format format)
    {
        return layoutOf(format).texelBytes;
    }

    std::string findTextureFile(const std::string& name, const std::vector<std::string>& directories)
    {
        namespace fs = std::filesystem;

        std::string relative = name;
        std::replace(relative.begin(), relative.end(), '\\', '/');
        std::error_code error;
        if (fs::path(relative).is_absolute())
            return fs::is_regular_file(relative, error) ? relative : "";

        for (const auto& directory : directories)
        {
            fs::path resolved = directory;
            bool     found    = true;
            for (const auto& part : fs::path(relative))
            {
                if (fs::exists(resolved / part, error))
                {
                    resolved /= part;
                    continue;
                }
                const std::string wanted = toLower(part.string());
                found                    = false;
                for (fs::directory_iterator entry(resolved, error), end; !error && entry != end; entry.increment(error))
                {
                    if (toLower(entry->path().filename().string()) != wanted)
                        continue;
                    resolved = entry->path();
                    found    = true;
                    break;
                }
                if (!found)
                    break;
            }
            if (found && fs::is_regular_file(resolved, error))
                return resolved.string();
        }
        return "";
    }

    TextureFile readTextureFile(const std::string& path)
    {
        DecodedImage image = decode(path, false);
        if (image.bytes.empty())
            image.bytes = toBytes(image.floats);
        return {image.size, std::move(image.bytes)};
    }

    std::vector<uint8_t> loadTexturePixels(const std::string& path, Format format, const TextureSize& size)
    {
        const Layout layout      = layoutOf(format);
        const bool   wantsFloats = layout.encoding != Encoding::Unorm8;
        DecodedImage image       = decode(path, wantsFloats);
        resize(image, size);
        if (!wantsFloats && layout.components == 4)
            return image.floats.empty() ? std::move(image.bytes) : toBytes(image.floats);

        const std::vector<float> colors = image.floats.empty() ? toFloats(image.bytes) : std::move(image.floats);
        std::vector<uint8_t>     pixels(colors.size() / 4 * layout.texelBytes);
        for (size_t texel = 0; texel < colors.size() / 4; texel++)
            encode(pixels.data() + texel * layout.texelBytes, layout, colors.data() + texel * 4);
        return pixels;
    }
} // namespace vkBasalt
