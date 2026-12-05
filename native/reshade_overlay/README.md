# ReShade overlay layer

The Vulkan layer behind the ReShade extension on Linux. It runs ReShade `.fx`
effects with depth capture and draws an in-game ImGui menu (Home opens it,
Scroll Lock turns effects on and off).

Based on [vkBasalt overlay](https://github.com/Boux/vkBasalt_overlay) at
`0aa2fdd`, a fork of [vkBasalt](https://github.com/DadSchoorse/vkBasalt).
Voidstrap changes:

- Layer is `VK_LAYER_VOIDSTRAP_reshade`, so it never clashes with vkBasalt.
- Settings live in `$XDG_CONFIG_HOME/voidstrap-reshade`.
- `VOIDSTRAP_RESHADE_DIR` adds Voidstrap's shader pack to the shader search paths.
- Home opens the menu, Scroll Lock toggles effects, depth capture is on by default.
- A missing or broken texture is replaced by a blank one instead of crashing.

`generated/` holds the compiled built-in shaders, so the build needs no
glslang. Build with `build/Packaging/build-reshade-overlay.sh`.

Licenses: vkBasalt (zlib, `LICENSE`), ReShade FX compiler (BSD-3-Clause,
`src/reshade/LICENSE.md`), Dear ImGui (MIT, `src/imgui/LICENSE.txt`),
SPIR-V headers (MIT), stb (public domain).
