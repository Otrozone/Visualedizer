#!/usr/bin/env bash
set -euo pipefail

if [[ $# != 1 ]]; then
    echo "Usage: bash build-ffmpeg-win-x64.sh OUTPUT_DIRECTORY" >&2
    exit 2
fi

version=9.1
source_archive="ffmpeg-${version}.tar.xz"
source_sha256=1a4d394ae63d190a526cd052eb4415c156b5c5e2df37efab41a7de0b8fde2433
script_path="$(realpath -- "${BASH_SOURCE[0]}")"
mkdir -p -- "$1"
output="$(realpath -- "$1")"
work="$(mktemp -d)"
trap 'rm -rf -- "$work"' EXIT

cd "$work"
curl --fail --location --retry 3 --silent --show-error \
    "https://ffmpeg.org/releases/${source_archive}" --output "$source_archive"
printf '%s  %s\n' "$source_sha256" "$source_archive" | sha256sum --check
tar --extract --file "$source_archive"

cd "ffmpeg-${version}"
./configure \
    --arch=x86_64 --target-os=mingw32 --cross-prefix=x86_64-w64-mingw32- --enable-cross-compile \
    --disable-autodetect --disable-network --disable-debug --disable-doc --disable-ffplay \
    --disable-gpl --disable-version3 --disable-nonfree --extra-ldflags=-static
make -j"$(nproc)" ffmpeg.exe ffprobe.exe
x86_64-w64-mingw32-strip ffmpeg.exe ffprobe.exe

cp -- ffmpeg.exe ffprobe.exe COPYING.LGPLv2.1 "$work/$source_archive" "$script_path" "$output/"
