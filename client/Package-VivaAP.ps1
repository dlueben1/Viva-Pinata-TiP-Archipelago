
param(
    [Parameter(Mandatory = $true)]
    [string]$ModRoot
)

$ErrorActionPreference = "Stop"

# Resolve repository paths
$manifest = Join-Path $PSScriptRoot "VivaAP\mod.toml"
$dist = Join-Path $PSScriptRoot "..\dist"

# Read the version from mod.toml
$content = Get-Content -LiteralPath $manifest -Raw

if ($content -notmatch '(?m)^\s*version\s*=\s*"(\d+\.\d+\.\d+)"') {
    throw "Could not find a valid X.Y.Z version in mod.toml."
}

$version = $Matches[1]

# Verify that the deployed mod is complete
$requiredFiles = @(
    "mod.toml",
    "icon.png",
    "plugins\VivaAP.Bridge.dll",
    "managed\VivaAP.Client.dll",
    "managed\VivaAP.Client.deps.json",
    "managed\VivaAP.Client.runtimeconfig.json",
    "managed\nethost.dll"
)

$runtimeVersion = (Get-Content -LiteralPath (Join-Path $PSScriptRoot "dotnet-runtime.json") -Raw | ConvertFrom-Json).version
$requiredFiles += @(
    "managed\dotnet\dotnet.exe",
    "managed\dotnet\LICENSE.txt",
    "managed\dotnet\ThirdPartyNotices.txt",
    "managed\dotnet\host\fxr\$runtimeVersion\hostfxr.dll",
    "managed\dotnet\shared\Microsoft.NETCore.App\$runtimeVersion\coreclr.dll",
    "managed\dotnet\shared\Microsoft.NETCore.App\$runtimeVersion\clrjit.dll",
    "managed\dotnet\shared\Microsoft.NETCore.App\$runtimeVersion\hostpolicy.dll",
    "managed\dotnet\shared\Microsoft.NETCore.App\$runtimeVersion\System.Private.CoreLib.dll",
    "managed\dotnet\shared\Microsoft.NETCore.App\$runtimeVersion\Microsoft.NETCore.App.deps.json"
)

foreach ($file in $requiredFiles) {
    if (-not (Test-Path -LiteralPath (Join-Path $ModRoot $file) -PathType Leaf)) {
        throw "Missing required mod file: $file"
    }
}

# Prepare output directory
New-Item -ItemType Directory -Path $dist -Force | Out-Null

$zip = Join-Path $dist "viva-client-mod-$version.zip"
$tempZip = Join-Path $dist "$([Guid]::NewGuid()).tmp"

$ModRoot = (Get-Item -LiteralPath $ModRoot).FullName

# ZIP the entire VivaAP folder, including the folder itself
Add-Type -AssemblyName System.IO.Compression.FileSystem

try {
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $ModRoot,
        $tempZip,
        [System.IO.Compression.CompressionLevel]::Optimal,
        $true
    )

    Move-Item -LiteralPath $tempZip -Destination $zip -Force
}
finally {
    if (Test-Path -LiteralPath $tempZip) {
        Remove-Item -LiteralPath $tempZip -Force
    }
}

Write-Host "[VivaAP] Created release package: $zip"
