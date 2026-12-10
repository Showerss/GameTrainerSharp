<#
.SYNOPSIS
    Provisions the MIT-licensed SameBoy libretro core into artifacts/emulators/sameboy/ with SHA-256 verification.
.DESCRIPTION
    Downloads the pinned sameboy_libretro binary for the current OS (Windows x64 or Linux x64) and
    SameBoy's MIT/Expat LICENSE into artifacts/emulators/sameboy/. Supports -CorePath for local
    core binaries and -ExpectedSha256 for overriding the pinned archive checksum.
#>
[CmdletBinding()]
param(
    [string]$CorePath,
    [string]$OutputDirectory,
    [string]$ExpectedSha256,
    [switch]$SkipHashCheck,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path $PSScriptRoot -Parent
if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path (Join-Path (Join-Path $repoRoot 'artifacts') 'emulators') 'sameboy'
}
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
[void][IO.Directory]::CreateDirectory($OutputDirectory)

$isWin = $env:OS -eq 'Windows_NT' -or ($IsWindows -eq $true)
if ($isWin) {
    $coreFileName = 'sameboy_libretro.dll'
    $defaultUrl = 'https://buildbot.libretro.com/nightly/windows/x86_64/latest/sameboy_libretro.dll.zip'
    $defaultArchiveSha256 = 'B97888AB51E48BD176F85DA24999E503F39EE792B30B759222E6F14B7BA21381'
}
else {
    $coreFileName = 'sameboy_libretro.so'
    $defaultUrl = 'https://buildbot.libretro.com/nightly/linux/x86_64/latest/sameboy_libretro.so.zip'
    $defaultArchiveSha256 = 'BA7EB63BCACDC9F02C887894806720C3DD4BB3AEF45D06035B28F8FDB738B9BE'
}

$licenseUrl = 'https://raw.githubusercontent.com/LIJI32/SameBoy/v1.0.5/LICENSE'
$targetCorePath = Join-Path $OutputDirectory $coreFileName
$targetLicensePath = Join-Path $OutputDirectory 'LICENSE'

function Get-NormalizedSha256([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToUpperInvariant()
}

if ($CorePath) {
    $resolvedLocal = [IO.Path]::GetFullPath($CorePath)
    if (-not (Test-Path -LiteralPath $resolvedLocal -PathType Leaf)) {
        throw "Local SameBoy core was not found at '$resolvedLocal'."
    }

    if ($ExpectedSha256 -and -not $SkipHashCheck) {
        $actual = Get-NormalizedSha256 $resolvedLocal
        if ($actual -ne $ExpectedSha256.ToUpperInvariant()) {
            throw "SHA-256 mismatch for '$resolvedLocal'. Expected $($ExpectedSha256.ToUpperInvariant()), got $actual."
        }
    }

    Copy-Item -LiteralPath $resolvedLocal -Destination $targetCorePath -Force
    Write-Host "Copied local SameBoy core to '$targetCorePath'."
}
elseif (-not $Force -and (Test-Path -LiteralPath $targetCorePath -PathType Leaf) -and (Test-Path -LiteralPath $targetLicensePath -PathType Leaf)) {
    Write-Host "SameBoy core already provisioned at '$targetCorePath' (SHA-256: $(Get-NormalizedSha256 $targetCorePath)). Pass -Force to re-download."
    exit 0
}
else {
    $expectedHash = if ($ExpectedSha256) { $ExpectedSha256.ToUpperInvariant() } else { $defaultArchiveSha256 }
    $archivePath = Join-Path $OutputDirectory "$coreFileName.zip"

    Write-Host "Downloading SameBoy libretro core from $defaultUrl ..."
    try {
        Invoke-WebRequest -Uri $defaultUrl -OutFile $archivePath -UseBasicParsing
        $actualHash = Get-NormalizedSha256 $archivePath

        if (-not $SkipHashCheck -and $actualHash -ne $expectedHash) {
            throw @"
SHA-256 mismatch for '$defaultUrl'.
  Expected: $expectedHash
  Actual:   $actualHash
If the libretro buildbot nightly updated, pass -ExpectedSha256 $actualHash (after verifying) or supply a local core via -CorePath.
"@
        }

        Expand-Archive -LiteralPath $archivePath -DestinationPath $OutputDirectory -Force
        if (-not (Test-Path -LiteralPath $targetCorePath -PathType Leaf)) {
            throw "Expected '$coreFileName' inside archive '$archivePath', but it was not found."
        }
    }
    finally {
        if (Test-Path -LiteralPath $archivePath -PathType Leaf) {
            Remove-Item -LiteralPath $archivePath -Force
        }
    }
}

if ($Force -or -not (Test-Path -LiteralPath $targetLicensePath -PathType Leaf)) {
    Write-Host "Downloading SameBoy MIT/Expat LICENSE from $licenseUrl ..."
    Invoke-WebRequest -Uri $licenseUrl -OutFile $targetLicensePath -UseBasicParsing
}

Write-Host "Provisioned SameBoy libretro core:"
Write-Host "  Core:    $targetCorePath"
Write-Host "  SHA-256: $(Get-NormalizedSha256 $targetCorePath)"
Write-Host "  License: $targetLicensePath"
