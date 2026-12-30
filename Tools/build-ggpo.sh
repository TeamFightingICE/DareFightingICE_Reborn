#!/usr/bin/env bash
# build-ggpo.sh
# Rebuilds Assets/Plugins/x86_64/GGPO.dll from upstream GGPO (pond3r/ggpo, MIT) plus the small DFIR fork patch
# Tools/ggpo-dfir-prediction.patch, which adds ggpo_set_input_predictor (a swappable guess for inputs that
# have not arrived; without it GGPO behaves exactly as upstream). See docs/GGPO_FORK.md.
# Requires Visual Studio 2022 (or Build Tools) with the "Desktop development with C++" workload.
# Run from Git Bash in the project root:  bash Tools/build-ggpo.sh
#
#   * ThirdParty/ggpo still identical to upstream  -> the patch is applied, then built.
#   * ThirdParty/ggpo already changed (editing the fork) -> built as it is, and the patch file is rewritten
#     from it, so the tracked patch always matches the DLL that was built.
#
# GGPO's CMake hard-codes the shared MSVC runtime (/MD), so the matching vcruntime DLLs are
# copied next to GGPO.dll (app-local deployment, permitted by Microsoft's redist terms).

set -euo pipefail

GGPO_REPO="https://github.com/pond3r/ggpo.git"
GGPO_COMMIT="7ddadef8546a7d99ff0b3530c6056bc8ee4b9c0a"   # upstream master, 2019-11-07

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
SRC="$ROOT/ThirdParty/ggpo"
BUILD="$ROOT/ThirdParty/ggpo-build"
OUT="$ROOT/Assets/Plugins/x86_64"
PATCH="$ROOT/Tools/ggpo-dfir-prediction.patch"
VSWHERE="/c/Program Files (x86)/Microsoft Visual Studio/Installer/vswhere.exe"
[ -x "$VSWHERE" ] || { echo "vswhere.exe not found: install Visual Studio 2022 or its Build Tools" >&2; exit 1; }
VS="$("$VSWHERE" -latest -products '*' -version '[17.0,18.0)' \
        -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath | tr -d '\r')"
[ -n "$VS" ] || { echo "no Visual Studio 2022 with the C++ workload found" >&2; exit 1; }
VS="$(cygpath -u "$VS")"

# -print -quit instead of "| head -1": head closing the pipe early kills find with SIGPIPE under pipefail.
CMAKE="$(find "$VS" -name cmake.exe -path '*CMake/bin*' -print -quit)"
CRT="$(find "$VS/VC/Redist/MSVC" -type d -path '*x64/Microsoft.VC143.CRT' ! -path '*onecore*' -print -quit)"
[ -n "$CMAKE" ] && [ -n "$CRT" ] || { echo "cmake.exe or the VC143 CRT not found under $VS" >&2; exit 1; }

FRESH=0
if [ ! -d "$SRC/.git" ]; then
    git clone "$GGPO_REPO" "$SRC"
    FRESH=1
fi
git -C "$SRC" fetch --depth 1 origin "$GGPO_COMMIT" 2>/dev/null || true   # offline is fine if the commit is already here
if ! git -C "$SRC" rev-parse --quiet --verify "$GGPO_COMMIT^{commit}" >/dev/null; then
    echo "GGPO commit $GGPO_COMMIT is not in $SRC (no network?); $(basename "$PATCH") left untouched" >&2
    exit 1
fi
# A fresh clone is at upstream HEAD: pin it first, or a newer upstream would look like fork edits and overwrite the patch.
[ "$FRESH" = 1 ] && git -C "$SRC" checkout --quiet "$GGPO_COMMIT"

if git -C "$SRC" diff --quiet "$GGPO_COMMIT" -- src; then
    git -C "$SRC" checkout --quiet "$GGPO_COMMIT"
    git -C "$SRC" apply --whitespace=nowarn "$PATCH"
    echo "applied $(basename "$PATCH")"
else
    # Write to a temp file first: a failing git diff must never truncate the patch.
    PATCH_TMP="$PATCH.tmp"   # not TMP: that is the exported temp-folder variable MSBuild uses
    trap 'rm -f "$PATCH_TMP"' EXIT
    git -C "$SRC" diff "$GGPO_COMMIT" -- src > "$PATCH_TMP"
    [ -s "$PATCH_TMP" ] || { echo "git diff produced an empty patch; $(basename "$PATCH") left untouched" >&2; exit 1; }
    if cmp -s "$PATCH_TMP" "$PATCH"; then
        echo "ThirdParty/ggpo is modified: building it as it is; $(basename "$PATCH") already matches"
    else
        echo "ThirdParty/ggpo is modified: building it as it is; $(basename "$PATCH") rewritten from it:"
        git diff --no-index --stat "$PATCH" "$PATCH_TMP" || true
        mv "$PATCH_TMP" "$PATCH"
    fi
fi

"$CMAKE" -S "$SRC" -B "$BUILD" -G "Visual Studio 17 2022" -A x64 \
    -DGGPO_BUILD_VECTORWAR=OFF -DBUILD_SHARED_LIBS=ON -Wno-dev
"$CMAKE" --build "$BUILD" --config Release

mkdir -p "$OUT"
cp "$BUILD/bin/x64/Release/GGPO.dll" "$OUT/"
cp "$CRT/vcruntime140.dll" "$CRT/vcruntime140_1.dll" "$OUT/"
cp "$SRC/LICENSE" "$OUT/GGPO-LICENSE.txt"
echo "GGPO.dll ($GGPO_COMMIT + DFIR fork) -> $OUT"
