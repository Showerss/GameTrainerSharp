[CmdletBinding()]
param(
    [string]$Version = '1.0.0-rc.1',
    [string]$PublishedDirectory,
    [string]$DemoDirectory,
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
if ($Version.Length -gt 100 -or $Version -cnotmatch '\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?\z') {
    throw "Invalid Version '$Version': use a safe semantic version, for example 1.0.0-rc.1."
}
if ($Matches[4]) {
    foreach ($identifier in $Matches[4].Split('.')) {
        if ($identifier -match '^0[0-9]+$') { throw "Invalid Version '$Version': numeric prerelease identifiers cannot have leading zeroes." }
    }
}
function Full-Directory([string]$path) {
    $full = [IO.Path]::GetFullPath($path)
    if ($full.TrimEnd('\') -eq [IO.Path]::GetPathRoot($full).TrimEnd('\')) {
        throw "Unsafe directory '$path': use a bounded directory, not a filesystem root."
    }
    return $full.TrimEnd('\')
}
if (-not $PublishedDirectory) { $PublishedDirectory = Join-Path $repo 'artifacts\publish' }
if (-not $DemoDirectory) { $DemoDirectory = Join-Path $repo 'artifacts' }
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $repo 'artifacts\releases' }
$PublishedDirectory = Full-Directory $PublishedDirectory
$DemoDirectory = Full-Directory $DemoDirectory
$OutputDirectory = Full-Directory $OutputDirectory
$identity = "GameTrainerSharp-$Version-win-x64"
$package = Join-Path $OutputDirectory $identity
$zipPath = "$package.zip"
$utf8 = New-Object System.Text.UTF8Encoding($false)

function Write-NewText([string]$path, [string]$text) {
    $stream = New-Object IO.FileStream($path, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try {
        $bytes = $utf8.GetBytes($text)
        $stream.Write($bytes, 0, $bytes.Length)
    } finally { $stream.Dispose() }
}
function Write-NewJson([string]$path, $value) {
    Write-NewText $path ($value | ConvertTo-Json -Depth 100)
}
function Copy-Published([string]$source, [string]$destination) {
    [void][IO.Directory]::CreateDirectory($destination)
    foreach ($item in Get-ChildItem -LiteralPath $source -Force | Sort-Object Name) {
        if ($item.PSIsContainer) {
            if ($item.Name -notin @('obj', 'bin', 'src', 'tests', '.git', '.vs')) {
                Copy-Published $item.FullName (Join-Path $destination $item.Name)
            }
        } elseif ($item.Extension -notin @('.cs', '.csproj', '.sln', '.slnx', '.pdb')) {
            [IO.File]::Copy($item.FullName, (Join-Path $destination $item.Name), $false)
        }
    }
}
function Require([bool]$condition, [string]$message) {
    if (-not $condition) { throw "Invalid candidate input: $message" }
}
function Require-File([string]$path) {
    Check-Path $path
    Require (Test-Path -LiteralPath $path -PathType Leaf) "missing file '$path'."
    Require ((Get-Item -LiteralPath $path).Length -gt 0) "empty file '$path'."
}
function Within([string]$path, [string]$root) {
    return $path.Equals($root, [StringComparison]::OrdinalIgnoreCase) -or
        $path.StartsWith($root.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)
}
function Check-Path([string]$path) {
    $current = $path
    while ($current) {
        if (Test-Path -LiteralPath $current) {
            Require (((Get-Item -LiteralPath $current -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0) "reparse points are not allowed: '$current'."
        }
        $current = Split-Path $current -Parent
    }
}
function Check-Tree([string]$path) {
    Check-Path $path
    foreach ($child in Get-ChildItem -LiteralPath $path -Force) {
        Require (($child.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0) "reparse points are not allowed: '$($child.FullName)'."
        if ($child.PSIsContainer) { Check-Tree $child.FullName }
    }
}
function Read-Json([string]$path) {
    Require-File $path
    try { return [IO.File]::ReadAllText($path) | ConvertFrom-Json }
    catch { throw "Invalid JSON '$path': $($_.Exception.Message)" }
}
function Number($value, [string]$label) {
    Require ($null -ne $value -and $value -is [ValueType] -and $value -isnot [bool]) "$label must be a number."
    try { $number = [double]$value } catch { throw "Invalid candidate input: $label must be numeric." }
    Require (-not [double]::IsNaN($number) -and -not [double]::IsInfinity($number)) "$label must be finite."
    return $number
}
function Finite-Tree($value) {
    if ($null -eq $value) { return }
    if ($value -is [string]) {
        Require ($value -notmatch '^(NaN|[-+]?Infinity)$') 'non-finite JSON value.'
    } elseif ($value -is [double] -or $value -is [single] -or $value -is [decimal]) {
        [void](Number $value 'JSON value')
    } elseif ($value -is [System.Management.Automation.PSCustomObject]) {
        foreach ($property in $value.PSObject.Properties) { Finite-Tree $property.Value }
    } elseif ($value -is [array]) {
        foreach ($item in $value) { Finite-Tree $item }
    }
}
function Require-Relocatable($value) {
    if ($value -is [string]) {
        Require (-not [IO.Path]::IsPathRooted($value) -and $value -notmatch '\b[A-Za-z]:[\\/]|\\\\[^\\]') 'copied metadata contains an absolute developer/host path.'
    } elseif ($value -is [System.Management.Automation.PSCustomObject]) {
        foreach ($property in $value.PSObject.Properties) { Require-Relocatable $property.Value }
    } elseif ($value -is [array]) {
        foreach ($item in $value) { Require-Relocatable $item }
    }
}
function Validate-Evaluation($evaluation, [string]$label) {
    Require ((Number $evaluation.episodes "$label episodes") -eq 240) "$label must contain 240 episodes."
    $wins = Number $evaluation.wins "$label wins"
    $truncations = Number $evaluation.truncations "$label truncations"
    Require ($wins -eq [math]::Floor($wins) -and $wins -ge 0 -and $wins -le 240 -and
        $truncations -eq 240 - $wins) "$label outcomes are incomplete."
    $steps = Number $evaluation.totalSteps "$label steps"
    $minimumSteps = 25 * $truncations + $wins
    $maximumSteps = 25 * ($truncations + $wins)
    Require ($steps -eq [math]::Floor($steps) -and $steps -ge $minimumSteps -and
        $steps -le $maximumSteps) "$label steps are inconsistent with outcomes; expected $minimumSteps-$maximumSteps."
    [void](Number $evaluation.meanReward "$label mean reward")
    $rate = Number $evaluation.goalRate "$label goal rate"
    Require ([math]::Abs($rate - $wins / 240) -lt 0.000001) "$label goal rate disagrees with wins."
    Require (@($evaluation.starts).Count -eq 24) "$label must cover 24 non-goal starts."
    $seen = @{}
    $startWins = 0
    foreach ($start in $evaluation.starts) {
        $row = Number $start.row "$label start row"
        $col = Number $start.col "$label start column"
        $key = "$row,$col"
        Require ($row -eq [math]::Floor($row) -and $col -eq [math]::Floor($col) -and
            $row -ge 0 -and $row -le 4 -and $col -ge 0 -and $col -le 4 -and
            $key -ne '2,2' -and -not $seen.ContainsKey($key)) "$label has duplicate or invalid starts."
        $seen[$key] = $true
        Require ((Number $start.episodes "$label start episodes") -eq 10) "$label must evaluate each start ten times."
        $w = Number $start.wins "$label start wins"
        Require ($w -eq [math]::Floor($w) -and $w -ge 0 -and $w -le 10) "$label start wins are invalid."
        $startWins += $w
    }
    Require ($startWins -eq $wins) "$label per-start wins disagree with total."
}
function Public-Url([string]$value) {
    $uri = $null
    if ([Uri]::TryCreate($value, [UriKind]::Absolute, [ref]$uri) -and $uri.Scheme -in @('https', 'http')) {
        return $value
    }
    return $null
}
function Read-CuratedNotices([switch]$Supplement) {
    $root = Join-Path $repo 'licenses'
    $metadataFile = if ($Supplement) { 'native-supplements.json' } else { 'curated-notices.json' }
    $data = Read-Json (Join-Path $root $metadataFile)
    Require ($data.schemaVersion -eq 1 -and $data.notices -is [array] -and
        $data.notices.Count -gt 0) 'unsupported or empty curated notice metadata.'
    $mapped = @{}
    $identities = @{}
    foreach ($notice in $data.notices) {
        Require ($notice.file -is [string] -and $notice.file -cmatch '\A[A-Za-z0-9][A-Za-z0-9_.-]*[A-Za-z0-9]\z' -and
            $notice.file -notmatch '^(?i:CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(?:\.|$)') 'unsafe curated notice path.'
        $source = [IO.Path]::GetFullPath((Join-Path $root $notice.file))
        Require (Within $source $root) 'unsafe curated notice path.'
        Require-File $source
        if ($Supplement) {
            Require ($notice.artifactKind -cin @('notice', 'source-archive', 'license-text')) 'unknown native supplement kind.'
        }
        if ($Supplement -and $notice.artifactKind -ceq 'source-archive') {
            Require ((Get-Item -LiteralPath $source).Length -gt 0) 'empty native source archive.'
        } else {
            Require (-not [string]::IsNullOrWhiteSpace([IO.File]::ReadAllText($source))) 'empty curated notice text.'
        }
        Require ($notice.sha256 -is [string] -and $notice.sha256 -cmatch '\A[0-9a-f]{64}\z' -and
            (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash.ToLowerInvariant() -ceq $notice.sha256) 'curated notice SHA-256 mismatch.'
        if ($Supplement -and $notice.artifactKind -ceq 'license-text') {
            Require ($null -eq $notice.sourceCommit -and $notice.sourceRepository -ceq 'https://www.mozilla.org' -and
                $notice.sourceUrl -ceq 'https://www.mozilla.org/media/MPL/1.1/index.0c5913925d40.txt') 'native license text requires the pinned authoritative MPL URL.'
        } else {
            Require ($notice.sourceCommit -is [string] -and $notice.sourceCommit -cmatch '\A[0-9a-f]{40}\z') 'curated notice requires an immutable source commit.'
            if ($Supplement -and $notice.sourceRepository -ceq 'https://skia.googlesource.com/libgifcodec') {
                $expectedUrl = if ($notice.artifactKind -ceq 'source-archive') {
                    "$($notice.sourceRepository)/+archive/$($notice.sourceCommit).tar.gz"
                } else { "$($notice.sourceRepository)/+/$($notice.sourceCommit)/LICENSE.md?format=TEXT" }
                Require ($notice.sourceUrl -ceq $expectedUrl) 'native codec source URL is not pinned to its repository commit.'
            } else {
                Require ($notice.sourceRepository -is [string] -and
                    $notice.sourceRepository -cmatch '\Ahttps://github\.com/([A-Za-z0-9_.-]+)/([A-Za-z0-9_.-]+?)(?:\.git|/)?\z') 'unsafe curated source repository.'
                $owner = $Matches[1]
                $repository = $Matches[2]
                $prefix = "https://raw.githubusercontent.com/$owner/$repository/$($notice.sourceCommit)/"
                Require ($notice.sourceUrl -is [string] -and $notice.sourceUrl.StartsWith($prefix, [StringComparison]::Ordinal) -and
                    $notice.sourceUrl.Substring($prefix.Length) -cmatch '\A[A-Za-z0-9][A-Za-z0-9_.-]*\z') 'curated notice source URL is not pinned to its repository commit.'
                Require (-not $Supplement -or $notice.artifactKind -ceq 'notice') 'unsupported native source archive supplier.'
            }
        }
        Require ($notice.evidence -is [string] -and -not [string]::IsNullOrWhiteSpace($notice.evidence)) 'curated notice mapping evidence missing.'
        Require ($notice.packages -is [array] -and $notice.packages.Count -gt 0) 'curated notice exact package mappings missing.'
        foreach ($mapping in $notice.packages) {
            Require ($mapping.id -is [string] -and $mapping.id -cmatch '\A[A-Za-z0-9][A-Za-z0-9_.-]*[A-Za-z0-9]\z' -and
                $mapping.id -notmatch '^(?i:CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(?:\.|$)' -and
                $mapping.version -is [string] -and $mapping.version -cmatch '\A[0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?(?:-[A-Za-z0-9]+(?:[.-][A-Za-z0-9]+)*)?\z') 'unsafe or non-exact curated package identity/version.'
            $key = "$($mapping.id)/$($mapping.version)"
            $identity = if ($Supplement) { "$key/$($notice.file)" } else { $key }
            Require (-not $identities.ContainsKey($identity)) 'duplicate curated package identity/version.'
            $identities[$identity] = $true
            if ($Supplement) {
                if (-not $mapped.ContainsKey($key)) { $mapped[$key] = @() }
                $mapped[$key] += @{ source = $source; notice = $notice }
            }
            else { $mapped[$key] = @{ source = $source; notice = $notice } }
        }
    }
    if ($Supplement) {
        Require ($data.legalClearance -ceq 'pending' -and -not [string]::IsNullOrWhiteSpace($data.scope) -and
            -not [string]::IsNullOrWhiteSpace($data.binaryEvidenceScope)) 'native supplement review must remain pending with provenance scope.'
        Require ($data.reviewItems -is [array] -and $data.reviewItems.Count -eq 3) 'native supplier review items missing.'
        foreach ($id in @('skia-gif-final-build', 'pytorch-windows-build-lock', 'angle-source-package-version')) {
            $items = @($data.reviewItems | Where-Object id -CEQ $id)
            Require ($items.Count -eq 1 -and $items[0].status -ceq 'pending' -and
                -not [string]::IsNullOrWhiteSpace($items[0].requiredEvidence)) 'native supplier evidence gate must remain pending.'
        }
        Require ($data.packageEvidence -is [array] -and $data.packageEvidence.Count -gt 0) 'native binary provenance missing.'
        foreach ($entry in $data.packageEvidence) {
            Require ($entry.id -cmatch '\A[A-Za-z0-9][A-Za-z0-9_.-]*[A-Za-z0-9]\z' -and
                $entry.version -cmatch '\A[0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?\z' -and
                $entry.application -cin @('gui', 'runner')) 'unsafe native package provenance.'
            Require ($entry.binaries -is [array] -and $entry.binaries.Count -gt 0) 'native binary hashes missing.'
            foreach ($binary in $entry.binaries) {
                Require ($binary.file -cmatch '\A[A-Za-z0-9][A-Za-z0-9_.-]*\.dll\z' -and
                    $binary.packageAsset -ceq "runtimes\win-x64\native\$($binary.file)" -and
                    $binary.sha256 -cmatch '\A[0-9a-f]{64}\z') 'unsafe native binary path/hash.'
            }
            Require (@($entry.sourcePins.PSObject.Properties).Count -gt 0) 'native source pins missing.'
            foreach ($pin in $entry.sourcePins.PSObject.Properties) {
                Require ($pin.Value -cmatch '\A[0-9a-f]{40}\z') 'native release-source pin must be immutable.'
            }
        }
        return @{ mapped = $mapped; metadata = $data }
    }
    return $mapped
}
function Collect-Dependencies {
    $curated = Read-CuratedNotices
    $native = Read-CuratedNotices -Supplement
    $inventory = @{}
    $materials = New-Object 'System.Collections.Generic.List[object]'
    $gaps = New-Object 'System.Collections.Generic.List[string]'
    $supplements = New-Object 'System.Collections.Generic.List[object]'
    $binaryEvidence = New-Object 'System.Collections.Generic.List[object]'
    foreach ($app in @('Gui', 'Runner')) {
        $assetPath = Join-Path $repo "src\GameTrainer.$app\obj\project.assets.json"
        if (-not (Test-Path -LiteralPath $assetPath -PathType Leaf)) {
            $gaps.Add("GameTrainer.$app local assets missing; dependency inventory incomplete.")
            $assets = [pscustomobject]@{ libraries = [pscustomobject]@{}; packageFolders = [pscustomobject]@{}
                project = [pscustomobject]@{ frameworks = [pscustomobject]@{} } }
        } else {
            $assets = Read-Json $assetPath
        }
        $libraries = @($assets.libraries.PSObject.Properties | ForEach-Object {
            [pscustomobject]@{ Name = $_.Name; Value = $_.Value
                evidence = 'existing local project.assets.json; may include build/platform-only dependencies' }
        })
        $runtimeConfigPath = "$PublishedDirectory\$($app.ToLowerInvariant())\GameTrainer.$app.runtimeconfig.json"
        $frameworks = @()
        if (Test-Path -LiteralPath $runtimeConfigPath -PathType Leaf) {
            $runtimeConfig = Read-Json $runtimeConfigPath
            $frameworks = @($runtimeConfig.runtimeOptions.includedFrameworks |
                Where-Object name -EQ 'Microsoft.NETCore.App')
        }
        Require ($frameworks.Count -le 1) "GameTrainer.$app declares duplicate included .NET runtimes."
        if ($frameworks.Count -eq 1) {
            $runtimeVersion = $frameworks[0].version
            Require ($runtimeVersion -is [string] -and $runtimeVersion -match '\A[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?\z') "GameTrainer.$app declares an unsafe .NET runtime version."
            $runtimeId = 'Microsoft.NETCore.App.Runtime.win-x64'
            $downloads = @($assets.project.frameworks.PSObject.Properties.Value.downloadDependencies |
                Where-Object { $_.name -eq $runtimeId -and
                    ($_.version -eq $runtimeVersion -or $_.version -match ('^\[' + [regex]::Escape($runtimeVersion) +
                        ',\s*' + [regex]::Escape($runtimeVersion) + '\]$')) })
            $evidence = 'published runtimeconfig includedFrameworks; matching local assets downloadDependencies'
            if ($downloads.Count -eq 0) {
                $evidence = 'published runtimeconfig includedFrameworks; no matching local assets downloadDependencies'
                $gaps.Add("GameTrainer.$app runtime $runtimeId/$runtimeVersion is not matched by local downloadDependencies; reconcile actual shipped runtime.")
            }
            $runtimeKey = "$runtimeId/$runtimeVersion"
            $libraries = @($libraries | Where-Object Name -NE $runtimeKey)
            $libraries += [pscustomobject]@{
                Name = $runtimeKey; evidence = $evidence
                Value = [pscustomobject]@{
                    type = 'package'; path = "$($runtimeId.ToLowerInvariant())/$runtimeVersion"
                    files = @("$($runtimeId.ToLowerInvariant()).nuspec", 'LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT')
                }
            }
        } else {
            $gaps.Add("GameTrainer.$app has no published includedFrameworks .NET identity; self-contained runtime attribution remains unestablished.")
        }
        foreach ($library in $libraries | Sort-Object Name) {
            if ($library.Value.type -ne 'package') { continue }
            $parts = $library.Name.Split('/')
            Require ($parts.Count -eq 2 -and $parts[0] -match '^[A-Za-z0-9_.-]+$' -and
                $parts[1] -match '^[A-Za-z0-9_.+-]+$') 'unsafe dependency identity in local assets.'
            if ($inventory.ContainsKey($library.Name)) {
                $inventory[$library.Name].applications += "GameTrainer.$app"
                continue
            }
            $entry = [ordered]@{
                id = $parts[0]; version = $parts[1]; applications = @("GameTrainer.$app")
                evidence = $library.evidence
                licenseExpression = $null; licenseUrl = $null; licenseFile = $null
                materialFiles = @(); materialProvenance = @(); noticeStatus = 'missing; pending review'
                reviewStatus = 'pending legal review'
            }
            $inventory[$library.Name] = $entry
            $packageRoot = $null
            foreach ($folder in $assets.packageFolders.PSObject.Properties.Name) {
                $candidate = [IO.Path]::GetFullPath((Join-Path $folder $library.Value.path))
                Require (Within $candidate $folder.TrimEnd('\')) 'unsafe local dependency path.'
                if (Test-Path -LiteralPath $candidate -PathType Container) { $packageRoot = $candidate; break }
            }
            if (-not $packageRoot) {
                $gaps.Add("$($library.Name): local package missing; local license metadata unavailable.")
                continue
            }
            Check-Path $packageRoot
            $nuspec = @($library.Value.files | Where-Object { $_ -like '*.nuspec' } | Select-Object -First 1)
            if ($nuspec.Count -gt 0) {
                $metadataPath = [IO.Path]::GetFullPath((Join-Path $packageRoot $nuspec[0]))
                Require (Within $metadataPath $packageRoot) 'unsafe nuspec path.'
                if (Test-Path -LiteralPath $metadataPath -PathType Leaf) {
                    Check-Path $metadataPath
                    $settings = New-Object Xml.XmlReaderSettings
                    $settings.DtdProcessing = [Xml.DtdProcessing]::Prohibit
                    $settings.XmlResolver = $null
                    $reader = [Xml.XmlReader]::Create($metadataPath, $settings)
                    try {
                        $xml = New-Object Xml.XmlDocument
                        $xml.XmlResolver = $null
                        $xml.Load($reader)
                    } finally { $reader.Dispose() }
                    $license = $xml.SelectSingleNode("/*[local-name()='package']/*[local-name()='metadata']/*[local-name()='license']")
                    $url = $xml.SelectSingleNode("/*[local-name()='package']/*[local-name()='metadata']/*[local-name()='licenseUrl']")
                    if ($null -ne $url) { $entry.licenseUrl = Public-Url $url.InnerText }
                    if ($null -ne $license) {
                        if ($license.GetAttribute('type') -eq 'expression') { $entry.licenseExpression = $license.InnerText }
                        elseif ($license.GetAttribute('type') -eq 'file') { $entry.licenseFile = $license.InnerText }
                    }
                }
            }
            $licenseFiles = @($library.Value.files | Where-Object {
                [IO.Path]::GetFileName($_) -match '(?i)(license|licence|notice|copying|copyright)' -or $_ -eq $entry.licenseFile
            } | Sort-Object -Unique)
            if ($entry.licenseFile -and $entry.licenseFile -notin $licenseFiles) { $licenseFiles += $entry.licenseFile }
            foreach ($relative in $licenseFiles) {
                $source = [IO.Path]::GetFullPath((Join-Path $packageRoot $relative))
                Require (Within $source $packageRoot) 'unsafe dependency license path.'
                if (-not (Test-Path -LiteralPath $source -PathType Leaf)) {
                    $gaps.Add("$($library.Name): listed license/notice '$relative' is missing locally.")
                    continue
                }
                Check-Path $source
                $destination = "third-party\$($parts[0])\$($parts[1])\$($relative.Replace('/', '\'))"
                $entry.materialFiles += $destination
                $materials.Add(@{ source = $source; destination = $destination })
            }
            if (-not $entry.licenseExpression -and -not $entry.licenseUrl -and -not $entry.licenseFile) {
                $gaps.Add("$($library.Name): unknown public license metadata.")
            }
        }
    }
    foreach ($app in @('gui', 'runner')) {
        foreach ($deps in Get-ChildItem -LiteralPath "$PublishedDirectory\$app" -Filter '*.deps.json' -File) {
            $metadata = Read-Json $deps.FullName
            foreach ($library in $metadata.libraries.PSObject.Properties) {
                if ($library.Value.type -ne 'package' -or $inventory.ContainsKey($library.Name)) { continue }
                $parts = $library.Name.Split('/')
                Require ($parts.Count -eq 2 -and $parts[0] -match '^[A-Za-z0-9_.-]+$' -and
                    $parts[1] -match '^[A-Za-z0-9_.+-]+$') 'unsafe published dependency identity.'
                $inventory[$library.Name] = [ordered]@{
                    id = $parts[0]; version = $parts[1]; applications = @($app)
                    evidence = 'published .deps.json only'; licenseExpression = $null; licenseUrl = $null
                    licenseFile = $null; materialFiles = @(); materialProvenance = @()
                    noticeStatus = 'missing; pending review'; reviewStatus = 'unknown license; pending legal review'
                }
                $gaps.Add("$($library.Name): published dependency has no matching local license metadata.")
            }
        }
    }
    foreach ($key in $inventory.Keys) {
        $entry = $inventory[$key]
        $entry.supplementFiles = @()
        $entry.supplementProvenance = @()
        if ($entry.materialFiles.Count -eq 0 -and $curated.ContainsKey($key) -and
            @($curated[$key].notice.packages | Where-Object {
                $_.id -eq $entry.id -and $_.version -ceq $entry.version
            }).Count -eq 1) {
            $fallback = $curated[$key]
            $notice = $fallback.notice
            $destination = "third-party\$($entry.id)\$($entry.version)\curated\$($notice.file)"
            $entry.materialFiles += $destination
            $entry.materialProvenance += [ordered]@{
                materialPath = $destination; origin = 'curated-upstream'
                packageId = $entry.id; packageVersion = $entry.version
                sourceUrl = $notice.sourceUrl; sourceRepository = $notice.sourceRepository
                sourceCommit = $notice.sourceCommit; sha256 = $notice.sha256; evidence = $notice.evidence
            }
            $materials.Add(@{ source = $fallback.source; destination = $destination })
        }
        if ($native.mapped.ContainsKey($key)) {
            foreach ($supplement in $native.mapped[$key]) {
                $notice = $supplement.notice
                if (@($notice.packages | Where-Object {
                    $_.id -eq $entry.id -and $_.version -ceq $entry.version
                }).Count -ne 1) { continue }
                $destination = "third-party\$($entry.id)\$($entry.version)\supplements\$($notice.file)"
                $provenance = [ordered]@{
                    materialPath = $destination; origin = 'release-source-supplement'
                    artifactKind = $notice.artifactKind; packageId = $entry.id; packageVersion = $entry.version
                    sourceUrl = $notice.sourceUrl; sourceRepository = $notice.sourceRepository
                    sourceCommit = $notice.sourceCommit; sha256 = $notice.sha256; evidence = $notice.evidence
                    correspondingSourceStatus = 'unverified; supplier build evidence pending'
                }
                $entry.supplementFiles += $destination
                $entry.supplementProvenance += $provenance
                if ($notice.artifactKind -ne 'source-archive') { $entry.materialFiles += $destination }
                $supplements.Add($provenance)
                $materials.Add(@{ source = $supplement.source; destination = $destination })
            }
        }
        if (@($native.metadata.packageEvidence | Where-Object id -EQ $entry.id).Count -gt 0 -and
            @($native.metadata.packageEvidence | Where-Object { $_.id -eq $entry.id -and $_.version -ceq $entry.version }).Count -eq 0) {
            $gaps.Add("${key}: no exact native release-source supplement/provenance mapping; supplier evidence pending.")
        }
        if ($entry.materialFiles.Count -gt 0) {
            $entry.noticeStatus = 'available; not legal approval'
        } else {
            $gaps.Add("${key}: no local license/notice text or exact curated fallback; expression/URL alone is not clearance.")
        }
    }
    foreach ($known in $native.metadata.packageEvidence) {
        if (-not $inventory.ContainsKey("$($known.id)/$($known.version)") -or
            $inventory["$($known.id)/$($known.version)"].version -cne $known.version) { continue }
        $observations = @()
        foreach ($binary in $known.binaries) {
            $path = Join-Path "$PublishedDirectory\$($known.application)" $binary.file
            $actualHash = $null
            $status = 'missing from supplied publish; package match unverified'
            if (Test-Path -LiteralPath $path -PathType Leaf) {
                Check-Path $path
                $actualHash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
                $status = if ($actualHash -ceq $binary.sha256) { 'matches recorded NuGet asset hash; package provenance only' }
                    else { 'hash mismatch; package provenance unverified' }
            }
            if ($actualHash -cne $binary.sha256) { $gaps.Add("$($known.application)\$($binary.file): $status; supplier evidence pending.") }
            $observations += [ordered]@{
                file = "$($known.application)\$($binary.file)"; packageAsset = $binary.packageAsset
                recordedPackageSha256 = $binary.sha256; suppliedPublishSha256 = $actualHash; status = $status
            }
        }
        $binaryEvidence.Add([ordered]@{
            packageId = $known.id; packageVersion = $known.version; sourcePins = $known.sourcePins
            sourceDeclaredPackageVersion = $known.sourceDeclaredPackageVersion
            supplierPackagingUrl = $known.supplierPackagingUrl
            supplierBinaryArchiveUrl = $known.supplierBinaryArchiveUrl
            supplierRecordedArchiveSha256 = $known.supplierRecordedArchiveSha256
            binaries = $observations; correspondingSourceStatus = 'unverified; supplier build evidence pending'
        })
    }
    foreach ($item in $native.metadata.reviewItems) { $gaps.Add("Native review $($item.id): pending. $($item.requiredEvidence)") }
    $gaps.Add('Collected .NET runtime license/notice material and native Torch/Skia transitive notices still require shipped-runtime reconciliation and legal review; collection is not clearance.')
    return @{
        document = [ordered]@{
            scope = 'Local application/dependency metadata inventory, not a shipped-runtime audit or legal clearance.'
            legalClearance = 'pending'; packages = @($inventory.Keys | Sort-Object | ForEach-Object { $inventory[$_] })
            gaps = $gaps.ToArray()
        }
        nativeReview = [ordered]@{
            schemaVersion = 1; legalClearance = 'pending'; scope = $native.metadata.scope
            binaryEvidenceScope = $native.metadata.binaryEvidenceScope
            supplements = $supplements.ToArray(); packageEvidence = $binaryEvidence.ToArray()
            reviewItems = $native.metadata.reviewItems
        }
        materials = $materials.ToArray()
    }
}
foreach ($path in @($PublishedDirectory, $DemoDirectory, $OutputDirectory)) { Check-Path $path }
Require (-not (Within $DemoDirectory $OutputDirectory) -and -not (Within $PublishedDirectory $OutputDirectory)) 'output directory must not equal or contain an input directory.'
foreach ($protected in @("$PublishedDirectory\gui", "$PublishedDirectory\runner", "$DemoDirectory\runs", "$DemoDirectory\benchmarks")) {
    Require (-not (Within $OutputDirectory $protected)) "output directory overlaps protected input '$protected'."
}
foreach ($inputRoot in @($PublishedDirectory, $DemoDirectory)) {
    Require (-not (Within $inputRoot $package)) 'constructed package directory would contain an input.'
}
foreach ($path in @($package, $zipPath, "$zipPath.sha256", "$package.manifest.json")) {
    if (Test-Path -LiteralPath $path) { throw "Output identity is occupied: '$path'. Choose a new Version or OutputDirectory; nothing was overwritten." }
}
Require-File "$PublishedDirectory\gui\GameTrainer.Gui.exe"
Require-File "$PublishedDirectory\runner\GameTrainer.Runner.exe"
Check-Tree "$PublishedDirectory\gui"
Check-Tree "$PublishedDirectory\runner"
$catalog = Read-Json "$DemoDirectory\catalog.json"
$report = Read-Json "$DemoDirectory\benchmarks\v1.0\report.json"
Require-File "$DemoDirectory\benchmarks\v1.0\playback.html"
$html = [IO.File]::ReadAllText("$DemoDirectory\benchmarks\v1.0\playback.html")
$replayMatch = [regex]::Match($html, '(?s)<script id="replay-data" type="application/json">(.*?)</script>')
Require ($replayMatch.Success -and [regex]::Matches($html, '<script id="replay-data"').Count -eq 1) 'playback must contain one embedded replay JSON block.'
try { $replay = $replayMatch.Groups[1].Value | ConvertFrom-Json }
catch { throw "Invalid playback JSON: $($_.Exception.Message)" }
$replay = @($replay)
Finite-Tree $report
Finite-Tree $catalog
Finite-Tree $replay
Require ($report.version -ceq 'v1.0' -and $report.gameId -ceq 'gridworld-random' -and
    $report.status -ceq 'Passed' -and $report.passed -is [bool] -and $report.passed -and
    -not $report.failure -and $report.runtime -is [string] -and $report.runtime.Length -gt 0) 'report is not a complete passing qualified v1.0 GridWorld report.'
Require ((Number $report.requiredSeeds 'required seeds') -eq 5 -and @($report.runs).Count -eq 5) 'report must contain exactly five seeds.'
Require ((Number $report.targetGoalRate 'target goal rate') -eq 0.95 -and
    (Number $report.evaluationEpisodesPerSeed 'evaluation episodes per seed') -eq 240 -and
    (Number $report.config.totalEpisodes 'training episodes') -eq 2000 -and
    (Number $report.cpuThreads 'CPU threads') -eq 1) 'report does not match qualified v1.0 configuration.'
foreach ($field in @('batchEpisodes', 'updateEpochs', 'learningRate', 'gamma', 'clipEpsilon',
        'valueLossCoeff', 'entropyCoeff', 'initialDistillationWeight', 'distillationWarmupEpisodes')) {
    $value = Number $report.config.$field "configuration $field"
    Require ($value -ge 0) "configuration $field cannot be negative."
}
Require ($report.config.batchEpisodes -gt 0 -and $report.config.updateEpochs -gt 0 -and
    $report.config.learningRate -gt 0 -and $report.config.gamma -le 1 -and
    $report.config.clipEpsilon -gt 0 -and $report.config.clipEpsilon -le 1) 'invalid training configuration.'
$games = @($catalog.games | Where-Object gameId -CEQ 'gridworld-random')
Require ($games.Count -eq 1) 'catalog must contain exactly one gridworld-random game.'
$game = $games[0]
$seenSeeds = @{}
$rates = 0.0
$randomRates = 0.0
foreach ($run in $report.runs) {
    $seed = Number $run.seed 'training seed'
    Require ($seed -eq [math]::Floor($seed) -and $seed -ge 1 -and $seed -le 5 -and
        -not $seenSeeds.ContainsKey("$seed")) 'duplicate, missing, or invalid seed.'
    $seenSeeds["$seed"] = $true
    $modelVersion = "v1.0-seed-$seed"
    Require ($run.version -ceq $modelVersion) "seed $seed does not match model version."
    foreach ($pair in @(@('environmentSeed', 100), @('actionSeed', 200), @('evaluationSeed', 1000),
            @('evaluationActionSeed', 3000), @('baselineActionSeed', 5000))) {
        Require ((Number $run.($pair[0]) $pair[0]) -eq ($pair[1] + $seed)) "seed $seed has inconsistent $($pair[0])."
    }
    Require ((Number $run.trainingSeconds 'training seconds') -ge 0 -and
        (Number $run.evaluationSeconds 'evaluation seconds') -ge 0) "seed $seed timings are invalid."
    Validate-Evaluation $run.evaluation "seed $seed evaluation"
    Validate-Evaluation $run.randomBaseline "seed $seed baseline"
    $rates += $run.evaluation.goalRate
    $randomRates += $run.randomBaseline.goalRate
    $entries = @($game.versions | Where-Object version -CEQ $modelVersion)
    Require ($entries.Count -eq 1) "catalog is missing or duplicates '$modelVersion'."
    $entry = $entries[0]
    Require ($entry.modality -ceq 'Visual' -and $entry.mode -ceq 'Scratch' -and
        $null -eq $entry.parentVersion -and
        (Number $entry.totalEpisodes 'catalog training episodes') -eq 2000 -and
        [math]::Abs((Number $entry.finalGoalRate 'catalog goal rate') - $run.evaluation.goalRate) -lt 0.000001 -and
        [math]::Abs((Number $entry.finalMeanReward 'catalog mean reward') - $run.evaluation.meanReward) -lt 0.000001) "catalog/model evaluation mismatch for '$modelVersion'."
    foreach ($pair in @(@('weightsRelativePath', 'model.pt'), @('metricsRelativePath', 'metrics.jsonl'), @('logRelativePath', 'training.log'))) {
        $relative = $entry.($pair[0])
        $expected = "runs\gridworld-random\$modelVersion\$($pair[1])"
        Require ($relative -is [string] -and $relative.Replace('/', '\') -ceq $expected) "unsafe or mismatched catalog path for '$modelVersion' ($($pair[0]))."
        Require-File (Join-Path $DemoDirectory $relative)
    }
    Require ($run.checkpointPath -is [string] -and
        [IO.Path]::GetFullPath($run.checkpointPath) -eq (Join-Path $DemoDirectory $entry.weightsRelativePath).Replace('/', '\')) "checkpoint/catalog mismatch for '$modelVersion'."
}
Require ([math]::Abs((Number $report.aggregateGoalRate 'aggregate goal rate') - $rates / 5) -lt 0.000001 -and
    $report.aggregateGoalRate -ge 0.95) 'aggregate does not qualify or disagrees with seed evaluations.'
Require ([math]::Abs((Number $report.randomGoalRate 'random goal rate') - $randomRates / 5) -lt 0.000001) 'random aggregate disagrees with baselines.'
Require ($replay.Count -eq 3) 'playback must contain the three recorded episodes.'
for ($i = 0; $i -lt 3; $i++) {
    $episode = $replay[$i]
    Require ($episode.seed -eq 1 -and $episode.evaluationSeed -eq 1001 -and $episode.episode -eq $i + 1 -and
        $episode.checkpointPath -eq (Join-Path $DemoDirectory 'runs\gridworld-random\v1.0-seed-1\model.pt') -and
        $episode.won -is [bool] -and $episode.truncated -is [bool] -and $episode.won -ne $episode.truncated -and
        @($episode.frames).Count -ge 2 -and @($episode.frames).Count -le 26) 'invalid playback identity, outcomes, or frames.'
    for ($j = 0; $j -lt $episode.frames.Count; $j++) {
        $frame = $episode.frames[$j]
        Require ($frame.step -eq $j -and (($j -eq 0 -and $null -eq $frame.action) -or
            ($j -gt 0 -and $frame.action -in @(0, 1, 2, 3)))) 'invalid playback step/action.'
        [void](Number $frame.reward 'playback reward')
        try { $pixels = [Convert]::FromBase64String($frame.rgb) }
        catch { throw 'Invalid candidate input: playback frame is not base64 RGB.' }
        Require ($pixels.Length -eq 1200) 'playback frame must contain 20x20 RGB pixels.'
    }
}
$game.versions = @($game.versions | Where-Object version -CMatch '^v1\.0-seed-[1-5]$')
$catalog.games = @($game)
foreach ($run in $report.runs) {
    $run.checkpointPath = "data\runs\gridworld-random\$($run.version)\model.pt"
}
foreach ($episode in $replay) {
    $episode.checkpointPath = "data\runs\gridworld-random\v1.0-seed-$($episode.seed)\model.pt"
}
$html = $html.Substring(0, $replayMatch.Groups[1].Index) +
    ($replay | ConvertTo-Json -Depth 100) +
    $html.Substring($replayMatch.Groups[1].Index + $replayMatch.Groups[1].Length)
Require-Relocatable $catalog
Require-Relocatable $report
Require-Relocatable $replay
Require ($html -notmatch '\b[A-Za-z]:[\\/]') 'copied playback HTML contains an absolute developer/host path.'

$commit = & git -C $repo rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw 'Cannot determine source commit.' }
$dirty = @(& git -C $repo status --porcelain)
if ($LASTEXITCODE -ne 0) { throw 'Cannot determine dirty-source status.' }
$manifest = [ordered]@{
    version = $Version
    platform = 'win-x64'
    releaseStatus = 'release-candidate'
    sourceCommit = "$commit".Trim()
    sourceDirty = ($dirty.Count -gt 0)
    qualifiedDemo = 'v1.0'
    nativeExecution = 'pending Task 3; supplied files are not validated as self-contained'
    freshHostSignoff = 'pending'
    legalClearance = 'pending'
    qualifiedModelVersions = @(1..5 | ForEach-Object { "v1.0-seed-$_" })
    applicationPaths = @('gui\GameTrainer.Gui.exe', 'runner\GameTrainer.Runner.exe')
    interactiveGuiSignoff = 'pending'
    finalReviewedCommitAndSigning = 'pending'
}
$dependencies = Collect-Dependencies
[void][IO.Directory]::CreateDirectory($OutputDirectory)
[void](New-Item -ItemType Directory -Path $package)
Copy-Published "$PublishedDirectory\gui" "$package\gui"
Copy-Published "$PublishedDirectory\runner" "$package\runner"
[void][IO.Directory]::CreateDirectory("$package\data\benchmarks\v1.0")
Write-NewJson "$package\data\catalog.json" $catalog
Write-NewJson "$package\data\benchmarks\v1.0\report.json" $report
Write-NewText "$package\data\benchmarks\v1.0\playback.html" $html
foreach ($entry in $game.versions) {
    foreach ($field in @('weightsRelativePath', 'metricsRelativePath', 'logRelativePath')) {
        $destination = Join-Path "$package\data" $entry.$field
        [void][IO.Directory]::CreateDirectory((Split-Path $destination -Parent))
        [IO.File]::Copy((Join-Path $DemoDirectory $entry.$field), $destination, $false)
    }
}
[IO.File]::Copy("$repo\LICENSE", "$package\LICENSE", $false)
[void][IO.Directory]::CreateDirectory("$package\third-party")
foreach ($material in $dependencies.materials) {
    $destination = Join-Path $package $material.destination
    [void][IO.Directory]::CreateDirectory((Split-Path $destination -Parent))
    [IO.File]::Copy($material.source, $destination, $false)
}
Write-NewJson "$package\third-party\dependencies.json" $dependencies.document
Write-NewJson "$package\third-party\native-review.json" $dependencies.nativeReview
Write-NewText "$package\THIRD-PARTY-NOTICES.txt" @'
THIRD-PARTY ATTRIBUTION - PENDING REVIEW, NOT LEGAL CLEARANCE

third-party\dependencies.json records identities and public license expressions/URLs
from existing local application assets and supplied published dependency metadata.
Published includedFrameworks identifies the actual self-contained .NET runtime;
matching local downloadDependencies and NuGet packs supply its available notices.
Available local license/notice files are copied under third-party\<id>\<version>.
Missing local text can use repository-curated, exact-version upstream notices
offline. Copied paths, immutable source URLs/commits, evidence and SHA-256 hashes
are recorded in materialProvenance; noticeStatus is availability, not approval.
Unmatched versions never inherit curated notices.
Exact-version native supplements are copied even when supplier notices exist;
supplier bytes are preserved. supplementProvenance and native-review.json separate
release-source pins from hash-confirmed package identity and unverified binary
corresponding source. The pinned libgifcodec archive, its license and full MPL 1.1
are available offline for both mapped Skia versions, not proof of final inclusion.
Do not remove the pending Skia GN/link/mozzconf.h, PyTorch Windows build lock
(libuv/Intel OpenMP/embedded dependencies), or ANGLE version-mismatch gates.
Obtain supplier build evidence and required source/notices before legal review.
This conservative inventory may include build-only or other-platform packages.
Published application license/notice files are also retained in gui and runner.

Missing/unknown material is explicitly listed in the JSON gaps. Review the actual
shipped DLLs, redistribution terms, required attribution and transitive native
licenses before final shipping. Reconcile collected .NET runtime notices and native
Torch/Skia transitive notices with the actual shipped runtime. No legal signoff has
been performed.
The earlier dependency advisory check reported no known vulnerable packages;
it is not a complete security audit or a new check of this candidate.
'@
foreach ($launcher in @(@('Launch-Gui', 'launch-gui'), @('Train-GridWorld', 'train-gridworld'), @('Playback', 'playback'))) {
    Write-NewText "$package\$($launcher[0]).cmd" ("@echo off`r`nsetlocal DisableDelayedExpansion`r`n" +
        '"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -File "%~dp0' + $launcher[1] +
        ".ps1`"`r`nexit /b %errorlevel%`r`n")
}
Write-NewText "$package\launch-gui.ps1" @'
$ErrorActionPreference = 'Stop'
try {
    $exe = Join-Path $PSScriptRoot 'gui\GameTrainer.Gui.exe'
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw "GUI application is missing: '$exe'." }
    & $exe '--catalog' (Join-Path $PSScriptRoot 'data')
    exit $LASTEXITCODE
} catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }
'@
Write-NewText "$package\train-gridworld.ps1" @'
param([string]$RunName)
$ErrorActionPreference = 'Stop'
try {
    if (-not $RunName) { $RunName = Read-Host 'Fresh run name (1-64 letters/digits/dot/underscore/hyphen)' }
    if ($RunName.Length -gt 64 -or $RunName -notmatch '\A[A-Za-z0-9](?:[A-Za-z0-9._-]*[A-Za-z0-9])?\z' -or
        $RunName -match '^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)') {
        throw 'Invalid run name: use 1-64 letters/digits/dot/underscore/hyphen, begin/end with a letter or digit, and avoid reserved Windows names.'
    }
    $data = Join-Path $PSScriptRoot 'data'
    $catalogPath = Join-Path $data 'catalog.json'
    if (-not (Test-Path -LiteralPath $catalogPath -PathType Leaf)) { throw "Training catalog is missing: '$catalogPath'." }
    try { $catalog = [IO.File]::ReadAllText($catalogPath) | ConvertFrom-Json }
    catch { throw "Training catalog is malformed: $($_.Exception.Message)" }
    $benchmark = Join-Path $data "benchmarks\$RunName"
    if (Test-Path -LiteralPath $benchmark) { throw "Training run already exists: '$RunName'. Choose a fresh run name." }
    for ($seed = 1; $seed -le 5; $seed++) {
        $version = "$RunName-seed-$seed"
        $path = Join-Path $data "runs\gridworld-random\$version"
        $matches = @($catalog.games | Where-Object gameId -EQ 'gridworld-random' |
            ForEach-Object { $_.versions } | Where-Object version -EQ $version)
        if ((Test-Path -LiteralPath $path) -or $matches.Count -gt 0) {
            throw "Training run already exists: '$version'. Choose a fresh run name."
        }
    }
    $exe = Join-Path $PSScriptRoot 'runner\GameTrainer.Runner.exe'
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw "Training application is missing: '$exe'." }
    $arguments = @('v1', '--version', $RunName, '--catalog', $data)
    & $exe @arguments
    exit $LASTEXITCODE
} catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }
'@
Write-NewText "$package\playback.ps1" @'
$ErrorActionPreference = 'Stop'
try {
    $path = Join-Path $PSScriptRoot 'data\benchmarks\v1.0\playback.html'
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Playback is missing: '$path'." }
    Invoke-Item -LiteralPath $path
} catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }
'@
Write-NewText "$package\INSTALL.txt" @'
GameTrainerSharp portable Windows x64 RELEASE CANDIDATE

Verify the ZIP SHA-256 against its adjacent .zip.sha256 file, then extract the
entire root folder into a user-writable location. Keep gui, runner, data and all
launchers together; move the complete folder to relocate it. No administrator
rights or SDK should be required by the intended self-contained Task 3 build.
The packaging script alone does not prove the supplied apps are self-contained.

Native prerequisite observation from Task 3's actual extracted runner:
VCRUNTIME140.dll, VCRUNTIME140_1.dll and MSVCP140.dll loaded from Windows System32.
.NET self-contained does not prove VC++ independence. Fresh-host/native-prerequisite
signoff remains pending; no system DLLs or redistributable installer are bundled
by this packaging script. Verify the supported prerequisites on a genuinely fresh
Windows host before claiming portable operation.

Double-click Launch-Gui.cmd to view the package-local data catalog.
Double-click Playback.cmd to open the copied offline demo in your HTML browser.
Double-click Train-GridWorld.cmd and enter a fresh run name; training writes new
five-seed runs into data without overwriting the qualified demo. It can take time.
Runner result: 0 qualified, 2 completed below target, 1 invalid/operational failure.
GUI catalog selection is explicit, independent of your current working directory.

Windows PowerShell is used without execution-policy bypass. If downloaded
scripts are blocked, review them and use Windows file Properties > Unblock (where
your policy permits) or invoke the apps directly from a PowerShell window:
  & '.\gui\GameTrainer.Gui.exe' --catalog (Join-Path $PWD 'data')
  & '.\runner\GameTrainer.Runner.exe' v1 --version my-fresh-run --catalog (Join-Path $PWD 'data')
Do not disable organizational policy or run as administrator.

The included v1.0 demo is trusted local five-seed evidence, not newly trained:
1,200/1,200 goals on fixed 5x5 random-start GridWorld, versus 54.17% random play.
This is not evidence about unseen games or desktop control. No fresh-machine,
interactive GUI, native-runtime or legal signoff is implied. See the pending
SIGNOFF-CHECKLIST.txt and THIRD-PARTY-NOTICES.txt before any final shipping.
'@
Write-NewText "$package\SIGNOFF-CHECKLIST.txt" @'
MANUAL RELEASE SIGNOFF - ALL GATES PENDING; RELEASE CANDIDATE ONLY

[ ] Task 3: actual Windows x64 self-contained publishing, native Torch/Skia load,
    GUI and runner startup/execution from a relocated, user-writable folder.
[ ] Interactive GUI: select game, inspect all five models, graphs and logs;
    refresh, resize, close and restart; confirm package-local catalog selection.
[ ] Corrupt and unwritable catalog startup: precise visible GUI errors.
[ ] Genuinely fresh Windows x64 host WITHOUT the SDK: extract, GUI, training,
    playback, relocation and Windows downloaded-file/policy behavior.
    Testing on the developer host is not a fresh-machine signoff.
[ ] Native prerequisites on that fresh host: Task 3's actual extracted runner
    loaded VCRUNTIME140.dll, VCRUNTIME140_1.dll and MSVCP140.dll from System32.
    .NET self-contained does not prove VC++ independence. Determine and verify
    supported VC++ prerequisites; this package does not copy system DLLs or
    supply a redistributable installer. Native-prerequisite signoff is pending.
[ ] Legal review: reconcile shipped application/.NET/native DLL identities,
    resolve every unknown/missing license/notice and approve redistribution.
[ ] Security review: the earlier advisory check found no known vulnerable packages,
    but was not a complete security audit; review actual candidate dependencies.
[ ] Final reviewed source commit, dirty-source decision and reproducible evidence.
[ ] Final release version/name, checksum publication and signing decisions.

Record reviewer, host, date and evidence externally. Nothing above is signed off
by package construction. Do not relabel this candidate as a final release.
'@
Write-NewJson "$package\release-candidate.manifest.json" $manifest
Write-NewJson "$package.manifest.json" $manifest

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zipStream = New-Object IO.FileStream($zipPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
$archive = New-Object IO.Compression.ZipArchive($zipStream, [IO.Compression.ZipArchiveMode]::Create, $false)
try {
    foreach ($file in Get-ChildItem -LiteralPath $package -Recurse -File | Sort-Object FullName) {
        $relative = $file.FullName.Substring($package.Length + 1).Replace('\', '/')
        $entry = $archive.CreateEntry("$identity/$relative", [IO.Compression.CompressionLevel]::Optimal)
        $entry.LastWriteTime = [DateTimeOffset]::new(2000, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
        $inputStream = [IO.File]::OpenRead($file.FullName)
        $entryStream = $entry.Open()
        try { $inputStream.CopyTo($entryStream) } finally { $entryStream.Dispose(); $inputStream.Dispose() }
    }
} finally { $archive.Dispose(); $zipStream.Dispose() }
$hash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
Write-NewText "$zipPath.sha256" "$hash  $identity.zip`n"
Write-Output $zipPath
