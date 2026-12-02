param(
    [Parameter(Mandatory = $true)]
    [string]$Destination,

    [string]$NethostDestination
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
        "shared\Microsoft.NETCore.App\$version\clrjit.dll",
        "shared\Microsoft.NETCore.App\$version\hostpolicy.dll",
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

# nethost.dll must come from the exact pinned host pack version, never a newer or older one.
if ($NethostDestination) {
    $source = $null
    $sourceName = $null
    $packName = "Microsoft.NETCore.App.Host.win-x64"
    $rel = "runtimes\win-x64\native\nethost.dll"
    $programFiles = @($env:ProgramW6432, $env:ProgramFiles) | Where-Object { $_ } | Select-Object -Unique
    $candidates = @()
    foreach ($pf in $programFiles) {
        $candidates += , @("installed SDK pack", (Join-Path $pf "dotnet\packs\$packName\$version\$rel"))
    }
    $nugetRoot = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE ".nuget\packages" }
    $candidates += , @("NuGet cache", (Join-Path $nugetRoot "$($packName.ToLowerInvariant())\$version\$rel"))
    foreach ($c in $candidates) {
        if (Test-Path -LiteralPath $c[1] -PathType Leaf) { $sourceName = $c[0]; $source = $c[1]; break }
    }

    if (-not $source) {
        $nupkgUrl = "https://api.nuget.org/v3-flatcontainer/$($packName.ToLowerInvariant())/$version/$($packName.ToLowerInvariant()).$version.nupkg"
        $nupkg = Join-Path (Join-Path $PSScriptRoot ".runtime-cache") "$packName.$version.nupkg"
        New-Item -ItemType Directory -Path (Split-Path $nupkg) -Force | Out-Null
        try {
            if (-not (Test-Path -LiteralPath $nupkg)) {
                Write-Host "[VivaAP] Downloading host pack $packName $version from NuGet"
                Invoke-WebRequest -Uri $nupkgUrl -OutFile "$nupkg.tmp" -UseBasicParsing
                Move-Item -LiteralPath "$nupkg.tmp" -Destination $nupkg -Force
            }
            Add-Type -AssemblyName System.IO.Compression.FileSystem
            $archive = [System.IO.Compression.ZipFile]::OpenRead($nupkg)
            try {
                $entry = $archive.GetEntry("runtimes/win-x64/native/nethost.dll")
                if (-not $entry) { throw "nethost.dll not found inside $nupkg" }
                $extracted = Join-Path (Split-Path $nupkg) "nethost-$version.dll"
                [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $extracted, $true)
            }
            finally { $archive.Dispose() }
            $source = $extracted
            $sourceName = "NuGet $nupkgUrl"
        }
        catch {
            if (Test-Path -LiteralPath "$nupkg.tmp") { Remove-Item -LiteralPath "$nupkg.tmp" -Force }
            throw "Could not obtain nethost.dll from host pack $packName $version. Install the .NET 10 SDK that ships it, or allow access to api.nuget.org and rebuild. Details: $($_.Exception.Message)"
        }
    }

    New-Item -ItemType Directory -Path (Split-Path $NethostDestination) -Force | Out-Null
    Copy-Item -LiteralPath $source -Destination $NethostDestination -Force
    $fileVersion = (Get-Item -LiteralPath $NethostDestination).VersionInfo.ProductVersion
    Write-Host "[VivaAP] nethost.dll host pack $version (file version $fileVersion) from $sourceName ($source)"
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
