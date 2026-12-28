#!/usr/bin/env python3
import argparse
import json
import os
import platform
import random
import re
import statistics
import subprocess
import sys
import time
from pathlib import Path

PROJECT = "src/Voidstrap.Cross/Voidstrap.Cross.csproj"
EDITS = {
    "method": ("src/Voidstrap.App/Utility/Platform.cs", r"(public static bool SupportsOverlays => )IsWindows;", r'\1"{n}".Length == 0 || IsWindows;'),
    "api": ("src/Voidstrap.Core/CpuTopology.cs", r"(public [^\n]*(?:class|struct) CpuTopology[^{;]*\{)", r"\1\n\tpublic const int Benchmark{n} = {n};\n"),
    "xaml": ("src/Voidstrap.App/UI/Elements/Settings/Pages/AppearancePage.xaml", r"(x:Class=)", r'Tag="{n}" \1'),
    "translation": ("src/Voidstrap.App/Resources/Strings.pt-BR.resx", r"(<data name=\"Menu\.Appearance\.Title\"[^>]*>\s*<value>)", r"\g<1>{n} "),
    "text": ("src/Voidstrap.App/Resources/Strings.resx", r"(<data name=\"Menu\.Appearance\.Title\"[^>]*>\s*<value>)", r"\g<1>{n} "),
    "native": ("native/voidlayer/voidstrap_overlay.c", r"\Z", "\nconst char voidstrap_benchmark_{n}[] = \"{n}\";\n"),
    "effects": ("native/rishade_layer/graphics/vulkan/layer_entry.cc", r"\Z", "\nextern const char voidstrap_benchmark_{n}[] = \"{n}\";\n"),
    "rust": ("native/voidimage/src/lib.rs", r"\Z", "\n#[unsafe(no_mangle)]\npub static VOIDSTRAP_BENCHMARK: u32 = {n};\n"),
}
SCENARIOS = ["nochange", *EDITS, "rebuild", "clean"]


def build(tree, configuration, extra):
    command = ["dotnet", "build", PROJECT, "-c", configuration, "-v:q", "-warnaserror", *extra]
    environment = dict(os.environ, DOTNET_CLI_UI_LANGUAGE="en", DOTNET_CLI_TELEMETRY_OPTOUT="1")
    started = time.monotonic()
    result = subprocess.run(command, cwd=tree, env=environment, capture_output=True, text=True)
    elapsed = time.monotonic() - started
    if result.returncode != 0:
        raise SystemExit(f"{tree}: the build failed\n{result.stdout[-4000:]}{result.stderr[-2000:]}")
    return elapsed


def clean(tree):
    listed = subprocess.run(
        ["find", "src", "external/wpfui/src", "-type", "d", "(", "-name", "obj", "-o", "-name", "bin", "-o", "-name", "obj-*", "-o", "-name", "bin-*", ")", "-prune", "-print0"],
        cwd=tree, capture_output=True, check=True,
    ).stdout.split(b"\0")
    subprocess.run(["rm", "-rf", "--", *[os.fsdecode(path) for path in listed if path], "obj"], cwd=tree, check=True)


def measure(tree, scenario, configuration, delay):
    extra = []
    path = original = None
    if scenario in EDITS:
        name, pattern, replacement = EDITS[scenario]
        path = Path(tree, name)
        original = path.read_bytes()
        edited, count = re.subn(pattern, replacement.replace("{n}", str(random.randrange(10**6, 10**7))), original.decode("utf-8"), count=1)
        if count != 1:
            raise SystemExit(f"{path}: the benchmark edit no longer matches")
        path.write_bytes(edited.encode("utf-8"))
    elif scenario == "rebuild":
        extra = ["--no-incremental"]
    elif scenario == "clean":
        clean(tree)
    try:
        time.sleep(delay)
        return build(tree, configuration, extra) + delay
    finally:
        if path:
            path.write_bytes(original)


def describe(tree, configuration):
    def run(*command):
        return subprocess.run(command, cwd=tree, capture_output=True, text=True).stdout.strip()

    pins = "\n".join(Path(tree, name).read_text(encoding="utf-8-sig") for name in ("global.json", "NuGet.config") if Path(tree, name).exists())
    return {
        "configuration": configuration,
        "sdk": run("dotnet", "--version"),
        "machine": platform.platform(),
        "processors": os.cpu_count(),
        "gcc": run("gcc", "--version").split("\n")[0],
        "cargo": run("cargo", "--version"),
        "governor": Path("/sys/devices/system/cpu/cpu0/cpufreq/scaling_governor").read_text().strip(),
        "pins": pins,
    }


def compare(baseline, candidate):
    before, after = statistics.median(baseline), statistics.median(candidate)
    spread = statistics.median([abs(value - before) for value in baseline] + [abs(value - after) for value in candidate])
    wins = sum(new < old for old, new in zip(baseline, candidate))
    return {
        "baseline_s": round(before, 2),
        "candidate_s": round(after, 2),
        "change_percent": round((after / before - 1) * 100, 1),
        "spread_s": round(spread, 2),
        "candidate_faster_pairs": f"{wins}/{len(baseline)}",
        "slower": after - before > max(3 * spread, before * 0.05),
        "baseline_runs": [round(value, 2) for value in baseline],
        "candidate_runs": [round(value, 2) for value in candidate],
    }


def main():
    parser = argparse.ArgumentParser(description="Compare build times of two Voidstrap trees in alternating pairs.")
    parser.add_argument("baseline")
    parser.add_argument("candidate")
    parser.add_argument("--scenarios", default="nochange,method,xaml,translation,native")
    parser.add_argument("--pairs", type=int, default=5)
    parser.add_argument("--configuration", default="Debug")
    parser.add_argument("--candidate-configuration")
    parser.add_argument("--slow-fixture", type=float, default=0, help="seconds added to every candidate build")
    parser.add_argument("--output")
    options = parser.parse_args()
    scenarios = options.scenarios.split(",")
    unknown = [name for name in scenarios if name not in SCENARIOS]
    if unknown:
        parser.error("unknown scenarios " + ", ".join(unknown))
    setups = [describe(options.baseline, options.configuration), describe(options.candidate, options.candidate_configuration or options.configuration)]
    differences = [name for name in setups[0] if setups[0][name] != setups[1][name]]
    if differences:
        raise SystemExit("The two trees cannot be compared, these differ: " + ", ".join(differences))
    trees = [(options.baseline, 0.0), (options.candidate, options.slow_fixture)]
    results = {}
    for scenario in scenarios:
        samples = ([], [])
        for tree, _ in trees:
            build(tree, options.configuration, [])
        for pair in range(options.pairs):
            for index in ((0, 1) if pair % 2 == 0 else (1, 0)):
                samples[index].append(measure(trees[index][0], scenario, options.configuration, trees[index][1]))
        results[scenario] = compare(*samples)
        print(scenario, json.dumps(results[scenario]), flush=True)
    setups[0].pop("pins")
    if options.output:
        Path(options.output).write_text(json.dumps({"setup": setups[0], "results": results}, indent=2) + "\n")
    return 1 if any(result["slower"] for result in results.values()) else 0


if __name__ == "__main__":
    sys.exit(main())
