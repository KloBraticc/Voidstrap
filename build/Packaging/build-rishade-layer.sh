set -uo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
RID="${1:?A Linux runtime identifier is required}"
OUTPUT="${2:?An output library is required}"

case "$RID" in
  linux-x64|linux-arm64) ;;
  *) echo "rishade_layer: no native build for $RID"; exit 0 ;;
esac
[ "$(uname -s)" = "Linux" ] || { echo "rishade_layer: $RID is only built on Linux"; exit 0; }

CXX_COMPILER="${CXX:-c++}"
case "$RID" in
  linux-arm64)
    if [ "$(uname -m)" != "aarch64" ]; then
      CXX_COMPILER="${VOIDSTRAP_ARM64_CXX:-aarch64-linux-gnu-g++}"
    fi
    ;;
  linux-x64)
    if [ "$(uname -m)" != "x86_64" ]; then
      CXX_COMPILER="${VOIDSTRAP_X64_CXX:-x86_64-linux-gnu-g++}"
    fi
    ;;
esac
command -v "$CXX_COMPILER" >/dev/null 2>&1 || { echo "rishade_layer: $CXX_COMPILER is not installed"; exit 0; }
printf '#include <vulkan/vk_layer.h>\n' | "$CXX_COMPILER" -E -x c++ - >/dev/null 2>&1 || { echo "rishade_layer: the Vulkan headers are not installed"; exit 0; }

mkdir -p "$(dirname "$OUTPUT")"
OBJDIR="$(mktemp -d)"
trap 'rm -rf "$OBJDIR"' EXIT

EL="$ROOT/native/rishade_layer"
CXXFLAGS="-std=c++20 -O2 -fPIC -fvisibility=hidden -include $EL/glibc_compat.h -I$EL -ffile-prefix-map=$ROOT=."
CPP_FILES=(
  "$EL/graphics/vulkan/last_pass.cc"
  "$EL/graphics/vulkan/post_chain.cc"
  "$EL/graphics/vulkan/shader_graft.cc"
  "$EL/graphics/vulkan/shader_pack.cc"
  "$EL/graphics/vulkan/weather.cc"
  "$EL/graphics/vulkan/sky_maps.cc"
  "$EL/graphics/vulkan/sky_shaders.cc"
  "$EL/graphics/vulkan/layer_entry.cc"
)

OBJS=()
for src in "${CPP_FILES[@]}"; do
  base="$(basename "$src" .cc)"
  "$CXX_COMPILER" $CXXFLAGS -c -o "$OBJDIR/$base.o" "$src" || { echo "rishade_layer: $base.cc failed"; exit 0; }
  OBJS+=("$OBJDIR/$base.o")
done

# nodelete: Mocktail drops its Vulkan instance between the app and a game, and the
# layer must stay loaded while its threads still draw the sky pictures.
"$CXX_COMPILER" -shared -fPIC -static-libstdc++ -static-libgcc -Wl,--build-id=none -Wl,-z,nodelete -o "$OUTPUT.tmp" "${OBJS[@]}" -lpthread -lz || { echo "rishade_layer: link failed"; rm -f "$OUTPUT.tmp"; exit 0; }
mv -f "$OUTPUT.tmp" "$OUTPUT"
echo "rishade_layer: built $(basename "$OUTPUT") for $RID"
