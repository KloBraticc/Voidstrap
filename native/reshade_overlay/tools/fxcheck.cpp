// Checks which ReShade effects the Voidstrap ReShade layer can run.
//
//   voidstrap-fxcheck <reshade dir> <output file>
//
// Compiles every .fx under <reshade dir>/Shaders with the same compiler,
// macros and include paths as the layer. Each effect is compiled in its own
// child process, so an effect that crashes the compiler only fails itself.
// Writes the relative paths of effects that cannot run, one per line, after a
// version header.

#include "effect_source.hpp"

#include <algorithm>
#include <cerrno>
#include <cstdio>
#include <filesystem>
#include <fstream>
#include <string>
#include <sys/wait.h>
#include <unistd.h>
#include <vector>

namespace fs = std::filesystem;

static const char* const Version = "voidstrap-fxcheck 2";

static const std::vector<std::string> HangingEffects = {"CobraFX/Frequency_CS.fx"};

static bool compiles(const fs::path& file, const std::vector<std::string>& includes)
{
    vkBasalt::CompileOptions options;
    options.path = file.string();
    const vkBasalt::EffectSource source = vkBasalt::compileEffectSource(options, includes);
    return source.error.empty() && source.codegen && !source.codegen->module().techniques.empty();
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
    std::vector<std::string> includes = {shaders.string()};
    std::vector<fs::path> effects;
    for (fs::recursive_directory_iterator it(shaders, ec), end; !ec && it != end; it.increment(ec))
    {
        if (it->is_directory())
            includes.push_back(it->path().string());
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
            if (done < 0 && errno == EINTR)
                continue;
            if (done < 0)
            {
                for (const auto& [child, index] : running)
                    unsupported.push_back(fs::relative(effects[index], shaders).generic_string());
                running.clear();
                return;
            }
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
        const std::string name = fs::relative(effects[i], shaders).generic_string();
        if (std::find(HangingEffects.begin(), HangingEffects.end(), name) != HangingEffects.end())
        {
            unsupported.push_back(name);
            continue;
        }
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
