#!/usr/bin/env bash
# Builds the Blitz.Net native library (native/blitz_native) for the host, or for the given Rust target
# triples, copying cross builds to native/runtimes/<rid>/native/ (packed into Blitz.Net.Native.nupkg).
#
#   ./build.sh                                   # host, release
#   ./build.sh x86_64-unknown-linux-gnu aarch64-unknown-linux-gnu
#   DEBUG=1 ./build.sh
#
# Target triple -> RID:
#   x86_64-unknown-linux-gnu  linux-x64      aarch64-unknown-linux-gnu  linux-arm64
#   x86_64-apple-darwin       osx-x64        aarch64-apple-darwin       osx-arm64
#   aarch64-linux-android     android-arm64  (use cargo-ndk: cargo ndk -t arm64-v8a build --release)
#   aarch64-apple-ios         ios-arm64      (static lib libblitz_native.a; P/Invoke via "__Internal")
#   x86_64-pc-windows-msvc    win-x64        aarch64-pc-windows-msvc    win-arm64
# For Linux targets from macOS/Windows, `cargo zigbuild --target <triple>` or `cross build` work well.
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
crate="$here/blitz_native"
runtimes="$here/runtimes"

command -v cargo >/dev/null 2>&1 || { echo "cargo not found: install Rust from https://rustup.rs" >&2; exit 1; }

profile_flag="--release"; profile_dir="release"
if [[ "${DEBUG:-}" == "1" ]]; then profile_flag=""; profile_dir="debug"; fi

rid_of() {
  case "$1" in
    x86_64-pc-windows-msvc) echo "win-x64 blitz_native.dll" ;;
    aarch64-pc-windows-msvc) echo "win-arm64 blitz_native.dll" ;;
    x86_64-unknown-linux-gnu) echo "linux-x64 libblitz_native.so" ;;
    aarch64-unknown-linux-gnu) echo "linux-arm64 libblitz_native.so" ;;
    x86_64-apple-darwin) echo "osx-x64 libblitz_native.dylib" ;;
    aarch64-apple-darwin) echo "osx-arm64 libblitz_native.dylib" ;;
    aarch64-linux-android) echo "android-arm64 libblitz_native.so" ;;
    x86_64-linux-android) echo "android-x64 libblitz_native.so" ;;
    aarch64-apple-ios) echo "ios-arm64 libblitz_native.a" ;;
    *) echo "" ;;
  esac
}

cd "$crate"
if [[ $# -eq 0 ]]; then
  cargo build $profile_flag
  echo "Built $crate/target/$profile_dir (the Blitz.Net.Native project copies the library on build)."
  exit 0
fi

for t in "$@"; do
  read -r rid file <<<"$(rid_of "$t")"
  [[ -n "$rid" ]] || { echo "unknown target $t" >&2; exit 1; }
  rustup target add "$t" >/dev/null
  cargo build $profile_flag --target "$t"
  mkdir -p "$runtimes/$rid/native"
  cp "target/$t/$profile_dir/$file" "$runtimes/$rid/native/"
  echo "$t -> $runtimes/$rid/native/$file"
done
