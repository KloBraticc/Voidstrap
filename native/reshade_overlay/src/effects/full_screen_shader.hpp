#ifndef FULL_SCREEN_SHADER_HPP_INCLUDED
#define FULL_SCREEN_SHADER_HPP_INCLUDED

#include <set>
#include <string>

namespace vkBasalt
{
    std::set<std::string> findFullScreenVertexShaders(const std::string& source);
} // namespace vkBasalt

#endif // FULL_SCREEN_SHADER_HPP_INCLUDED
