<#
.SYNOPSIS
  Builds the Blitz.Net native library (native/blitz_native) for the host or for given Rust targets,
  and copies the results to native/runtimes/<rid>/native/ where the Blitz.Net.Native NuGet pack picks them up.

.EXAMPLE
  ./build.ps1                                   # host build (release)
  ./build.ps1 -Targets x86_64-pc-windows-msvc,aarch64-pc-windows-msvc
  ./build.ps1 -Debug

  Cross-compiling (see docs/en/native-rust.md):
    linux-x64     x86_64-unknown-linux-gnu      (on Linux, or `cargo zigbuild` / `cross` from Windows/macOS)
    linux-arm64   aarch64-unknown-linux-gnu
    osx-x64       x86_64-apple-darwin           (macOS host required for the Apple SDK)
    osx-arm64     aarch64-apple-darwin
    android-arm64 aarch64-linux-android         (cargo-ndk: `cargo ndk -t arm64-v8a build --release`)
    ios-arm64     aarch64-apple-ios             (static library: libblitz_native.a, link with "__Internal")
#>
param(
    [string[]] $Targets = @(),
    [switch] $Debug
)
$ErrorActionPreference = 'Stop'
$crate = Join-Path $PSScriptRoot 'blitz_native'
$runtimes = Join-Path $PSScriptRoot 'runtimes'

if (-not (Get-Command cargo -ErrorAction SilentlyContinue)) {
    throw 'cargo was not found. Install Rust from https://rustup.rs and re-run.'
}

$profileArgs = @()
$profileDir = 'debug'
if (-not $Debug) { $profileArgs = @('--release'); $profileDir = 'release' }

# Rust target triple -> .NET runtime identifier and library file name
$map = @{
    'x86_64-pc-windows-msvc'     = @('win-x64',       'blitz_native.dll')
    'aarch64-pc-windows-msvc'    = @('win-arm64',     'blitz_native.dll')
    'x86_64-unknown-linux-gnu'   = @('linux-x64',     'libblitz_native.so')
    'aarch64-unknown-linux-gnu'  = @('linux-arm64',   'libblitz_native.so')
    'x86_64-apple-darwin'        = @('osx-x64',       'libblitz_native.dylib')
    'aarch64-apple-darwin'       = @('osx-arm64',     'libblitz_native.dylib')
    'aarch64-linux-android'      = @('android-arm64', 'libblitz_native.so')
    'x86_64-linux-android'       = @('android-x64',   'libblitz_native.so')
    'aarch64-apple-ios'          = @('ios-arm64',     'libblitz_native.a')
}

Push-Location $crate
try {
    if ($Targets.Count -eq 0) {
        & cargo build @profileArgs
        if ($LASTEXITCODE -ne 0) { throw "cargo build failed ($LASTEXITCODE)" }
        $file = if ($IsWindows -or $env:OS -eq 'Windows_NT') { 'blitz_native.dll' } elseif ($IsMacOS) { 'libblitz_native.dylib' } else { 'libblitz_native.so' }
        Write-Host "Built $(Join-Path $crate "target/$profileDir/$file")"
        Write-Host 'The Blitz.Net.Native project copies this file automatically on build.'
    }
    else {
        foreach ($t in $Targets) {
            if (-not $map.ContainsKey($t)) { throw "Unknown target '$t'. Known: $($map.Keys -join ', ')" }
            & rustup target add $t | Out-Null
            & cargo build @profileArgs --target $t
            if ($LASTEXITCODE -ne 0) { throw "cargo build --target $t failed ($LASTEXITCODE)" }
            $rid, $file = $map[$t]
            $src = Join-Path $crate "target/$t/$profileDir/$file"
            $dst = Join-Path $runtimes "$rid/native"
            New-Item -ItemType Directory -Force $dst | Out-Null
            Copy-Item $src $dst -Force
            Write-Host "$t -> $dst/$file"
        }
    }
}
finally { Pop-Location }
