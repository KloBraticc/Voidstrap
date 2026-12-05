set -uo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
RID="${1:?A Linux runtime identifier is required}"
OUTPUT="${2:?An output library is required}"

case "$RID" in
  linux-x64|linux-arm64) ;;
  *) echo "reshade_overlay: no native build for $RID"; exit 0 ;;
esac
[ "$(uname -s)" = "Linux" ] || { echo "reshade_overlay: $RID is only built on Linux"; exit 0; }

CXX_COMPILER="${CXX:-c++}"
C_COMPILER="${CC:-cc}"
case "$RID" in
  linux-arm64)
    if [ "$(uname -m)" != "aarch64" ]; then
      CXX_COMPILER="${VOIDSTRAP_ARM64_CXX:-aarch64-linux-gnu-g++}"
      C_COMPILER="${VOIDSTRAP_ARM64_CC:-aarch64-linux-gnu-gcc}"
    fi
    ;;
  linux-x64)
    if [ "$(uname -m)" != "x86_64" ]; then
      CXX_COMPILER="${VOIDSTRAP_X64_CXX:-x86_64-linux-gnu-g++}"
      C_COMPILER="${VOIDSTRAP_X64_CC:-x86_64-linux-gnu-gcc}"
    fi
    ;;
esac
command -v "$CXX_COMPILER" >/dev/null 2>&1 || { echo "reshade_overlay: $CXX_COMPILER is not installed"; exit 0; }
command -v "$C_COMPILER" >/dev/null 2>&1 || { echo "reshade_overlay: $C_COMPILER is not installed"; exit 0; }
printf '#include <vulkan/vk_layer.h>\n#include <X11/extensions/XInput2.h>\n' | "$CXX_COMPILER" -E -x c++ - >/dev/null 2>&1 || { echo "reshade_overlay: the Vulkan or X11 headers are not installed"; exit 0; }

mkdir -p "$(dirname "$OUTPUT")"
OBJDIR="$(mktemp -d)"
trap 'rm -rf "$OBJDIR"' EXIT

RO="$ROOT/native/reshade_overlay"
S="$RO/src"
INCLUDES="-I$S -I$S/imgui -I$S/overlay -I$S/effects -I$S/effects/builtin -I$S/effects/params -I$S/reshade -I$RO/generated -I$RO/third_party"
COMMON="-O2 -fPIC -fvisibility=hidden -D_FILE_OFFSET_BITS=64 -DIMGUI_IMPL_VULKAN_NO_PROTOTYPES -include $RO/glibc_compat.h -ffile-prefix-map=$ROOT=."
CXXFLAGS="-std=c++20 -fvisibility-inlines-hidden -Wno-unknown-pragmas $COMMON $INCLUDES"
CFLAGS="-std=c11 $COMMON $INCLUDES"

CPP_FILES=(
  reshade/effect_codegen_spirv.cpp reshade/effect_expression.cpp reshade/effect_lexer.cpp reshade/effect_parser_exp.cpp reshade/effect_parser_stmt.cpp
  reshade/effect_preprocessor.cpp reshade/effect_symbol_table.cpp
  imgui/imgui.cpp imgui/imgui_draw.cpp imgui/imgui_tables.cpp imgui/imgui_widgets.cpp imgui/backends/imgui_impl_vulkan.cpp
  overlay/imgui_overlay.cpp overlay/view_add_effects.cpp overlay/view_configs.cpp overlay/view_debug.cpp
  overlay/view_diagnostics.cpp overlay/view_settings.cpp overlay/view_shader_manager.cpp overlay/view_shader_test.cpp
  overlay/view_main.cpp overlay/params/field_editor.cpp overlay/params/fields/field_bool.cpp
  overlay/params/fields/field_float.cpp overlay/params/fields/field_floatvec.cpp overlay/params/fields/field_int.cpp
  overlay/params/fields/field_intvec.cpp overlay/params/fields/field_uint.cpp overlay/params/fields/field_uintvec.cpp
  basalt.cpp buffer.cpp command_buffer.cpp config.cpp config_serializer.cpp settings_manager.cpp descriptor_set.cpp
  effects/effect.cpp effects/effect_registry.cpp effects/effect_reshade.cpp effects/effect_simple.cpp
  effects/effect_transfer.cpp effects/builtin/builtin_effects.cpp effects/builtin/effect_cas.cpp
  effects/builtin/effect_deband.cpp effects/builtin/effect_dls.cpp effects/builtin/effect_fxaa.cpp
  effects/builtin/effect_lut.cpp effects/builtin/effect_smaa.cpp reshade_parser.cpp fake_swapchain.cpp format.cpp
  framebuffer.cpp graphics_pipeline.cpp image.cpp image_view.cpp keyboard_input.cpp logger.cpp logical_swapchain.cpp
  lut_cube.cpp memory.cpp renderpass.cpp reshade_uniforms.cpp sampler.cpp shader.cpp util.cpp vkdispatch.cpp
  keyboard_input_x11.cpp mouse_input.cpp input_blocker.cpp debug_dump.cpp depth_resolve.cpp
)
C_FILES=(stb_image.c stb_image_resize.c)

JOBS="$(nproc 2>/dev/null || echo 4)"
compile() {
  local src="$1" obj="$OBJDIR/$(echo "$1" | tr '/' '_').o"
  case "$src" in
    *.c) "$C_COMPILER" $CFLAGS -c -o "$obj" "$S/$src" ;;
    *) "$CXX_COMPILER" $CXXFLAGS -c -o "$obj" "$S/$src" ;;
  esac || { echo "reshade_overlay: $src failed"; return 1; }
}
export -f compile
export OBJDIR S CFLAGS CXXFLAGS C_COMPILER CXX_COMPILER
printf '%s\n' "${CPP_FILES[@]}" "${C_FILES[@]}" | xargs -P "$JOBS" -I{} bash -c 'compile "$@"' _ {} || exit 0

"$CXX_COMPILER" -shared -fPIC -static-libstdc++ -static-libgcc -Wl,--build-id=none -Wl,--exclude-libs,ALL -o "$OUTPUT.tmp" "$OBJDIR"/*.o -lX11 -lXi -lpthread -lm || { echo "reshade_overlay: link failed"; rm -f "$OUTPUT.tmp"; exit 0; }
mv -f "$OUTPUT.tmp" "$OUTPUT"
echo "reshade_overlay: built $(basename "$OUTPUT") for $RID"

# The effect checker Voidstrap runs after downloading shaders. It uses the same
# FX compiler objects, so it agrees with the layer on what compiles.
CHECKER="$(dirname "$OUTPUT")/voidstrap-fxcheck"
"$CXX_COMPILER" $CXXFLAGS -c -o "$OBJDIR/fxcheck.o" "$RO/tools/fxcheck.cpp" || { echo "reshade_overlay: fxcheck.cpp failed"; exit 0; }
"$CXX_COMPILER" -static-libstdc++ -static-libgcc -Wl,--build-id=none -o "$CHECKER.tmp" "$OBJDIR/fxcheck.o" "$OBJDIR"/reshade_effect_*.o -lm || { echo "reshade_overlay: fxcheck link failed"; rm -f "$CHECKER.tmp"; exit 0; }
mv -f "$CHECKER.tmp" "$CHECKER"
echo "reshade_overlay: built $(basename "$CHECKER") for $RID"
