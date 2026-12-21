<#
.SYNOPSIS
    Downloads the official Cactus engine (libcactus shared library, cactus.h, LICENSE) and the Needle 3
    weights, pinned and SHA-256 verified. No Python is required.

.DESCRIPTION
    The engine release is pinned to Cactus 4.2.2 (Hugging Face Cactus-Compute/cactus, revision
    7a7cdaecce37d83bea9060a1b8be81daba02c00c), the version pinned by the official Python client
    (cactus/agent/fetch.py). The release manifest is verified against a pinned SHA-256 and every artifact
    against the manifest.

    Cactus publishes its shared library only inside per-platform "cactus_runtime" wheels; a wheel is a zip
    archive, so the library is extracted directly. No wrapper is built: see native/wrapper/README.md.

.PARAMETER Rid
    .NET runtime identifiers to fetch. Defaults to the current machine.
    Supported: win-x64, win-arm64, linux-x64, linux-arm64, linux-musl-x64, linux-musl-arm64, osx-arm64, osx-x64.

.PARAMETER SkipModel
    Do not download models/needle3.cact.

.EXAMPLE
    ./native/fetch-runtime.ps1
    ./native/fetch-runtime.ps1 -Rid win-x64,linux-x64,osx-arm64
#>
[CmdletBinding()]
param(
    [string[]] $Rid,
    [switch] $SkipModel
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Add-Type -AssemblyName System.IO.Compression.FileSystem

$EngineVersion = '4.2.2'
$EngineRevision = '7a7cdaecce37d83bea9060a1b8be81daba02c00c'
$ManifestSha256 = 'bf121e6c66e933b0a310d39e36606509aff1e1aa4ff63aa7544683ee32b5e1a7'
$ModelRevision = 'd6c7d6a2e9655505e0f8e23339356dd1705900eb'
$ModelSha256 = 'c9d915eca282ed42d1a09b143b592adb4cc6744ffe2d294adf5cfc5548170c38'

$EngineBase = "https://huggingface.co/Cactus-Compute/cactus/resolve/$EngineRevision/releases/$EngineVersion"
$ModelUrl = "https://huggingface.co/Cactus-Compute/needle3/resolve/$ModelRevision/needle3.cact"

# .NET RID -> (wheel tag, library file)
$Platforms = @{
    'win-x64'          = @('win_amd64', 'libcactus.dll')
    'win-arm64'        = @('win_arm64', 'libcactus.dll')
    'linux-x64'        = @('manylinux2014_x86_64', 'libcactus.so')
    'linux-arm64'      = @('manylinux2014_aarch64', 'libcactus.so')
    'linux-musl-x64'   = @('musllinux_1_2_x86_64', 'libcactus.so')
    'linux-musl-arm64' = @('musllinux_1_2_aarch64', 'libcactus.so')
    'osx-arm64'        = @('macosx_11_0_arm64', 'libcactus.dylib')
    'osx-x64'          = @('macosx_11_0_x86_64', 'libcactus.dylib')
}

$NativeDir = $PSScriptRoot
$RepoRoot = Split-Path $NativeDir -Parent
$Temp = Join-Path ([System.IO.Path]::GetTempPath()) ("cactus-fetch-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force $Temp | Out-Null

function Get-Sha256([string] $Path) {
    (Get-FileHash -Algorithm SHA256 -LiteralPath $Path).Hash.ToLowerInvariant()
}

function Get-Verified([string] $Url, [string] $Destination, [string] $Sha256) {
    if ((Test-Path -LiteralPath $Destination) -and (Get-Sha256 $Destination) -eq $Sha256) {
        return
    }
    $partial = "$Destination.part"
    Invoke-WebRequest -Uri $Url -OutFile $partial -UseBasicParsing
    $actual = Get-Sha256 $partial
    if ($actual -ne $Sha256) {
        Remove-Item -LiteralPath $partial -Force
        throw "Checksum mismatch for $Url (expected $Sha256, got $actual)"
    }
    Move-Item -LiteralPath $partial -Destination $Destination -Force
}

function Get-CurrentRid {
    $arch = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
    if ($IsWindows -or $env:OS -eq 'Windows_NT') { return "win-$arch" }
    if ($IsMacOS) { return "osx-$arch" }
    if ((Get-ChildItem /lib/ld-musl-* -ErrorAction SilentlyContinue)) { return "linux-musl-$arch" }
    return "linux-$arch"
}

try {
    if (-not $Rid) { $Rid = @(Get-CurrentRid) }
    $Rid = @($Rid | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })

    $manifestPath = Join-Path $Temp 'manifest.json'
    Get-Verified "$EngineBase/manifest.json" $manifestPath $ManifestSha256
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    if ($manifest.version -ne $EngineVersion -or $manifest.api -ne 'cactus') {
        throw 'Incompatible engine release manifest.'
    }
    $files = $manifest.files

    $includeDir = Join-Path $NativeDir 'include'
    $buildDir = Join-Path $NativeDir 'build'
    New-Item -ItemType Directory -Force $includeDir, $buildDir | Out-Null
    Get-Verified "$EngineBase/LICENSE" (Join-Path $buildDir 'LICENSE-cactus.txt') $files.'LICENSE'.sha256
    Get-Verified "$EngineBase/linux-x86_64/cactus.h" (Join-Path $includeDir 'cactus.h') $files.'linux-x86_64/cactus.h'.sha256

    foreach ($r in $Rid) {
        if (-not $Platforms.ContainsKey($r)) {
            throw "Unsupported runtime identifier '$r'. Supported: $($Platforms.Keys -join ', ')"
        }
        $tag, $library = $Platforms[$r]
        $wheelName = "python/cactus_runtime-$EngineVersion-py3-none-$tag.whl"
        $wheel = Join-Path $Temp ("$tag.whl")
        Write-Host "[$r] downloading $wheelName"
        Get-Verified "$EngineBase/$wheelName" $wheel $files.$wheelName.sha256

        $target = Join-Path $buildDir $r
        New-Item -ItemType Directory -Force $target | Out-Null
        $zip = [System.IO.Compression.ZipFile]::OpenRead($wheel)
        try {
            $entry = $zip.GetEntry("cactus/$library")
            if (-not $entry) { throw "cactus/$library is missing from $wheelName" }
            [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $target $library), $true)
        }
        finally {
            $zip.Dispose()
        }
        Write-Host "[$r] $library -> $target"
    }

    if (-not $SkipModel) {
        $modelDir = Join-Path $RepoRoot 'models'
        New-Item -ItemType Directory -Force $modelDir | Out-Null
        Write-Host 'downloading needle3.cact'
        Get-Verified $ModelUrl (Join-Path $modelDir 'needle3.cact') $ModelSha256
        Write-Host "needle3.cact -> $modelDir"
    }
}
finally {
    Remove-Item -LiteralPath $Temp -Recurse -Force -ErrorAction SilentlyContinue
}
