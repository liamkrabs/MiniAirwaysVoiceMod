#!/bin/sh
set -eu
cd "$(dirname "$0")"
out="../EmbeddedDeps/libMiniAirwaysMicrophone.dylib"
xcrun clang -Os -Wall -Wextra -Werror -Wno-unused-parameter -fobjc-arc -fblocks -dynamiclib \
    -fvisibility=hidden -mmacosx-version-min=10.14 -arch x86_64 -arch arm64 \
    -install_name @rpath/libMiniAirwaysMicrophone.dylib -Wl,-rpath,/usr/lib/swift \
    -framework AVFoundation -framework CoreMedia -framework Foundation \
    MacMicrophone.m MacInputCapture.m -o "$out"
codesign --force --sign - "$out"
