#ifndef LUT_CUBE_HPP_INCLUDED
#define LUT_CUBE_HPP_INCLUDED

#include <cstdint>
#include <string>
#include <vector>

namespace vkBasalt
{
    struct LutCube
    {
        uint32_t           width  = 0;
        uint32_t           height = 0;
        uint32_t           depth  = 0;
        std::vector<float> colors;
    };

    LutCube parseLutCube(const std::string& text);
} // namespace vkBasalt

#endif // LUT_CUBE_HPP_INCLUDED
