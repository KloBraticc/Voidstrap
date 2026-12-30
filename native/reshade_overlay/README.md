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
- The FX compiler in `src/reshade` is ReShade's own (crosire/reshade `e613e4d`,
  6.8), with two Voidstrap patches: Windows style include paths (backslashes,
  wrong case) resolve on Linux, and SPIR-V keeps module wide sampler bindings.
  Effects get the same built-in macros as ReShade 6.8, and compute shaders run.
- Effects compile and load on a background thread, so the game keeps its frame
  rate while effects load or change. An effect that fails is skipped and shown
  in the menu, the others keep running.
- Each frame needs one extra queue submit. With no effects and the menu closed,
  frames pass straight through.
- `VOIDSTRAP_RESHADE_WAIT_EFFECTS=1` makes frames wait until the effects are
  ready, for tests.
- Voidstrap also uses the layer for its homepage background. Effects listed in
  `homeScreenEffects` only run while Roblox shows its home screen. The file in
  `homeScreenSignal` tells the layer when that is: Voidstrap writes a little
  endian 32 bit number to it, the lowest bit is set at home and the rest changes
  every 250 ms. If the number stops changing for a second, or the file is missing
  or unreadable, those effects stay off.
- `VOIDSTRAP_RESHADE_MENU=0` leaves only the effects from the config file: no
  menu, no reload key and no settings folder. The toggle key still works.
- Depth: the layer picks the depth buffer that matches the screen (Roblox
  creates several), keeps render passes from discarding it, and copies it
  into an R32F texture each frame. The copy resolves Roblox's 4x MSAA depth
  (`VOIDSTRAP_RESHADE_DEPTH_FLIP=1` turns it over for games that store it
  upside down).
  Roblox uses an infinite reversed-Z projection, so the copy also rewrites
  depth to what ReShade.fxh's linearization expects; otherwise effects like
  SSR get wrong distances and slide as the camera tilts
  (`VOIDSTRAP_RESHADE_DEPTH_CONVERT=0` keeps raw depth,
  `VOIDSTRAP_RESHADE_DEPTH_NEAR` sets the near plane, 0.1 by default).
- `tools/fxcheck.cpp` builds `voidstrap-fxcheck`, which Voidstrap runs after
  downloading shaders. It compiles every effect with this compiler (one child
  process each) and writes the ones that cannot run to
  `.voidstrap-unsupported`, which hides them from Voidstrap's list and the
  in-game menu.
- `VOIDSTRAP_RESHADE_DUMP_DIR`: creating a `request` file in that folder writes
  the next frame before and after effects, and the depth the effects read.

`generated/` holds the compiled built-in shaders, so the build needs no
glslang. Build with `build/Packaging/build-reshade-overlay.sh`.

Licenses: vkBasalt (zlib, `LICENSE`), ReShade FX compiler (BSD-3-Clause,
`src/reshade/LICENSE.md`), Dear ImGui (MIT, `src/imgui/LICENSE.txt`),
SPIR-V headers (MIT), stb (public domain).
