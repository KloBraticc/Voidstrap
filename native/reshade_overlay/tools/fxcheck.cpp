// Checks which ReShade effects the Voidstrap ReShade layer can run.
//
//   voidstrap-fxcheck <reshade dir> <output file>
//
// Compiles every .fx under <reshade dir>/Shaders with the same compiler,
// macros and include paths as the layer. Each effect is compiled in its own
// child process, so an effect that crashes the compiler only fails itself.
// Writes the relative paths of effects that cannot run, one per line, after a
// version header.

#include "effect_codegen.hpp"
#include "effect_parser.hpp"
#include "effect_preprocessor.hpp"

#include <algorithm>
#include <cstdio>
#include <filesystem>
#include <fstream>
#include <string>
#include <sys/wait.h>
#include <unistd.h>
#include <vector>

namespace fs = std::filesystem;

static const char* const Version = "voidstrap-fxcheck 1";

static bool compiles(const fs::path& file, const std::vector<fs::path>& includes)
{
    reshadefx::preprocessor pp;
    pp.add_macro_definition("__RESHADE__", "60800");
    pp.add_macro_definition("__RESHADE_PERMUTATION__", "0");
    pp.add_macro_definition("__RESHADE_PERFORMANCE_MODE__", "1");
    pp.add_macro_definition("__VENDOR__", "0");
    pp.add_macro_definition("__DEVICE__", "0");
    pp.add_macro_definition("__RENDERER__", "0x20000");
    pp.add_macro_definition("__APPLICATION__", "0");
    pp.add_macro_definition("BUFFER_WIDTH", "1920");
    pp.add_macro_definition("BUFFER_HEIGHT", "1080");
    pp.add_macro_definition("BUFFER_RCP_WIDTH", "(1.0 / BUFFER_WIDTH)");
    pp.add_macro_definition("BUFFER_RCP_HEIGHT", "(1.0 / BUFFER_HEIGHT)");
    pp.add_macro_definition("BUFFER_COLOR_SPACE", "1");
    pp.add_macro_definition("BUFFER_COLOR_FORMAT", "28");
    pp.add_macro_definition("BUFFER_COLOR_BIT_DEPTH", "8");
    pp.add_macro_definition("BUFFER_COLOR_DEPTH", "8");
    for (const auto& include : includes)
        pp.add_include_path(include);
    pp.append_string(
        "#define tex2Doffset(s, coords, offset) tex2D(s, coords, offset)\n"
        "#define tex2Dlodoffset(s, coords, offset) tex2Dlod(s, coords, offset)\n"
        "#define tex2Dgather(s, t, c) tex2Dgather##c(s, t)\n"
        "#define tex2Dgatheroffset(s, t, o, c) tex2Dgather##c(s, t, o)\n"
        "#define tex2Dgather0 tex2DgatherR\n"
        "#define tex2Dgather1 tex2DgatherG\n"
        "#define tex2Dgather2 tex2DgatherB\n"
        "#define tex2Dgather3 tex2DgatherA\n");
    if (!pp.append_file(file) || pp.errors().find("error") != std::string::npos)
        return false;

    reshadefx::parser parser;
    std::unique_ptr<reshadefx::codegen> codegen(reshadefx::create_codegen_spirv(true, true, true, false, true));
    if (!parser.parse(pp.output(), codegen.get()) || parser.errors().find("error") != std::string::npos)
        return false;

    const reshadefx::effect_module& module = codegen->module();
    if (module.techniques.empty() || !module.storages.empty())
        return false;
    for (const auto& technique : module.techniques)
        for (const auto& pass : technique.passes)
            if (!pass.cs_entry_point.empty())
                return false;  // Compute shaders are not supported by the layer
    return true;
}

int main(int argc, char** argv)
{
    if (argc != 3)
    {
        std::fprintf(stderr, "usage: %s <reshade dir> <output file>\n", argv[0]);
        return 2;
    }
    const fs::path shaders = fs::path(argv[1]) / "Shaders";
    std::error_code ec;
    std::vector<fs::path> includes = {shaders};
    std::vector<fs::path> effects;
    for (fs::recursive_directory_iterator it(shaders, ec), end; !ec && it != end; it.increment(ec))
    {
        if (it->is_directory())
            includes.push_back(it->path());
        else if (it->path().extension() == ".fx")
            effects.push_back(it->path());
    }
    std::sort(effects.begin(), effects.end());

    std::vector<std::string> unsupported;
    const long jobs = std::max(1L, std::min(8L, sysconf(_SC_NPROCESSORS_ONLN)));
    std::vector<std::pair<pid_t, size_t>> running;
    auto reap = [&](bool all) {
        while (!running.empty() && (all || static_cast<long>(running.size()) >= jobs))
        {
            int status = 0;
            pid_t done = wait(&status);
            auto found = std::find_if(running.begin(), running.end(), [&](const auto& entry) { return entry.first == done; });
            if (found == running.end())
                continue;
            if (!WIFEXITED(status) || WEXITSTATUS(status) != 0)
                unsupported.push_back(fs::relative(effects[found->second], shaders).generic_string());
            running.erase(found);
        }
    };
    for (size_t i = 0; i < effects.size(); i++)
    {
        reap(false);
        pid_t child = fork();
        if (child == 0)
        {
            alarm(60);  // A runaway compile counts as a failure
            _exit(compiles(effects[i], includes) ? 0 : 1);
        }
        if (child < 0)
        {
            unsupported.push_back(fs::relative(effects[i], shaders).generic_string());
            continue;
        }
        running.emplace_back(child, i);
    }
    reap(true);
    std::sort(unsupported.begin(), unsupported.end());

    const std::string temporary = std::string(argv[2]) + ".tmp";
    {
        std::ofstream out(temporary, std::ios::trunc);
        out << "# " << Version << "\n";
        for (const auto& path : unsupported)
            out << path << "\n";
        if (!out)
            return 1;
    }
    fs::rename(temporary, argv[2], ec);
    std::printf("%zu effects, %zu unsupported\n", effects.size(), unsupported.size());
    return ec ? 1 : 0;
}
