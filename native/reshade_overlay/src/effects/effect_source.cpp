#include "effect_source.hpp"

#include <algorithm>
#include <filesystem>

#include "effect_parser.hpp"
#include "effect_preprocessor.hpp"
#include "full_screen_shader.hpp"
#include "util.hpp"

namespace vkBasalt
{
    namespace
    {
        uint32_t dxgiFormat(uint32_t colorBits)
        {
            return colorBits == 16 ? 10 : colorBits == 10 ? 24 : 28;
        }

        // The same built-in macros ReShade 6.8 defines for every effect.
        void addReshadeMacros(reshadefx::preprocessor& pp, const CompileOptions& options)
        {
            pp.add_macro_definition("__RESHADE__", "60800");
            pp.add_macro_definition("__RESHADE_PERMUTATION__", "0");
            pp.add_macro_definition("__RESHADE_PERFORMANCE_MODE__", "1");
            pp.add_macro_definition("__VENDOR__", "0");
            pp.add_macro_definition("__DEVICE__", "0");
            pp.add_macro_definition("__RENDERER__", "0x20000");
            pp.add_macro_definition("__APPLICATION__", "0");
            pp.add_macro_definition("BUFFER_WIDTH", std::to_string(options.width));
            pp.add_macro_definition("BUFFER_HEIGHT", std::to_string(options.height));
            pp.add_macro_definition("BUFFER_RCP_WIDTH", "(1.0 / BUFFER_WIDTH)");
            pp.add_macro_definition("BUFFER_RCP_HEIGHT", "(1.0 / BUFFER_HEIGHT)");
            pp.add_macro_definition("BUFFER_COLOR_SPACE", std::to_string(options.colorSpace));
            pp.add_macro_definition("BUFFER_COLOR_FORMAT", std::to_string(dxgiFormat(options.colorBits)));
            pp.add_macro_definition("BUFFER_COLOR_BIT_DEPTH", std::to_string(options.colorBits));
            pp.add_macro_definition("BUFFER_COLOR_DEPTH", std::to_string(options.colorBits));
        }

        // Conversion macros ReShade adds for effects written for older versions.
        void addReshadeCompatibilityMacros(reshadefx::preprocessor& pp)
        {
            pp.append_string(
                "#define tex2Doffset(s, coords, offset) tex2D(s, coords, offset)\n"
                "#define tex2Dlodoffset(s, coords, offset) tex2Dlod(s, coords, offset)\n"
                "#define tex2Dgather(s, t, c) tex2Dgather##c(s, t)\n"
                "#define tex2Dgatheroffset(s, t, o, c) tex2Dgather##c(s, t, o)\n"
                "#define tex2Dgather0 tex2DgatherR\n"
                "#define tex2Dgather1 tex2DgatherG\n"
                "#define tex2Dgather2 tex2DgatherB\n"
                "#define tex2Dgather3 tex2DgatherA\n");
        }

        bool preprocess(reshadefx::preprocessor&             pp,
                        const CompileOptions&                options,
                        const std::vector<ShaderDefinition>& definitions,
                        const std::vector<std::string>&      includePaths)
        {
            addReshadeMacros(pp, options);
            for (const auto& definition : definitions)
                pp.add_macro_definition(definition.name, definition.value);
            for (const auto& path : includePaths)
                pp.add_include_path(path);
            addReshadeCompatibilityMacros(pp);
            return pp.append_file(options.path);
        }

        bool redefines(const std::string& errors, const std::string& macro)
        {
            return errors.find("redefinition of '" + macro + "'") != std::string::npos;
        }

        std::vector<std::pair<std::string, std::string>> changeableMacros(const reshadefx::preprocessor&  pp,
                                                                          const CompileOptions&           options,
                                                                          const std::vector<std::string>& includePaths)
        {
            std::vector<std::pair<std::string, std::string>> macros;
            std::vector<ShaderDefinition>                    definitions;
            for (const auto& [name, value] : pp.used_macro_definitions())
            {
                if (name.empty() || name[0] == '_' || name.starts_with("BUFFER_") || name.starts_with("RESHADE_") || trimmed(value).empty())
                    continue;
                macros.emplace_back(name, trimmed(value));
                definitions.push_back({name, "(" + trimmed(value) + ")"});
            }

            reshadefx::preprocessor probe;
            preprocess(probe, options, definitions, includePaths);
            std::erase_if(macros, [&probe](const auto& macro) { return redefines(probe.errors(), macro.first); });
            std::sort(macros.begin(), macros.end());
            return macros;
        }

        void compile(EffectSource& source, const CompileOptions& options, const std::vector<std::string>& includePaths)
        {
            std::error_code fileError;
            if (!std::filesystem::is_regular_file(options.path, fileError))
            {
                source.error = "The effect file is missing: " + options.path;
                return;
            }

            auto pp          = std::make_unique<reshadefx::preprocessor>();
            auto definitions = options.definitions;
            bool readable    = preprocess(*pp, options, definitions, includePaths);
            if (!readable && std::erase_if(definitions, [&pp](const auto& definition) { return redefines(pp->errors(), definition.name); }) > 0)
            {
                pp       = std::make_unique<reshadefx::preprocessor>();
                readable = preprocess(*pp, options, definitions, includePaths);
            }
            if (!readable)
            {
                source.error = pp->errors().empty() ? "The effect file could not be read: " + options.path : pp->errors();
                return;
            }
            source.warnings = pp->errors();
            if (definitions.empty())
            {
                source.macros = changeableMacros(*pp, options, includePaths);
            }
            else
            {
                reshadefx::preprocessor defaults;
                preprocess(defaults, options, {}, includePaths);
                source.macros = changeableMacros(defaults, options, includePaths);
            }

            source.fullScreenVertexShaders = findFullScreenVertexShaders(pp->output());

            reshadefx::parser                   parser;
            std::unique_ptr<reshadefx::codegen> codegen(reshadefx::create_codegen_spirv(true, true, true, false, true));
            if (!parser.parse(pp->output(), codegen.get()))
            {
                source.error = parser.errors().empty() ? "The effect could not be compiled" : parser.errors();
                return;
            }
            source.warnings += parser.errors();
            if (codegen->module().techniques.empty())
            {
                source.error = "This effect has no techniques";
                return;
            }
            source.codegen = std::move(codegen);
        }
    } // namespace

    EffectSource compileEffectSource(const CompileOptions& options, const std::vector<std::string>& includePaths)
    {
        EffectSource source;
        try
        {
            compile(source, options, includePaths);
        }
        catch (const std::exception& e)
        {
            source.codegen.reset();
            source.error = std::string("The effect compiler failed: ") + e.what();
        }
        return source;
    }
} // namespace vkBasalt
