#include "full_screen_shader.hpp"

#include <algorithm>
#include <cctype>
#include <map>
#include <vector>

#include "util.hpp"

namespace vkBasalt
{
    namespace
    {
        using Tokens = std::vector<std::string>;

        bool isWordCharacter(char character)
        {
            return std::isalnum(static_cast<unsigned char>(character)) || character == '_';
        }

        Tokens tokenize(const std::string& source)
        {
            Tokens tokens;
            for (size_t i = 0; i < source.size();)
            {
                const char character = source[i];
                if (character == '#')
                {
                    i = std::min(source.find('\n', i), source.size());
                    continue;
                }
                if (character == '"')
                {
                    const size_t end = source.find('"', i + 1);
                    if (end == std::string::npos)
                        break;
                    tokens.push_back("\"\"");
                    i = end + 1;
                    continue;
                }
                if (!isWordCharacter(character))
                {
                    if (!std::isspace(static_cast<unsigned char>(character)))
                        tokens.emplace_back(1, character);
                    i++;
                    continue;
                }
                const bool number = std::isdigit(static_cast<unsigned char>(character));
                size_t     end    = i;
                while (end < source.size() && (isWordCharacter(source[end]) || (number && source[end] == '.')))
                    end++;
                tokens.push_back(source.substr(i, end - i));
                i = end;
            }
            return tokens;
        }

        size_t matching(const Tokens& tokens, size_t start, const char* open, const char* close)
        {
            size_t depth = 0;
            for (size_t i = start; i < tokens.size(); i++)
            {
                if (tokens[i] == open)
                    depth++;
                else if (tokens[i] == close && --depth == 0)
                    return i;
            }
            return tokens.size();
        }

        std::string normalized(const Tokens& tokens, size_t start, size_t bodyStart, size_t end)
        {
            std::map<std::string, std::string> parameters;
            for (size_t i = start; i + 1 < bodyStart; i++)
                if (tokens[i + 1] == ":")
                    parameters.emplace(tokens[i], "$" + std::to_string(parameters.size()));

            std::string result;
            for (size_t i = start; i <= end; i++)
            {
                if (i < bodyStart && tokens[i] == "in")
                    continue;
                const auto parameter = parameters.find(tokens[i]);
                if (parameter != parameters.end())
                    result += parameter->second;
                else
                    result += i < bodyStart ? toLower(tokens[i]) : tokens[i];
                result += ' ';
            }
            return result;
        }

        template<typename Visitor>
        void visitFunctions(const std::string& source, Visitor visit)
        {
            const Tokens tokens = tokenize(source);
            for (size_t i = 0; i + 2 < tokens.size(); i++)
            {
                if (tokens[i] != "void" || tokens[i + 2] != "(")
                    continue;
                const size_t parametersEnd = matching(tokens, i + 2, "(", ")");
                if (parametersEnd + 1 >= tokens.size() || tokens[parametersEnd + 1] != "{")
                    continue;
                const size_t bodyEnd = matching(tokens, parametersEnd + 1, "{", "}");
                if (bodyEnd == tokens.size())
                    return;
                visit(tokens[i + 1], normalized(tokens, i + 2, parametersEnd + 1, bodyEnd));
                i = bodyEnd;
            }
        }
    } // namespace

    std::set<std::string> findFullScreenVertexShaders(const std::string& source)
    {
        static const char* const triangle =
            " ) { $2 . x = ( $0 = = 2 ) ? 2.0 : 0.0 ; $2 . y = ( $0 = = 1 ) ? 2.0 : 0.0 ; "
            "$1 = float4 ( $2 * float2 ( 2.0 , - 2.0 ) + float2 ( - 1.0 , 1.0 ) , 0.0 , 1.0 ) ; } ";
        static const std::string signature = "( uint $0 : sv_vertexid , out float4 $1 : sv_position , out float2 $2 : texcoord";

        std::set<std::string> matches;
        std::set<std::string> others;
        visitFunctions(source, [&](const std::string& name, const std::string& text) {
            const bool match = text == signature + triangle || text == signature + "0" + triangle;
            (match ? matches : others).insert(name);
        });
        std::erase_if(matches, [&others](const std::string& name) { return others.count(name) != 0; });
        return matches;
    }
} // namespace vkBasalt
