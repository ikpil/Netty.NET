#!/usr/bin/env bash
set -euo pipefail

# netty-tcnative-parent-2.0.85.Final, non-FIPS boringssl-static
revision=0226f30467f540a3f62ef48d453f93927da199b6
checksum=fbae9c7816aa97b13b742e1387a99f3492a8d89990cee3af7399d44b4ddd4f73
source_dir=$(cd "$(dirname "$0")" && pwd)
output=${1:-.}
mkdir -p "$output"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
archive=${BORINGSSL_ARCHIVE:-"$work/source.tar.gz"}
if [[ -z "${BORINGSSL_ARCHIVE:-}" ]]; then
    curl -fsSL "https://codeload.github.com/google/boringssl/tar.gz/$revision" -o "$archive"
fi
echo "$checksum  $archive" | sha256sum -c -
tar -xzf "$archive" -C "$work" --strip-components=1

cmake -S "$work" -B "$work/build" -G Ninja -DCMAKE_POSITION_INDEPENDENT_CODE=ON \
    -DCMAKE_BUILD_TYPE=Release -DBUILD_TESTING=OFF \
    -DCMAKE_CXX_FLAGS=-DBORINGSSL_SHARED_LIBRARY -DCMAKE_C_FLAGS=-DBORINGSSL_SHARED_LIBRARY
cmake --build "$work/build" --target ssl crypto -j "${JOBS:-4}"
g++ -std=c++17 -O2 -fPIC -shared -I"$work/include" "$source_dir/netty_boringssl.cc" \
    -Wl,-Bsymbolic,-z,defs,--whole-archive "$work/build/libssl.a" "$work/build/libcrypto.a" \
    -Wl,--no-whole-archive -pthread -o "$output/libnetty_boringssl.so"
