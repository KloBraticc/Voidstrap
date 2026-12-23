#include "lut_cube.hpp"

#include <algorithm>
#include <array>
#include <charconv>
#include <cmath>
#include <sstream>
#include <stdexcept>

namespace vkBasalt
{
    namespace
    {
        constexpr uint32_t largestCube  = 256;
        constexpr uint32_t largestTable = 65536;

        using Color = std::array<float, 3>;

        bool parseColor(const std::string& text, Color& color)
        {
            const char*       position = text.data();
            const char* const end      = text.data() + text.size();
            for (float& component : color)
            {
                while (position != end && (*position == ' ' || *position == '\t' || *position == '+'))
                    position++;
                const auto parsed = std::from_chars(position, end, component);
                if (parsed.ec != std::errc() || !std::isfinite(component))
                    return false;
                position = parsed.ptr;
            }
            return true;
        }

        uint32_t parseSize(const std::string& text, uint32_t largest)
        {
            std::istringstream stream(text);
            stream.imbue(std::locale::classic());
            uint32_t size = 0;
            if (!(stream >> size) || size < 2 || size > largest)
                throw std::runtime_error("the LUT size is not supported");
            return size;
        }

        bool startsWith(const std::string& line, const char* keyword, std::string& rest)
        {
            if (!line.starts_with(keyword))
                return false;
            rest = line.substr(std::string(keyword).size());
            return true;
        }
    } // namespace

    LutCube parseLutCube(const std::string& text)
    {
        LutCube            cube;
        std::istringstream stream(text);
        std::string        line;
        std::string        rest;
        size_t             filled = 0;
        while (std::getline(stream, line))
        {
            line.erase(0, std::min(line.find_first_not_of(" \t\r"), line.size()));
            if (line.empty() || line[0] == '#')
                continue;

            if (startsWith(line, "LUT_3D_SIZE", rest) || startsWith(line, "LUT_1D_SIZE", rest))
            {
                const bool table = line[4] == '1';
                cube.width       = parseSize(rest, table ? largestTable : largestCube);
                cube.height      = table ? 1 : cube.width;
                cube.depth       = table ? 1 : cube.width;
                cube.colors.assign(static_cast<size_t>(cube.width) * cube.height * cube.depth * 4, 1.0f);
                filled = 0;
                continue;
            }
            Color color;
            if (filled + 4 > cube.colors.size() || !parseColor(line, color))
                continue;
            std::copy(color.begin(), color.end(), cube.colors.begin() + static_cast<std::ptrdiff_t>(filled));
            filled += 4;
        }
        if (cube.colors.empty() || filled != cube.colors.size())
            throw std::runtime_error("the LUT file is not complete");
        return cube;
    }
} // namespace vkBasalt
