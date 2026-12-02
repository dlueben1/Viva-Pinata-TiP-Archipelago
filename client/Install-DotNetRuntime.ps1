param(
    [Parameter(Mandatory = $true)]
    [string]$Destination
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"

$pin = Get-Content -LiteralPath (Join-Path $PSScriptRoot "dotnet-runtime.json") -Raw | ConvertFrom-Json
$version = $pin.version

function Test-Runtime([string]$Root) {
    $required = @(
        "dotnet.exe",
        "LICENSE.txt",
        "ThirdPartyNotices.txt",
        "host\fxr\$version\hostfxr.dll",
        "shared\Microsoft.NETCore.App\$version\coreclr.dll",
        "shared\Microsoft.NETCore.App\$version\System.Private.CoreLib.dll",
        "shared\Microsoft.NETCore.App\$version\Microsoft.NETCore.App.deps.json"
    )
    foreach ($f in $required) {
        if (-not (Test-Path -LiteralPath (Join-Path $Root $f) -PathType Leaf)) { return $false }
    }
    # Exactly the pinned version, nothing else.
    $fxr = @(Get-ChildItem -LiteralPath (Join-Path $Root "host\fxr") -Directory)
    $fx = @(Get-ChildItem -LiteralPath (Join-Path $Root "shared\Microsoft.NETCore.App") -Directory)
    return ($fxr.Count -eq 1 -and $fxr[0].Name -eq $version -and $fx.Count -eq 1 -and $fx[0].Name -eq $version)
}

if ((Test-Path -LiteralPath $Destination) -and (Test-Runtime $Destination)) {
    Write-Host "[VivaAP] Bundled .NET runtime $version already deployed."
    return
}

$cacheDir = Join-Path $PSScriptRoot ".runtime-cache"
New-Item -ItemType Directory -Path $cacheDir -Force | Out-Null
$zip = Join-Path $cacheDir "dotnet-runtime-$version-win-x64.zip"

function Test-Hash([string]$Path) {
    (Test-Path -LiteralPath $Path) -and
        ((Get-FileHash -LiteralPath $Path -Algorithm SHA512).Hash -ieq $pin.sha512)
}

if (-not (Test-Hash $zip)) {
    Write-Host "[VivaAP] Downloading .NET runtime $version"
    $tmp = "$zip.$([Guid]::NewGuid()).tmp"
    try {
        Invoke-WebRequest -Uri $pin.url -OutFile $tmp -UseBasicParsing
        if (-not (Test-Hash $tmp)) { throw "SHA512 mismatch for downloaded runtime $($pin.url)" }
        Move-Item -LiteralPath $tmp -Destination $zip -Force
    }
    finally {
        if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Force }
    }
}

if (Test-Path -LiteralPath $Destination) { Remove-Item -LiteralPath $Destination -Recurse -Force }
New-Item -ItemType Directory -Path $Destination -Force | Out-Null
Expand-Archive -LiteralPath $zip -DestinationPath $Destination -Force

if (-not (Test-Runtime $Destination)) {
    throw "Extracted .NET runtime at $Destination is incomplete or has an unexpected version."
}
Write-Host "[VivaAP] Bundled .NET runtime $version deployed to $Destination"
