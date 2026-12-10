[CmdletBinding()]
param([ValidateSet('package', 'licenses', 'demo', 'safety', 'launchers', 'all')][string]$Case = 'all')

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$script = Join-Path $repo 'scripts\package-v1.ps1'
$work = Join-Path $PSScriptRoot ('.package-v1-fixtures-' + [guid]::NewGuid().ToString('N'))
$utf8 = New-Object System.Text.UTF8Encoding($false)
$runtimeAssets = [IO.File]::ReadAllText("$repo\src\GameTrainer.Runner\obj\project.assets.json") | ConvertFrom-Json
$runtimeDownload = @($runtimeAssets.project.frameworks.PSObject.Properties.Value.downloadDependencies |
    Where-Object name -EQ 'Microsoft.NETCore.App.Runtime.win-x64')[0]
$runtimeVersionMatch = [regex]::Match($runtimeDownload.version, '^\[([^,]+),\s*\1\]$')
if (-not $runtimeVersionMatch.Success) { throw 'Runtime attribution fixtures require an exact restored Windows x64 runtime pack version.' }
$runtimeVersion = $runtimeVersionMatch.Groups[1].Value
$runtimePackRoot = Join-Path @($runtimeAssets.packageFolders.PSObject.Properties.Name)[0] "microsoft.netcore.app.runtime.win-x64\$runtimeVersion"
function Assert($condition, [string]$message) {
    if (-not $condition) { throw "ASSERT: $message" }
}
function Write-Json($value, $path) {
    [IO.File]::WriteAllText($path, ($value | ConvertTo-Json -Depth 100), $utf8)
}
function Invoke-FixtureGit([string]$root, [string[]]$arguments) {
    & git --no-pager -C $root @arguments | Out-Null
    Assert ($LASTEXITCODE -eq 0) "fixture git $($arguments -join ' ') succeeds"
}
function Test-NoticeCheckout {
    $checkout = Join-Path $work 'autocrlf-checkout'
    $template = Join-Path $work 'empty-git-template'
    foreach ($directory in @("$checkout\licenses", $template)) {
        [void][IO.Directory]::CreateDirectory($directory)
    }
    Get-ChildItem -LiteralPath "$repo\licenses" -File -Force | Copy-Item -Destination "$checkout\licenses"
    [IO.File]::WriteAllText("$checkout\control.txt", "ordinary text`n", $utf8)
    Invoke-FixtureGit $checkout @('-c', "init.templateDir=$template", 'init', '--quiet')
    foreach ($setting in @(@('core.autocrlf', 'true'), @('core.safecrlf', 'false'),
            @('core.hooksPath', $template), @('commit.gpgsign', 'false'),
            @('user.name', 'Package checkout fixture'), @('user.email', 'fixture@example.invalid'))) {
        Invoke-FixtureGit $checkout @('config', '--local', $setting[0], $setting[1])
    }
    Invoke-FixtureGit $checkout @('add', '--all')
    Remove-Item -LiteralPath "$checkout\licenses" -Recurse -Force
    Remove-Item -LiteralPath "$checkout\control.txt"
    Invoke-FixtureGit $checkout @('checkout-index', '--all', '--force')
    Assert ([IO.File]::ReadAllText("$checkout\control.txt") -ceq "ordinary text`r`n") 'fresh Git checkout actually applies autocrlf to unprotected text'
    $data = [IO.File]::ReadAllText("$checkout\licenses\curated-notices.json") | ConvertFrom-Json
    $native = [IO.File]::ReadAllText("$checkout\licenses\native-supplements.json") | ConvertFrom-Json
    foreach ($notice in @($data.notices) + @($native.notices)) {
        $path = "$checkout\licenses\$($notice.file)"
        Assert ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() -ceq
            $notice.sha256) "$($notice.file) retains pinned SHA-256 after fresh autocrlf=true Git checkout"
        Assert ([Convert]::ToBase64String([IO.File]::ReadAllBytes($path)) -ceq
            [Convert]::ToBase64String([IO.File]::ReadAllBytes("$repo\licenses\$($notice.file)"))) 'fresh Git checkout preserves upstream notice bytes'
    }
    Assert ([Convert]::ToBase64String([IO.File]::ReadAllBytes("$checkout\licenses\curated-notices.json")) -ceq
        [Convert]::ToBase64String([IO.File]::ReadAllBytes("$repo\licenses\curated-notices.json"))) 'fresh Git checkout preserves curated source metadata bytes'
    Write-Host 'PASS fresh Git checkout: autocrlf=true converts control text but preserves all curated bytes and pinned hashes'
}
function New-Fixture([string]$name) {
    $root = Join-Path $work $name
    $published = Join-Path $root 'published [local] & space'
    $demo = Join-Path $root 'demo [local]'
    $output = Join-Path $root 'release [local] & space'
    foreach ($directory in @("$published\gui", "$published\runner", "$demo\benchmarks\v1.0")) {
        [void][IO.Directory]::CreateDirectory($directory)
    }
    [IO.File]::WriteAllText("$published\gui\GameTrainer.Gui.exe", 'fixture, not an executable', $utf8)
    [IO.File]::WriteAllText("$published\runner\GameTrainer.Runner.exe", 'fixture, not an executable', $utf8)
    [IO.File]::WriteAllText("$published\runner\native.dll", 'fixture native dependency', $utf8)
    [IO.File]::WriteAllText("$published\gui\LICENSE.txt", 'fixture application notice, not legal clearance', $utf8)
    Write-Json @{ libraries = @{ 'Fixture.Unknown.License/9.8.7' = @{ type = 'package' } } } "$published\runner\fixture.deps.json"
    foreach ($app in @('Gui', 'Runner')) {
        Write-Json @{ runtimeOptions = @{ includedFrameworks = @(@{ name = 'Microsoft.NETCore.App'; version = $runtimeVersion }) } } "$published\$($app.ToLowerInvariant())\GameTrainer.$app.runtimeconfig.json"
    }
    [void][IO.Directory]::CreateDirectory("$published\gui\obj")
    [IO.File]::WriteAllText("$published\gui\obj\ignored.cs", 'build intermediate', $utf8)
    $catalog = Get-Content -LiteralPath "$repo\artifacts\catalog.json" -Raw | ConvertFrom-Json
    $catalog.games[0].displayName = 'GridWorld ' + [char]0x2013 + ' qualified fixture'
    foreach ($entry in $catalog.games[0].versions) {
        foreach ($field in @('weightsRelativePath', 'metricsRelativePath', 'logRelativePath')) {
            $destination = Join-Path $demo $entry.$field
            [void][IO.Directory]::CreateDirectory((Split-Path $destination -Parent))
            [IO.File]::WriteAllText($destination, "fixture $($entry.version) $field", $utf8)
        }
    }
    Write-Json $catalog "$demo\catalog.json"
    $report = Get-Content -LiteralPath "$repo\artifacts\benchmarks\v1.0\report.json" -Raw | ConvertFrom-Json
    $html = Get-Content -LiteralPath "$repo\artifacts\benchmarks\v1.0\playback.html" -Raw
    foreach ($run in $report.runs) {
        $old = $run.checkpointPath | ConvertTo-Json -Compress
        $run.checkpointPath = "$demo\runs\gridworld-random\$($run.version)\model.pt"
        $html = $html.Replace($old, ($run.checkpointPath | ConvertTo-Json -Compress))
    }
    Write-Json $report "$demo\benchmarks\v1.0\report.json"
    [IO.File]::WriteAllText("$demo\benchmarks\v1.0\playback.html", $html, $utf8)
    return @{ PublishedDirectory = $published; DemoDirectory = $demo; OutputDirectory = $output }
}
function Hash-Tree($path) {
    return (@(Get-ChildItem -LiteralPath $path -Recurse -File | Sort-Object FullName |
        ForEach-Object { $_.FullName + ':' + (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }) -join "`n")
}
function Replay($path) {
    $html = Get-Content -LiteralPath $path -Raw
    $match = [regex]::Match($html, '(?s)<script id="replay-data" type="application/json">(.*?)</script>')
    Assert $match.Success 'embedded replay JSON exists'
    $episodes = $match.Groups[1].Value | ConvertFrom-Json
    return ,@($episodes)
}
function Expect-Rejected($fixture, [string]$label, [string]$builder = $script) {
    $before = Hash-Tree $fixture.DemoDirectory
    $outputExisted = Test-Path -LiteralPath $fixture.OutputDirectory
    if ($outputExisted) { $beforeOutput = Hash-Tree $fixture.OutputDirectory }
    $failed = $false
    try { & $builder @fixture | Out-Null } catch {
        $failed = $true
        Assert ($_.Exception.Message.Length -gt 15) "$label has a diagnostic"
    }
    Assert $failed "$label must reject"
    Assert ((Hash-Tree $fixture.DemoDirectory) -eq $before) "$label preserves inputs"
    if (Test-Path -LiteralPath $fixture.OutputDirectory) {
        Assert (@(Get-ChildItem -LiteralPath $fixture.OutputDirectory -Filter '*.zip').Count -eq 0) "$label produces no success ZIP"
        Assert ($outputExisted -and (Hash-Tree $fixture.OutputDirectory) -eq $beforeOutput) "$label creates no output before validation"
    }
    Write-Host "PASS reject: $label"
}

try {
    [void][IO.Directory]::CreateDirectory($work)
    if ($Case -in @('licenses', 'all')) { Test-NoticeCheckout }
    $f = New-Fixture 'construct'
    $before = Hash-Tree $f.DemoDirectory
    & $script @f | Out-Null
    $identity = 'GameTrainerSharp-1.0.0-rc.1-win-x64'
    $package = Join-Path $f.OutputDirectory $identity
    $catalog = [IO.File]::ReadAllText("$package\data\catalog.json") | ConvertFrom-Json
    Assert ($catalog.games[0].displayName -eq ('GridWorld ' + [char]0x2013 + ' qualified fixture')) 'UTF-8 catalog values preserved'
    Assert (@($catalog.games).Count -eq 1) 'only qualified game'
    Assert (@($catalog.games[0].versions).Count -eq 5) 'only five qualified catalog models'
    Assert (@(Get-ChildItem -LiteralPath "$package\data\runs\gridworld-random" -Directory).Count -eq 5) 'no smoke directories'
    foreach ($entry in $catalog.games[0].versions) {
        foreach ($field in @('weightsRelativePath', 'metricsRelativePath', 'logRelativePath')) {
            Assert (Test-Path -LiteralPath (Join-Path "$package\data" $entry.$field) -PathType Leaf) "copied $field"
        }
    }
    Assert ((Hash-Tree $f.DemoDirectory) -eq $before) 'source demo is byte-for-byte unchanged'
    Assert (-not (Test-Path -LiteralPath "$package\gui\obj")) 'build intermediates excluded'
    Assert (Test-Path -LiteralPath "$package\runner\native.dll") 'published runtime file retained'
    $original = Get-Content -LiteralPath "$($f.DemoDirectory)\benchmarks\v1.0\report.json" -Raw | ConvertFrom-Json
    $relocated = Get-Content -LiteralPath "$package\data\benchmarks\v1.0\report.json" -Raw | ConvertFrom-Json
    for ($i = 0; $i -lt 5; $i++) {
        Assert ($relocated.runs[$i].checkpointPath -eq "data\runs\gridworld-random\v1.0-seed-$($i+1)\model.pt") 'report relocated'
        $original.runs[$i].checkpointPath = $relocated.runs[$i].checkpointPath
    }
    Assert (($original | ConvertTo-Json -Depth 100 -Compress) -eq ($relocated | ConvertTo-Json -Depth 100 -Compress)) 'report results preserved'
    $oldReplay = Replay "$($f.DemoDirectory)\benchmarks\v1.0\playback.html"
    $newReplay = Replay "$package\data\benchmarks\v1.0\playback.html"
    Assert ($newReplay.Count -eq 3) 'three actual replay episodes'
    for ($i = 0; $i -lt 3; $i++) {
        Assert ($newReplay[$i].checkpointPath -eq 'data\runs\gridworld-random\v1.0-seed-1\model.pt') 'playback label relocated'
        $oldReplay[$i].checkpointPath = $newReplay[$i].checkpointPath
    }
    Assert (($oldReplay | ConvertTo-Json -Depth 100 -Compress) -eq ($newReplay | ConvertTo-Json -Depth 100 -Compress)) 'frames, actions and outcomes preserved'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead("$($f.OutputDirectory)\$identity.zip")
    try {
        Assert ($null -ne $zip.GetEntry("$identity/data/catalog.json")) 'ZIP has root directory and real catalog'
        Assert ($null -ne $zip.GetEntry("$identity/runner/native.dll")) 'ZIP includes native fixture'
        Assert (@($zip.Entries | Where-Object FullName -Match 'smoke|/obj/').Count -eq 0) 'ZIP filtered'
    } finally { $zip.Dispose() }
    $extracted = Join-Path $work 'extracted [relocated] & space'
    [IO.Compression.ZipFile]::ExtractToDirectory("$($f.OutputDirectory)\$identity.zip", $extracted)
    foreach ($entry in $catalog.games[0].versions) {
        foreach ($field in @('weightsRelativePath', 'metricsRelativePath', 'logRelativePath')) {
            $sourceFile = Join-Path $f.DemoDirectory $entry.$field
            $extractedFile = Join-Path "$extracted\$identity\data" $entry.$field
            Assert ((Get-FileHash -LiteralPath $sourceFile).Hash -eq (Get-FileHash -LiteralPath $extractedFile).Hash) 'extracted catalog paths resolve to unchanged model/metrics/log bytes'
        }
    }
    $hash = (Get-FileHash -LiteralPath "$($f.OutputDirectory)\$identity.zip" -Algorithm SHA256).Hash.ToLowerInvariant()
    Assert ((Get-Content -LiteralPath "$($f.OutputDirectory)\$identity.zip.sha256" -Raw).Trim() -eq "$hash  $identity.zip") 'checksum matches actual ZIP'
    $manifest = Get-Content -LiteralPath "$($f.OutputDirectory)\$identity.manifest.json" -Raw | ConvertFrom-Json
    Assert ($manifest.releaseStatus -eq 'release-candidate') 'candidate, not final release'
    Assert ($manifest.sourceCommit -match '^[0-9a-f]{40}$') 'real source commit'
    Assert ($manifest.sourceDirty -is [bool]) 'explicit dirty-source status'
    Write-Host 'PASS package: filtered copies, relocation, source hashes, ZIP, checksum, manifest'
    $attribution = [IO.File]::ReadAllText("$extracted\$identity\third-party\dependencies.json") | ConvertFrom-Json
    $runtime = @($attribution.packages | Where-Object id -EQ 'Microsoft.NETCore.App.Runtime.win-x64')
    Assert ($runtime.Count -eq 1 -and $runtime[0].version -eq $runtimeVersion) 'actual self-contained runtime pack identity inventoried'
    Assert ($runtime[0].applications.Count -eq 2) 'both published applications attributed to runtime'
    foreach ($notice in @('LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT')) {
        $relative = "third-party\Microsoft.NETCore.App.Runtime.win-x64\$runtimeVersion\$notice"
        Assert ($relative -in $runtime[0].materialFiles) "runtime $notice attributed"
        Assert ((Get-FileHash -LiteralPath "$runtimePackRoot\$notice").Hash -eq
            (Get-FileHash -LiteralPath "$extracted\$identity\$relative").Hash) "runtime $notice copied byte-for-byte into ZIP"
    }
    Write-Host 'PASS runtime attribution: actual version, both apps, extracted license and third-party notices'
    $mappedIds = @('Avalonia', 'Avalonia.Desktop', 'Avalonia.FreeDesktop', 'Avalonia.Native',
        'Avalonia.Remote.Protocol', 'Avalonia.Skia', 'Avalonia.Themes.Simple', 'Avalonia.Win32',
        'Avalonia.X11', 'Tmds.DBus.Protocol', 'Google.Protobuf', 'SharpZipLib')
    foreach ($id in $mappedIds) {
        $entry = @($attribution.packages | Where-Object id -EQ $id)[0]
        Assert ($entry.materialFiles.Count -gt 0) "$id missing text filled by exact curated notice"
        Assert ($entry.noticeStatus -eq 'available; not legal approval' -and
            $entry.reviewStatus -eq 'pending legal review') "$id availability is separate from approval"
    }
    $curated = [IO.File]::ReadAllText("$repo\licenses\curated-notices.json") | ConvertFrom-Json
    foreach ($notice in $curated.notices) {
        foreach ($mapping in $notice.packages) {
            $entry = @($attribution.packages | Where-Object { $_.id -eq $mapping.id -and $_.version -ceq $mapping.version })[0]
            $relative = "third-party\$($mapping.id)\$($mapping.version)\curated\$($notice.file)"
            Assert ($relative -in $entry.materialFiles) "$($mapping.id) exact notice path inventoried"
            $copied = "$extracted\$identity\$relative"
            Assert ((Get-FileHash -LiteralPath $copied -Algorithm SHA256).Hash.ToLowerInvariant() -ceq $notice.sha256) 'extracted curated bytes match pinned hash'
            Assert ([Convert]::ToBase64String([IO.File]::ReadAllBytes($copied)) -ceq
                [Convert]::ToBase64String([IO.File]::ReadAllBytes("$repo\licenses\$($notice.file)"))) 'extracted curated notice is verbatim'
            $provenance = @($entry.materialProvenance | Where-Object materialPath -EQ $relative)[0]
            foreach ($field in @('sha256', 'sourceUrl', 'sourceCommit', 'sourceRepository', 'evidence')) {
                Assert ($provenance.$field -ceq $notice.$field) "extracted inventory preserves $field"
            }
            Assert (@($attribution.gaps | Where-Object {
                $_ -like "$($mapping.id)/$($mapping.version): no local license/notice text*"
            }).Count -eq 0) 'only collected exact notice closes missing-text gap'
        }
    }
    foreach ($id in @('MicroCom.Runtime', 'Avalonia.BuildServices', 'Avalonia.Angle.Windows.Natives')) {
        $entry = @($attribution.packages | Where-Object id -EQ $id)[0]
        Assert (@($entry.materialProvenance | Where-Object origin -EQ 'curated-upstream').Count -eq 0) "$id does not inherit unrelated source provenance"
    }
    Write-Host 'PASS curated attribution: exact mappings, extracted ZIP bytes/hash/provenance; legal and unrelated gaps retained'
    $native = [IO.File]::ReadAllText("$repo\licenses\native-supplements.json") | ConvertFrom-Json
    $nativeReview = [IO.File]::ReadAllText("$extracted\$identity\third-party\native-review.json") | ConvertFrom-Json
    Assert ($nativeReview.legalClearance -ceq 'pending' -and $attribution.legalClearance -ceq 'pending') 'native supplements do not grant legal clearance'
    foreach ($notice in $native.notices) {
        foreach ($mapping in $notice.packages) {
            $entry = @($attribution.packages | Where-Object { $_.id -eq $mapping.id -and $_.version -ceq $mapping.version })[0]
            $relative = "third-party\$($mapping.id)\$($mapping.version)\supplements\$($notice.file)"
            Assert ($relative -in $entry.supplementFiles) 'exact native supplement inventoried separately'
            $copied = "$extracted\$identity\$relative"
            Assert ((Get-FileHash -LiteralPath $copied).Hash.ToLowerInvariant() -ceq $notice.sha256) 'actual extracted native artifact retains pinned SHA-256'
            Assert ([Convert]::ToBase64String([IO.File]::ReadAllBytes($copied)) -ceq
                [Convert]::ToBase64String([IO.File]::ReadAllBytes("$repo\licenses\$($notice.file)"))) 'native supplement is verbatim'
            $provenance = @($entry.supplementProvenance | Where-Object materialPath -EQ $relative)[0]
            $reviewProvenance = @($nativeReview.supplements | Where-Object materialPath -EQ $relative)[0]
            foreach ($field in @('sha256', 'sourceUrl', 'sourceCommit', 'sourceRepository', 'evidence', 'artifactKind')) {
                Assert ($provenance.$field -ceq $notice.$field -and $reviewProvenance.$field -ceq $notice.$field) "native provenance retains $field in both documents"
            }
            Assert ($provenance.origin -ceq 'release-source-supplement' -and
                $provenance.correspondingSourceStatus -match 'unverified') 'source provenance is not verified binary corresponding source'
            Assert ($entry.reviewStatus -ceq 'pending legal review') 'supplement preserves package pending review'
        }
    }
    foreach ($known in $native.packageEvidence) {
        $entry = @($attribution.packages | Where-Object { $_.id -eq $known.id -and $_.version -ceq $known.version })[0]
        $assetLibrary = @($runtimeAssets.libraries.PSObject.Properties | Where-Object Name -EQ "$($known.id)/$($known.version)")[0]
        if ($null -eq $assetLibrary) {
            $guiAssets = [IO.File]::ReadAllText("$repo\src\GameTrainer.Gui\obj\project.assets.json") | ConvertFrom-Json
            $assetLibrary = @($guiAssets.libraries.PSObject.Properties | Where-Object Name -EQ "$($known.id)/$($known.version)")[0]
        }
        $cache = @($runtimeAssets.packageFolders.PSObject.Properties.Name)[0]
        foreach ($relative in @($assetLibrary.Value.files | Where-Object { [IO.Path]::GetFileName($_) -match '(?i)(license|notice|copying)' })) {
            $destination = "third-party\$($known.id)\$($known.version)\$($relative.Replace('/', '\'))"
            Assert ($destination -in $entry.materialFiles) 'original supplier notice remains attributed'
            Assert ((Get-FileHash -LiteralPath "$cache\$($assetLibrary.Value.path)\$relative").Hash -ceq
                (Get-FileHash -LiteralPath "$extracted\$identity\$destination").Hash) 'original supplier notice bytes unchanged in extracted ZIP'
        }
    }
    foreach ($item in $native.reviewItems) {
        $actual = @($nativeReview.reviewItems | Where-Object id -CEQ $item.id)[0]
        Assert ($actual.status -ceq 'pending' -and $actual.requiredEvidence -ceq $item.requiredEvidence) 'supplier evidence gates retained in actual package-local document'
        Assert (@($attribution.gaps | Where-Object { $_ -like "Native review $($item.id): pending.*" }).Count -eq 1) 'supplier gate also remains explicit inventory gap'
    }
    $angle = @($nativeReview.packageEvidence | Where-Object packageId -EQ 'Avalonia.Angle.Windows.Natives')[0]
    Assert ($angle.packageVersion -ceq '2.1.22045.20230930' -and
        $angle.sourceDeclaredPackageVersion -ceq '2.2.0.20230930') 'ANGLE source/package mismatch not hidden'
    Assert (@($nativeReview.packageEvidence.binaries | Where-Object status -Match 'unverified').Count -gt 0) 'fixture missing binaries are not asserted hash-verified'
    $codec = "$extracted\$identity\third-party\SkiaSharp.NativeAssets.Win32\2.88.9\supplements"
    $codecExtracted = Join-Path $work 'codec-source'
    [void][IO.Directory]::CreateDirectory($codecExtracted)
    & tar -xzf "$codec\libgifcodec-d06d2a6.tar.gz" -C $codecExtracted
    Assert ($LASTEXITCODE -eq 0) 'extracted ZIP includes usable pinned source archive'
    foreach ($file in @('SkGifImageReader.cpp', 'SkGifImageReader.h', 'libgifcodec.gni')) {
        Assert (Test-Path -LiteralPath "$codecExtracted\$file" -PathType Leaf) 'source archive includes actual codec source/build files'
    }
    Assert ((Get-FileHash -LiteralPath "$codecExtracted\LICENSE.md").Hash -ceq
        (Get-FileHash -LiteralPath "$codec\libgifcodec-d06d2a6-LICENSE.md").Hash) 'decoded upstream license matches archive bytes'
    Assert ([IO.File]::ReadAllText("$codec\MPL-1.1.txt") -match 'MULTIPLE-LICENSED CODE') 'full MPL text rather than abbreviated header available offline'
    Write-Host 'PASS native supplements: extracted notice/source bytes, supplier preservation, source provenance and pending evidence gates'
    if ($Case -in @('licenses', 'all')) {
        $complete = New-Fixture 'complete-published-inventory'
        Write-Json @{ libraries = @{} } "$($complete.PublishedDirectory)\runner\fixture.deps.json"
        & $script @complete | Out-Null
        $completeExtracted = Join-Path $work 'complete-extracted'
        [IO.Compression.ZipFile]::ExtractToDirectory("$($complete.OutputDirectory)\$identity.zip", $completeExtracted)
        $completeInventory = [IO.File]::ReadAllText("$completeExtracted\$identity\third-party\dependencies.json") | ConvertFrom-Json
        Assert (@($completeInventory.packages | Where-Object {
            $_.id -eq 'Avalonia' -and $_.materialFiles.Count -gt 0
        }).Count -eq 1) 'curated fallback works without any published-only dependency'
        $unmatched = New-Fixture 'unmatched-curated-version'
        Write-Json @{ libraries = @{ 'Avalonia/11.2.999-fixture' = @{ type = 'package' } } } "$($unmatched.PublishedDirectory)\runner\fixture.deps.json"
        & $script @unmatched | Out-Null
        $unmatchedExtracted = Join-Path $work 'unmatched-extracted'
        [IO.Compression.ZipFile]::ExtractToDirectory("$($unmatched.OutputDirectory)\$identity.zip", $unmatchedExtracted)
        $unmatchedInventory = [IO.File]::ReadAllText("$unmatchedExtracted\$identity\third-party\dependencies.json") | ConvertFrom-Json
        $unmatchedEntry = @($unmatchedInventory.packages | Where-Object { $_.id -eq 'Avalonia' -and $_.version -eq '11.2.999-fixture' })[0]
        Assert ($unmatchedEntry.materialFiles.Count -eq 0 -and $unmatchedEntry.noticeStatus -eq 'missing; pending review') 'unmatched version inherits no notice'
        Assert (-not (Test-Path -LiteralPath "$unmatchedExtracted\$identity\third-party\Avalonia\11.2.999-fixture")) 'unmatched notice absent from actual ZIP'
        Assert (@($unmatchedInventory.gaps | Where-Object { $_ -match 'Avalonia/11.2.999-fixture' }).Count -gt 0) 'unmatched version remains explicit gap'
        Write-Host 'PASS curated exact-version matching: unknown version has no extracted notice'
        $unmatchedNative = New-Fixture 'unmatched-native-version'
        Write-Json @{ libraries = @{ 'SkiaSharp.NativeAssets.Win32/2.88.999-fixture' = @{ type = 'package' } } } "$($unmatchedNative.PublishedDirectory)\runner\fixture.deps.json"
        [IO.File]::WriteAllText("$($unmatchedNative.PublishedDirectory)\gui\libSkiaSharp.dll", 'mismatched fixture binary', $utf8)
        & $script @unmatchedNative | Out-Null
        $nativeExtracted = Join-Path $work 'unmatched-native-extracted'
        [IO.Compression.ZipFile]::ExtractToDirectory("$($unmatchedNative.OutputDirectory)\$identity.zip", $nativeExtracted)
        $nativeInventory = [IO.File]::ReadAllText("$nativeExtracted\$identity\third-party\dependencies.json") | ConvertFrom-Json
        $unknownNative = @($nativeInventory.packages | Where-Object version -CEQ '2.88.999-fixture')[0]
        Assert ($unknownNative.supplementFiles.Count -eq 0 -and $unknownNative.supplementProvenance.Count -eq 0) 'unknown native version inherits no source/notice supplements'
        Assert (-not (Test-Path -LiteralPath "$nativeExtracted\$identity\third-party\SkiaSharp.NativeAssets.Win32\2.88.999-fixture")) 'unknown native supplements absent from actual ZIP'
        Assert (@($nativeInventory.gaps | Where-Object { $_ -like '*2.88.999-fixture: no exact native*' }).Count -eq 1) 'unknown native version remains explicit source provenance gap'
        $mismatchReview = [IO.File]::ReadAllText("$nativeExtracted\$identity\third-party\native-review.json") | ConvertFrom-Json
        $mismatch = @($mismatchReview.packageEvidence | Where-Object packageVersion -CEQ '2.88.9')[0].binaries[0]
        Assert ($mismatch.status -match 'hash mismatch' -and $mismatch.suppliedPublishSha256 -cne $mismatch.recordedPackageSha256) 'actual mismatched binary remains unverified with both hashes'
        Assert ($mismatchReview.legalClearance -ceq 'pending' -and
            @($nativeInventory.gaps | Where-Object { $_ -like '*libSkiaSharp.dll: hash mismatch*' }).Count -eq 1) 'binary mismatch retains pending compliance gate'
        Write-Host 'PASS native exact-version and binary-hash mismatch: no inherited supplements or false source clearance'
        foreach ($invalid in @('hash', 'corrupt-text', 'traversal', 'rooted', 'ads', 'empty', 'missing', 'wildcard-version',
                'unsafe-id', 'duplicate', 'unpinned-source', 'missing-evidence', 'native-source-corrupt', 'native-source-missing',
                'native-source-path', 'native-source-unpinned', 'native-license-unpinned', 'native-clearance', 'native-gate-cleared')) {
            $bad = New-Fixture "curated-$invalid"
            $isolatedRepo = Join-Path $work "curated-repo-$invalid"
            foreach ($directory in @('scripts', 'licenses', 'src\GameTrainer.Gui\obj', 'src\GameTrainer.Runner\obj')) {
                [void][IO.Directory]::CreateDirectory("$isolatedRepo\$directory")
            }
            Copy-Item -LiteralPath $script -Destination "$isolatedRepo\scripts\package-v1.ps1"
            Copy-Item -LiteralPath "$repo\LICENSE" -Destination "$isolatedRepo\LICENSE"
            Get-ChildItem -LiteralPath "$repo\licenses" -File | Copy-Item -Destination "$isolatedRepo\licenses"
            foreach ($app in @('Gui', 'Runner')) {
                Copy-Item -LiteralPath "$repo\src\GameTrainer.$app\obj\project.assets.json" -Destination "$isolatedRepo\src\GameTrainer.$app\obj\project.assets.json"
            }
            $data = [IO.File]::ReadAllText("$isolatedRepo\licenses\curated-notices.json") | ConvertFrom-Json
            switch ($invalid) {
                'hash' { $data.notices[0].sha256 = '0' * 64 }
                'corrupt-text' { [IO.File]::AppendAllText("$isolatedRepo\licenses\$($data.notices[0].file)", 'corruption', $utf8) }
                'traversal' { $data.notices[0].file = '..\LICENSE' }
                'rooted' { $data.notices[0].file = "$repo\LICENSE" }
                'ads' { $data.notices[0].file = 'license.txt:stream' }
                'empty' {
                    [IO.File]::WriteAllText("$isolatedRepo\licenses\$($data.notices[0].file)", ' ', $utf8)
                    $data.notices[0].sha256 = (Get-FileHash -LiteralPath "$isolatedRepo\licenses\$($data.notices[0].file)").Hash.ToLowerInvariant()
                }
                'missing' { Remove-Item -LiteralPath "$isolatedRepo\licenses\$($data.notices[0].file)" }
                'wildcard-version' { $data.notices[0].packages[0].version = '11.2.*' }
                'unsafe-id' { $data.notices[0].packages[0].id = '..\Avalonia' }
                'duplicate' { $data.notices += $data.notices[0] }
                'unpinned-source' { $data.notices[0].sourceUrl = $data.notices[0].sourceUrl.Replace($data.notices[0].sourceCommit, 'master') }
                'missing-evidence' { $data.notices[0].evidence = '' }
            }
            Write-Json $data "$isolatedRepo\licenses\curated-notices.json"
            $nativeData = [IO.File]::ReadAllText("$isolatedRepo\licenses\native-supplements.json") | ConvertFrom-Json
            $sourceArchive = @($nativeData.notices | Where-Object artifactKind -CEQ 'source-archive')[0]
            switch ($invalid) {
                'native-source-corrupt' {
                    $bytes = [IO.File]::ReadAllBytes("$isolatedRepo\licenses\$($sourceArchive.file)")
                    $bytes[0] = $bytes[0] -bxor 1
                    [IO.File]::WriteAllBytes("$isolatedRepo\licenses\$($sourceArchive.file)", $bytes)
                }
                'native-source-missing' { Remove-Item -LiteralPath "$isolatedRepo\licenses\$($sourceArchive.file)" }
                'native-source-path' { $sourceArchive.file = '..\source.tar.gz' }
                'native-source-unpinned' { $sourceArchive.sourceUrl = $sourceArchive.sourceUrl.Replace($sourceArchive.sourceCommit, 'main') }
                'native-license-unpinned' { @($nativeData.notices | Where-Object artifactKind -CEQ 'license-text')[0].sourceUrl = 'https://www.mozilla.org/MPL/1.1/' }
                'native-clearance' { $nativeData.legalClearance = 'approved' }
                'native-gate-cleared' { $nativeData.reviewItems[0].status = 'resolved' }
            }
            Write-Json $nativeData "$isolatedRepo\licenses\native-supplements.json"
            Expect-Rejected $bad "curated-$invalid" "$isolatedRepo\scripts\package-v1.ps1"
        }
    }
    foreach ($file in @('INSTALL.txt', 'SIGNOFF-CHECKLIST.txt')) {
        $text = [IO.File]::ReadAllText("$package\$file")
        foreach ($dll in @('VCRUNTIME140.dll', 'VCRUNTIME140_1.dll', 'MSVCP140.dll')) {
            Assert ($text.Contains($dll) -and $text.Contains('System32')) "$file records observed native prerequisite $dll"
        }
        Assert ($text -match 'does not prove VC\+\+ independence') "$file avoids implying VC++ independence"
    }
    Write-Host 'PASS native prerequisite instructions: observed System32 DLLs and pending independence signoff'
    if ($Case -in @('demo', 'safety', 'launchers', 'all')) {
        foreach ($invalid in @('failed', 'malformed', 'missing-report', 'missing-playback', 'missing-catalog',
                'missing-weights', 'missing-metrics', 'missing-log', 'duplicate-seed', 'missing-seed',
                'wrong-model', 'wrong-catalog', 'low-target', 'smoke-config', 'infinite', 'wrong-aggregate',
                'incomplete-evaluation', 'incomplete-starts', 'wrong-checkpoint', 'wrong-playback',
                'missing-config-value', 'embedded-checkout-path', 'contradictory-baseline-steps')) {
            $bad = New-Fixture $invalid
            $reportPath = "$($bad.DemoDirectory)\benchmarks\v1.0\report.json"
            $r = Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json
            switch ($invalid) {
                'failed' { $r.status = 'NotQualified'; $r.passed = $false }
                'duplicate-seed' { $r.runs[4].seed = 1 }
                'missing-seed' { $r.runs = @($r.runs[0..3]) }
                'wrong-model' { $r.runs[0].version = 'smoke-seed-1' }
                'low-target' { $r.targetGoalRate = 0.5 }
                'smoke-config' { $r.config.totalEpisodes = 100 }
                'infinite' { $r.runs[0].trainingSeconds = 'NaN' }
                'wrong-aggregate' { $r.aggregateGoalRate = 0.96 }
                'incomplete-evaluation' { $r.runs[0].evaluation.episodes = 239 }
                'incomplete-starts' { $r.runs[0].evaluation.starts = @($r.runs[0].evaluation.starts[0..22]) }
                'wrong-checkpoint' { $r.runs[0].checkpointPath = 'C:\unrelated\model.pt' }
                'missing-config-value' { $r.config.PSObject.Properties.Remove('learningRate') }
                'embedded-checkout-path' { $r | Add-Member -NotePropertyName extraPath -NotePropertyValue 'C:\developer\checkout\required.txt' }
                'contradictory-baseline-steps' { $r.runs[0].randomBaseline.totalSteps = 240 }
            }
            Write-Json $r $reportPath
            switch ($invalid) {
                'malformed' { [IO.File]::WriteAllText($reportPath, '{ malformed', $utf8) }
                'missing-report' { Remove-Item -LiteralPath $reportPath }
                'missing-playback' { Remove-Item -LiteralPath "$($bad.DemoDirectory)\benchmarks\v1.0\playback.html" }
                'missing-catalog' { Remove-Item -LiteralPath "$($bad.DemoDirectory)\catalog.json" }
                'missing-weights' { Remove-Item -LiteralPath "$($bad.DemoDirectory)\runs\gridworld-random\v1.0-seed-3\model.pt" }
                'missing-metrics' { Remove-Item -LiteralPath "$($bad.DemoDirectory)\runs\gridworld-random\v1.0-seed-3\metrics.jsonl" }
                'missing-log' { Remove-Item -LiteralPath "$($bad.DemoDirectory)\runs\gridworld-random\v1.0-seed-3\training.log" }
                'wrong-catalog' {
                    $c = Get-Content -LiteralPath "$($bad.DemoDirectory)\catalog.json" -Raw | ConvertFrom-Json
                    $c.games[0].versions[0].weightsRelativePath = '..\outside\model.pt'
                    Write-Json $c "$($bad.DemoDirectory)\catalog.json"
                }
                'wrong-playback' {
                    [IO.File]::WriteAllText("$($bad.DemoDirectory)\benchmarks\v1.0\playback.html", '<html>no replay</html>', $utf8)
                }
            }
            Expect-Rejected $bad $invalid
        }
    }
    if ($Case -in @('safety', 'launchers', 'all')) {
        foreach ($invalid in @('invalid-version', 'missing-gui', 'missing-runner', 'recursive-output', 'output-in-runs', 'ancestor-output',
                'short-version', 'leading-zero-version', 'leading-zero-prerelease', 'shell-version', 'filesystem-root')) {
            $bad = New-Fixture $invalid
            switch ($invalid) {
                'invalid-version' { $bad.Version = '..\escape' }
                'missing-gui' { Remove-Item -LiteralPath "$($bad.PublishedDirectory)\gui\GameTrainer.Gui.exe" }
                'missing-runner' { Remove-Item -LiteralPath "$($bad.PublishedDirectory)\runner\GameTrainer.Runner.exe" }
                'recursive-output' { $bad.OutputDirectory = "$($bad.PublishedDirectory)\gui\releases" }
                'output-in-runs' { $bad.OutputDirectory = "$($bad.DemoDirectory)\runs\releases" }
                'ancestor-output' { $bad.OutputDirectory = Split-Path $bad.DemoDirectory -Parent }
                'short-version' { $bad.Version = '1.0' }
                'leading-zero-version' { $bad.Version = '01.0.0' }
                'leading-zero-prerelease' { $bad.Version = '1.0.0-01' }
                'shell-version' { $bad.Version = '1.0.0&echo injected' }
                'filesystem-root' { $bad.OutputDirectory = [IO.Path]::GetPathRoot($work) }
            }
            if ($invalid -eq 'filesystem-root') {
                $failed = $false
                try { & $script @bad | Out-Null } catch {
                    $failed = $true
                    Assert ($_.Exception.Message -match 'filesystem root') 'root directory gets precise error'
                }
                Assert $failed 'filesystem root rejected'
                Write-Host 'PASS reject: filesystem-root'
                continue
            }
            Expect-Rejected $bad $invalid
        }
        foreach ($collision in @('directory', 'zip', 'checksum', 'manifest')) {
            $bad = New-Fixture "collision-$collision"
            [void][IO.Directory]::CreateDirectory($bad.OutputDirectory)
            $occupied = Join-Path $bad.OutputDirectory $identity
            switch ($collision) {
                'directory' {
                    [void][IO.Directory]::CreateDirectory($occupied)
                    [IO.File]::WriteAllText("$occupied\marker.txt", 'must survive', $utf8)
                }
                'zip' { [IO.File]::WriteAllText("$occupied.zip", 'must survive', $utf8) }
                'checksum' { [IO.File]::WriteAllText("$occupied.zip.sha256", 'must survive', $utf8) }
                'manifest' { [IO.File]::WriteAllText("$occupied.manifest.json", 'must survive', $utf8) }
            }
            $beforeOutput = Hash-Tree $bad.OutputDirectory
            $failed = $false
            try { & $script @bad | Out-Null } catch {
                $failed = $true
                Assert ($_.Exception.Message -match 'occupied|exists') 'collision identifies occupied output'
            }
            Assert $failed "$collision collision rejected"
            Assert ((Hash-Tree $bad.OutputDirectory) -eq $beforeOutput) "$collision marker and all output unchanged"
            Write-Host "PASS collision: $collision"
        }
        $repeat = New-Fixture 'deterministic'
        & $script @repeat | Out-Null
        $repeatHash = (Get-FileHash -LiteralPath "$($repeat.OutputDirectory)\$identity.zip").Hash.ToLowerInvariant()
        Assert ($repeatHash -eq $hash) 'identical evidence and app bytes yield identical ZIP despite fixture root'
        Write-Host 'PASS deterministic ZIP across relocated input roots'
    }
    if ($Case -in @('launchers', 'all')) {
        $package = "$extracted\$identity"
        foreach ($file in @('Launch-Gui.cmd', 'Train-GridWorld.cmd', 'Playback.cmd', 'launch-gui.ps1',
                'train-gridworld.ps1', 'playback.ps1', 'INSTALL.txt', 'SIGNOFF-CHECKLIST.txt',
                'THIRD-PARTY-NOTICES.txt', 'third-party\dependencies.json')) {
            Assert (Test-Path -LiteralPath "$package\$file" -PathType Leaf) "packaged $file"
        }
        $dependencies = Get-Content -LiteralPath "$package\third-party\dependencies.json" -Raw | ConvertFrom-Json
        Assert (@($dependencies.packages | Where-Object id -EQ 'TorchSharp').Count -eq 1) 'local TorchSharp identity recorded'
        Assert (@($dependencies.packages | Where-Object id -EQ 'Avalonia').Count -eq 1) 'local Avalonia identity recorded'
        Assert (@($dependencies.packages | Where-Object { $_.licenseExpression -or $_.licenseUrl }).Count -gt 0) 'real public license metadata recorded'
        $unknown = @($dependencies.packages | Where-Object id -EQ 'Fixture.Unknown.License')
        Assert ($unknown.Count -eq 1 -and -not $unknown[0].licenseExpression -and $unknown[0].reviewStatus -match 'unknown') 'unknown fixture dependency is not granted a fabricated license'
        Assert (@($dependencies.gaps | Where-Object { $_ -match 'Fixture.Unknown.License' }).Count -gt 0) 'missing local material is an explicit review gap'
        Assert (@(Get-ChildItem -LiteralPath "$package\third-party" -Recurse -File | Where-Object Name -Match 'LICENSE|NOTICE|COPYING').Count -gt 0) 'available local license material copied'
        foreach ($file in @('INSTALL.txt', 'SIGNOFF-CHECKLIST.txt', 'THIRD-PARTY-NOTICES.txt', 'third-party\dependencies.json')) {
            $text = Get-Content -LiteralPath "$package\$file" -Raw
            Assert (-not $text.Contains($repo) -and -not $text.Contains($f.DemoDirectory)) "$file has no checkout requirement"
        }
        foreach ($name in @('bad & echo injected', '..\escape', 'CON', 'bad-name.', 'v1.0', ('a' * 65))) {
            $info = New-Object Diagnostics.ProcessStartInfo
            $info.FileName = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"
            $info.Arguments = '-NoProfile -File "' + "$package\train-gridworld.ps1" + '"'
            $info.WorkingDirectory = $work
            $info.UseShellExecute = $false
            $info.RedirectStandardInput = $true
            $info.RedirectStandardOutput = $true
            $info.RedirectStandardError = $true
            $process = New-Object Diagnostics.Process
            $process.StartInfo = $info
            try {
                [void]$process.Start()
                $process.StandardInput.WriteLine($name)
                $process.StandardInput.Close()
                $stdout = $process.StandardOutput.ReadToEnd()
                $stderr = $process.StandardError.ReadToEnd()
                $process.WaitForExit()
                Assert ($process.ExitCode -eq 1 -and ($stdout + $stderr) -match 'run name|already exists') "unsafe/occupied training name '$name' rejected before app launch"
            } finally { $process.Dispose() }
        }
        Write-Host 'PASS launchers: package files, local attributions/licenses, unsafe and occupied run names rejected'
    }
    if ($Case -eq 'all') {
        $unknownRuntime = New-Fixture 'unavailable-published-runtime'
        $unavailableVersion = "$runtimeVersion-fixture-absent"
        foreach ($app in @('Gui', 'Runner')) {
            Write-Json @{ runtimeOptions = @{ includedFrameworks = @(@{ name = 'Microsoft.NETCore.App'; version = $unavailableVersion }) } } "$($unknownRuntime.PublishedDirectory)\$($app.ToLowerInvariant())\GameTrainer.$app.runtimeconfig.json"
        }
        & $script @unknownRuntime | Out-Null
        $unknownInventory = [IO.File]::ReadAllText("$($unknownRuntime.OutputDirectory)\$identity\third-party\dependencies.json") | ConvertFrom-Json
        $unknownPack = @($unknownInventory.packages | Where-Object id -EQ 'Microsoft.NETCore.App.Runtime.win-x64')
        Assert ($unknownPack.Count -eq 1 -and $unknownPack[0].version -eq $unavailableVersion -and
            $unknownPack[0].materialFiles.Count -eq 0) 'published runtime version wins over different restored asset version; no unrelated notices copied'
        Assert (@($unknownInventory.gaps | Where-Object { $_ -match [regex]::Escape($unavailableVersion) }).Count -gt 0) 'unavailable actual runtime material explicitly flagged'
        Write-Host 'PASS runtime version matching: no hardcoded/stale-runtime license substitution; missing material flagged'
        $real = New-Fixture 'trusted-local-demo'
        $real.DemoDirectory = Join-Path $repo 'artifacts'
        $realBefore = Hash-Tree $real.DemoDirectory
        & $script @real | Out-Null
        $realPackage = Join-Path $real.OutputDirectory $identity
        foreach ($seed in 1..5) {
            $relative = "runs\gridworld-random\v1.0-seed-$seed\model.pt"
            Assert ((Get-FileHash -LiteralPath "$($real.DemoDirectory)\$relative").Hash -eq
                (Get-FileHash -LiteralPath "$realPackage\data\$relative").Hash) "real qualified seed $seed copied byte-for-byte"
        }
        Assert ((Hash-Tree $real.DemoDirectory) -eq $realBefore) 'ALL existing demo artifacts unchanged'
        Write-Host 'PASS trusted local v1.0 demo: actual five model copies and unchanged full source artifact hashes'
    }
} finally {
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
}
