#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
source_dir="$PWD/.artifacts/jit/runtime-6aa72daa24f66c01c3d7b6a32519e9d21396deec"
stage="$PWD/.artifacts/coreclr-experiment"
mkdir -p "$stage/managed" "$stage/native"
dotnet build scripts/coreclr-game-host/CoreClrGameHost.csproj -c Release
# Use iOS assemblies built for this CoreCLR, rather than desktop ReadyToRun code.
managed_framework="$source_dir/artifacts/bin/runtime/net10.0-ios-Release-arm64"
python3 - "$stage/managed" <<'PY'
from pathlib import Path
import sys
for path in Path(sys.argv[1]).glob('*.dll'):
    path.unlink()
PY
cp "$managed_framework/"*.dll "$stage/managed/"
cp "$source_dir/artifacts/bin/coreclr/ios.arm64.Release/IL/System.Private.CoreLib.dll" "$stage/managed/"
cp scripts/coreclr-game-host/bin/Release/net10.0/RAL.CoreClrHost.dll "$stage/managed/"
bash scripts/prepare-coreclr-framework.sh "$stage/managed"
# Use the shared target directly, including during incremental native rebuilds.
runtime_library="$source_dir/artifacts/obj/coreclr/ios.arm64.Release/dlls/mscoree/coreclr/libcoreclr.dylib"
cp "$runtime_library" "$stage/native/"
cp "$source_dir/artifacts/bin/native/net10.0-ios-Release-arm64/"*.dylib "$stage/native/"
cp "$source_dir/LICENSE.TXT" "$source_dir/THIRD-PARTY-NOTICES.TXT" "$stage/managed/"
sdk_path=$(xcrun --sdk iphoneos --show-sdk-path)
xcrun clang -target arm64-apple-ios16.0 -isysroot "$sdk_path" -O2 -fvisibility=default \
    -c Native/CoreClrHost.c -o "$stage/CoreClrHost.o" \
    -I Native
xcrun clang -target arm64-apple-ios16.0 -isysroot "$sdk_path" -O2 -fvisibility=default \
    -c Native/CoreClrJitArena.c -o "$stage/CoreClrJitArena.o"
xcrun ar rcs "$stage/libralcoreclrhost.a" "$stage/CoreClrHost.o" "$stage/CoreClrJitArena.o"
echo "Staged CoreCLR experiment: $stage"
