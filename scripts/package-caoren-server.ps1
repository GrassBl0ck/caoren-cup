[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][ValidatePattern('^v\d+\.\d+\.\d+$')][string]$Version,
    [string[]]$Modules = @(),
    [string]$AudioEventsPath,
    [string]$AudioAssetsPath,
    [switch]$RetainPerformanceCalls,
    [switch]$ValidateOnly,
    [string]$InfectionSelectorAssetPath,
    [string]$InfectionSelectorSourcePath,
    [string]$InfectionSelectorReceiptPath
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
Import-Module (Join-Path $PSScriptRoot 'CaorenRelease.psm1') -Force
$manifest = Read-ServerPackageManifest $repoRoot
$plugins = @(Select-ReleaseModules $manifest $Modules)
Copy-DeploymentGuide -RepoRoot $repoRoot -Version $Version -ValidateOnly
$hasAudio = 'CaorenCupQOL_PlaySound' -in @($plugins.name)
$hasFunCommands = 'CaorenCupFunCommands' -in @($plugins.name)
$adminPlugins = @('CS2-SimpleAdmin', 'CS2-SimpleAdmin_FunCommands')
$needsAdminApi = @($plugins | Where-Object { $_.name -in $adminPlugins }).Count -gt 0
$infection = @($plugins | Where-Object { $_.name -ceq 'CaorenCupGamemode_Infection' })
$hasInfection = $infection.Count -gt 0
$infectionFiles = @()
$selectorPath = $null
$selector = $null
if ($hasInfection) {
    if ([version]$Version.Substring(1) -lt [version]'2.8.1') {
        throw 'Infection is only packaged from v2.8.1 onward. Use the original release checkout for older packages.'
    }
    if (-not $infection[0].PSObject.Properties['selectorAsset'] -or
        $infection[0].selectorAsset -isnot [string] -or
        $infection[0].selectorAsset -cne 'maps/scripts/caoren_infection_select_rifle.vjs_c') {
        throw 'Infection selectorAsset must use its canonical game/csgo-relative path.'
    }
    $selectorPath = $infection[0].selectorAsset
    $selectorGuide = Get-Content -LiteralPath (Resolve-ReleasePath $repoRoot 'docs/infection-selector-installation.md') -Raw -Encoding UTF8
    if ([string]::IsNullOrWhiteSpace($selectorGuide)) { throw 'Missing or empty Infection selector installation instructions.' }
    if ($ValidateOnly) {
        $infectionFiles = @(Get-InfectionReleaseFiles -RepoRoot $repoRoot -Project $infection[0].project)
        if ($InfectionSelectorAssetPath -or $InfectionSelectorSourcePath -or $InfectionSelectorReceiptPath) {
            $null = Read-InfectionSelectorAsset $InfectionSelectorAssetPath $InfectionSelectorSourcePath $InfectionSelectorReceiptPath
        }
    }
}
# Even a partial Infection update ships the existing shared Contracts assembly in its one canonical path.
$needsContracts = $hasInfection
foreach ($plugin in $plugins) {
    [xml]$project = Get-Content -LiteralPath (Resolve-ReleasePath $repoRoot $plugin.project) -Raw -Encoding UTF8
    if ($project.SelectNodes('//ProjectReference') | Where-Object { $_.Include -match 'CaorenCupContracts\.csproj$' }) {
        $needsContracts = $true
    }
}
if ($AudioEventsPath -or $AudioAssetsPath) { $null = Read-ReleaseAudioCatalog $AudioEventsPath $AudioAssetsPath }
if ($ValidateOnly) {
    $validation = [ordered]@{
        Mode = 'Manifest validation only; no build or ZIP'
        PluginCount = $plugins.Count
        Plugins = @($plugins.name)
        NeedsContracts = $needsContracts
        InfectionRequiredContent = @($infectionFiles | ForEach-Object { $_.Relative })
        NeedsAdminApi = $needsAdminApi
        RequiresExplicitAudioCatalogs = $hasAudio
        RequiresPerformanceCallApproval = $hasFunCommands
        ExternalComponents = $manifest.externalComponents
    }
    if ($hasInfection) {
        $validation.InfectionSelectorAsset = $selectorPath
        $validation.RequiredInfectionSelectorParameters = @('-InfectionSelectorAssetPath', '-InfectionSelectorSourcePath', '-InfectionSelectorReceiptPath')
    }
    [pscustomobject]$validation | ConvertTo-Json -Depth 6
    exit 0
}
if ($hasFunCommands -and -not $RetainPerformanceCalls) {
    throw 'FunCommands retains performance call sites. Obtain user approval before passing -RetainPerformanceCalls; Diagnostics itself is excluded.'
}
if ($hasAudio) { $null = Read-ReleaseAudioCatalog $AudioEventsPath $AudioAssetsPath }
Assert-ServerReleaseSource $repoRoot
if ($hasInfection) {
    $infectionFiles = @(Get-InfectionReleaseFiles -RepoRoot $repoRoot -Project $infection[0].project -RequireTracked)
    $selector = Read-InfectionSelectorAsset $InfectionSelectorAssetPath $InfectionSelectorSourcePath $InfectionSelectorReceiptPath
}
$partial = $Modules.Count -gt 0
$label = if ($partial) { '局部更新' } else { '服务器插件合集' }
$baseName = if ($partial) { 'CaorenCupUpdate-' + ($Modules -join '+') } else { 'CaorenCupServer' }
$zipRelative = "release-output/$baseName-$label-$Version.zip"
if (Test-Path -LiteralPath (Resolve-ReleasePath $repoRoot $zipRelative)) { throw 'Package already exists; do not overwrite' }
if ('CS2MiniGames' -in @($plugins.name)) {
    # Retain the existing mini-games test gate when moving its ZIP into the new scheme.
    & dotnet test (Resolve-ReleasePath $repoRoot 'cs/mini-games-plugin/CS2MiniGames.sln') -c Release --no-restore --verbosity quiet
    if ($LASTEXITCODE -ne 0) { throw 'Mini-games package tests failed' }
}
# A public DLL can contain the local checkout path even if its PDB is omitted.
# Keep portable symbols, but fail before staging a build that ignored PathMap.
function Assert-PortableDebugPath([string]$Assembly) {
    $stream = [IO.File]::OpenRead($Assembly)
    try {
        $pe = [Reflection.PortableExecutable.PEReader]::new($stream)
        try {
            foreach ($entry in $pe.ReadDebugDirectory()) {
                if ($entry.Type -ne 'CodeView') { continue }
                $path = $pe.ReadCodeViewDebugDirectoryData($entry).Path.Replace('\', '/')
                if ($path.Contains('/') -and -not $path.StartsWith('/_/caoren-cup/', [StringComparison]::Ordinal)) {
                    throw "Local debug path in $([IO.Path]::GetFileName($Assembly)). Rebuild the release with PathMap."
                }
            }
        } finally { $pe.Dispose() }
    } finally { $stream.Dispose() }
}

$releaseOptions = @('-c', 'Release', '--no-restore', '-warnaserror', "-p:PathMap=$repoRoot=/_/caoren-cup")
$buildRoot = Resolve-ReleasePath $repoRoot ('release-build/server-package-' + [Guid]::NewGuid().ToString('N'))
$stage = Join-Path $buildRoot 'stage'
$null = New-Item -ItemType Directory -Path $stage -Force
$required = @()

foreach ($plugin in $plugins) {
    $publish = Join-Path $buildRoot ('publish/' + $plugin.name)
    & dotnet publish (Resolve-ReleasePath $repoRoot $plugin.project) @releaseOptions -p:EnableMenuDevelopmentControls=false -p:EnableAudioCapabilityProbe=false -o $publish
    if ($LASTEXITCODE -ne 0) { throw "Publish failed: $($plugin.name). Restore dependencies separately before retrying." }
    Assert-PortableDebugPath (Join-Path $publish ($plugin.name + '.dll'))
    $relative = 'addons/counterstrikesharp/plugins/CaorenCup/' + $plugin.directory
    $destination = Resolve-ReleasePath $stage $relative
    Copy-ReleasePublishTree $publish $destination
    $required += "$relative/$($plugin.name).dll", "$relative/$($plugin.name).deps.json"
    if ($plugin.name -eq 'CaorenCupCore') {
        $required += "$relative/LICENSE", "$relative/README.md"
    }
    if ($plugin.name -eq 'CaorenCupGamemode_Infection') {
        $required += @(Copy-InfectionReleaseFiles -Files $infectionFiles -Stage $stage -PluginDirectory $relative)
    }
    if ($plugin.name -eq 'CaorenCupGamemode_Chaos') {
        Copy-Item -LiteralPath (Join-Path $publish 'chaos-pool.json') -Destination (Join-Path $destination 'chaos-pool.json')
        $required += "$relative/chaos-pool.json"
    }
    if ($plugin.name -eq 'CaorenCupGamemode_Random') {
        Copy-Item -LiteralPath (Join-Path $publish 'catalog-source.json') -Destination (Join-Path $destination 'catalog-source.json')
        $required += "$relative/native/libcaorencup_engine.so", "$relative/catalog-source.json"
    }
    if ($plugin.name -eq 'CaorenWeaponPaints') {
        $required += "$relative/LICENSE", "$relative/UPSTREAM.md", "$relative/MySqlConnector.dll", "$relative/data/skin-rarities.json"
        $gamedata = Resolve-ReleasePath $stage 'addons/counterstrikesharp/gamedata/weaponpaints.json'
        $null = New-Item -ItemType Directory -Path (Split-Path -Parent $gamedata) -Force
        Copy-Item -LiteralPath (Resolve-ReleasePath $repoRoot 'cs/game-plugin/PluginSplit/CaorenCupQOLs/CaorenWeaponPaints/gamedata/weaponpaints.json') -Destination $gamedata
        $required += 'addons/counterstrikesharp/gamedata/weaponpaints.json'
    }
    if ($plugin.name -eq 'CS2MiniGames') {
        Copy-Item -LiteralPath (Resolve-ReleasePath $repoRoot 'cs/mini-games-plugin/LICENSE') -Destination (Join-Path $destination 'LICENSE')
        Copy-Item -LiteralPath (Resolve-ReleasePath $repoRoot 'cs/mini-games-plugin/UPSTREAM-CS2SNAKE.md') -Destination (Join-Path $destination 'UPSTREAM-CS2SNAKE.md')
        & (Resolve-ReleasePath $repoRoot 'cs/mini-games-plugin/scripts/Verify-Package.ps1') -OutputPath $destination
        if (-not $?) { throw 'Existing mini-games package verification failed' }
        $required += "$relative/LICENSE", "$relative/UPSTREAM-CS2SNAKE.md", "$relative/Microsoft.Data.Sqlite.dll", "$relative/runtimes/linux-x64/native/libe_sqlite3.so"
    }
    if ($plugin.name -eq 'CS2-SimpleAdmin') {
        foreach ($item in @(Get-ChildItem -LiteralPath (Join-Path $publish 'Database/Migrations') -Recurse -File -Filter '*.sql')) {
            $migration = $item.FullName.Substring($publish.Length).TrimStart('\', '/').Replace('\', '/')
            $required += "$relative/$migration"
        }
        $required += "$relative/Database/Migrations/Mysql/001_CreateTables.sql",
            "$relative/Database/Migrations/Sqlite/001_CreateTables.sql",
            "$relative/runtimes/linux-x64/native/libe_sqlite3.so"
    }
    if ($plugin.name -in $adminPlugins) {
        $required += "$relative/lang/en.json", "$relative/lang/zh-Hans.json"
        foreach ($file in 'LICENSE', 'UPSTREAM.md') {
            Copy-Item -LiteralPath (Resolve-ReleasePath $repoRoot "cs/admin-plugin/$file") -Destination (Join-Path $destination $file)
            $required += "$relative/$file"
        }
    }
}
$modeConfigs = @($plugins | Where-Object { $_.PSObject.Properties['modeConfig'] } | ForEach-Object { $_.modeConfig })
if ('CaorenCupPlugin' -in @($plugins.name)) { $modeConfigs += 'default_competitive.cfg', 'default_ability.cfg' }
if ($modeConfigs.Count) { $modeConfigs += 'default_common.cfg' }
if ('CaorenCupCore' -in @($plugins.name)) { $modeConfigs += 'waiting_humans_only.cfg' }
if ($modeConfigs.Count) {
    $cfgRoot = Resolve-ReleasePath $repoRoot 'cs/game-plugin/PluginSplit/CaorenCupCore/ModeConfigs'
    $target = Resolve-ReleasePath $stage 'cfg/grass'
    $null = New-Item -ItemType Directory -Path $target -Force
    foreach ($name in ($modeConfigs | Sort-Object -Unique)) {
        Copy-Item -LiteralPath (Join-Path $cfgRoot $name) -Destination $target
        $required += "cfg/grass/$name"
    }
}
if ($needsContracts) {
    $publish = Join-Path $buildRoot 'contracts-publish'
    & dotnet publish (Resolve-ReleasePath $repoRoot $manifest.contracts.project) @releaseOptions -o $publish
    if ($LASTEXITCODE -ne 0) { throw 'Contracts publish failed' }
    Assert-PortableDebugPath (Join-Path $publish 'CaorenCupContracts.dll')
    $relative = 'addons/counterstrikesharp/shared/CaorenCupContracts/CaorenCupContracts.dll'
    $destination = Resolve-ReleasePath $stage $relative
    $null = New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force
    Copy-Item -LiteralPath (Join-Path $publish 'CaorenCupContracts.dll') -Destination $destination
    $required += $relative
}
if ($needsAdminApi) {
    $adminPublish = Join-Path $buildRoot 'admin-api-publish'
    & dotnet publish (Resolve-ReleasePath $repoRoot $manifest.adminApi.project) @releaseOptions -o $adminPublish
    if ($LASTEXITCODE -ne 0) { throw 'Administrator API publish failed' }
    Assert-PortableDebugPath (Join-Path $adminPublish 'CS2-SimpleAdminApi.dll')
    $relative = 'addons/counterstrikesharp/shared/CS2-SimpleAdminApi/CS2-SimpleAdminApi.dll'
    $destination = Resolve-ReleasePath $stage $relative
    $null = New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force
    Copy-Item -LiteralPath (Join-Path $adminPublish 'CS2-SimpleAdminApi.dll') -Destination $destination
    $required += $relative
}
if ($hasAudio) {
    $audioDir = Resolve-ReleasePath $stage 'addons/counterstrikesharp/plugins/CaorenCup/CaorenCupQOLs/CaorenCupQOL_PlaySound'
    Copy-Item -LiteralPath $AudioEventsPath -Destination (Join-Path $audioDir 'audio-events.json')
    Copy-Item -LiteralPath $AudioAssetsPath -Destination (Join-Path $audioDir 'audio-assets.json')
    $required += 'addons/counterstrikesharp/plugins/CaorenCup/CaorenCupQOLs/CaorenCupQOL_PlaySound/audio-events.json'
    $required += 'addons/counterstrikesharp/plugins/CaorenCup/CaorenCupQOLs/CaorenCupQOL_PlaySound/audio-assets.json'
}
if ($hasFunCommands) {
    $example = Resolve-ReleasePath $stage 'examples/module-configs/presets.grass.json'
    $null = New-Item -ItemType Directory -Path (Split-Path -Parent $example) -Force
    Copy-Item -LiteralPath (Resolve-ReleasePath $repoRoot 'cs/game-plugin/module-configs/presets.grass.json') -Destination $example
}
if ('CaorenCupGamemode_RUSH' -in @($plugins.name)) {
    $assetRoot = 'cs/game-plugin/PluginSplit/CaorenCupGamemode_RUSH/AssetTools/'
    foreach ($relative in @('README.md', 'addoninfo.txt', 'build_neutral_decider.py', 'VpkPack/Program.cs', 'VpkPack/VpkPack.csproj')) {
        $target = Resolve-ReleasePath $stage ('tools/rush/' + $relative)
        $null = New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force
        Copy-Item -LiteralPath (Resolve-ReleasePath $repoRoot ($assetRoot + $relative)) -Destination $target
    }
}
$licenses = Resolve-ReleasePath $stage 'licenses'
if ('CaorenCupPlugin' -in @($plugins.name)) {
    $bridgeExample = Resolve-ReleasePath $stage 'examples/web-bridge/caoren_config.example.json'
    $null = New-Item -ItemType Directory -Path (Split-Path -Parent $bridgeExample) -Force
    Copy-Item -LiteralPath (Join-Path $repoRoot 'cs/web-bridge/CaorenCupPlugin/caoren_config.example.json') -Destination $bridgeExample
}
$null = New-Item -ItemType Directory -Path $licenses -Force
Copy-Item -LiteralPath (Resolve-ReleasePath $repoRoot 'LICENSES/AGPL-3.0-only.txt') -Destination (Join-Path $licenses 'CaorenCup-AGPL-3.0-only.txt')
Copy-Item -LiteralPath (Resolve-ReleasePath $repoRoot 'LICENSE') -Destination (Join-Path $licenses 'CaorenCup-GPL-3.0-only.txt')
Copy-Item -LiteralPath (Resolve-ReleasePath $repoRoot 'LICENSES/Legacy-MIT.txt') -Destination (Join-Path $licenses 'Legacy-MIT.txt')
$required += 'licenses/CaorenCup-AGPL-3.0-only.txt', 'licenses/CaorenCup-GPL-3.0-only.txt', 'licenses/Legacy-MIT.txt', 'SOURCE.md'
Copy-DeploymentGuide -RepoRoot $repoRoot -Stage $stage -Version $Version
$sourceText = "Source repository: https://github.com/GrassBl0ck/caoren-cup" + [Environment]::NewLine +
    "Release tag: $Version (verify the published tag before distribution)." + [Environment]::NewLine +
    "First-party CS server plugins and native components: AGPL-3.0-only. ModeConfigs/ and CaorenCupContracts: GPL-3.0-only. Modified AGPL services must prominently offer all remote users free access to the corresponding source of the running version." + [Environment]::NewLine +
    "Download the corresponding source and build files: https://github.com/GrassBl0ck/caoren-cup/archive/refs/tags/$Version.zip" + [Environment]::NewLine +
    "GPL-3.0 components, when included: cs/admin-plugin/; cs/mini-games-plugin/; cs/game-plugin/PluginSplit/CaorenCupQOLs/CaorenWeaponPaints/." + [Environment]::NewLine +
    "Corresponding source must be available at the release tag; each component retains its own license."
if ('CaorenCupCore' -in @($plugins.name)) {
    $sourceText += [Environment]::NewLine +
        "CaorenCupCore.dll (AGPL-3.0-only): cs/game-plugin/PluginSplit/CaorenCupCore/."
}
if ($hasInfection) {
    # Only packages carrying the selector receive its installation section.
    Add-Content -LiteralPath (Join-Path $stage 'INSTALL.md') -Encoding UTF8 -NoNewline -Value ("`n" + $selectorGuide.TrimEnd() + "`n")
    $sourceText += [Environment]::NewLine + 'SimpleZombieMode (MIT): retain the upstream notice in addons/counterstrikesharp/plugins/CaorenCup/CaorenCupGamemodes/CaorenCupGamemode_Infection/LICENSE.SimpleZombieMode.txt; do not load the original plugin alongside it.'
}
[IO.File]::WriteAllText((Join-Path $stage 'SOURCE.md'), $sourceText, (New-Object Text.UTF8Encoding($false)))
$contracts = @(Get-ChildItem -LiteralPath $stage -File -Recurse -Filter 'CaorenCupContracts.dll')
if ($contracts.Count -ne [int]$needsContracts) { throw 'Contracts must be shared exactly once when required' }
$adminApis = @(Get-ChildItem -LiteralPath $stage -File -Recurse -Filter 'CS2-SimpleAdminApi.dll')
if ($adminApis.Count -ne [int]$needsAdminApi) { throw 'Administrator API must be shared exactly once when required' }
$oldDll = Join-Path $stage 'addons/counterstrikesharp/plugins/CaorenCup/CaorenCup.dll'
if (Test-Path -LiteralPath $oldDll) { throw 'Old umbrella DLL would block nested plugin discovery' }
$selectorMetadata = $null
if ($hasInfection) {
    # A server loose asset: stage just this file at the game/csgo-relative ZIP root, not in the plugin tree.
    $target = Resolve-ReleasePath $stage $selectorPath
    $null = New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force
    Copy-Item -LiteralPath $selector.AssetPath -Destination $target
    $required += $selectorPath
    $selectorMetadata = @{ path = $selectorPath; sourceSha256 = $selector.SourceSha256; compiledSha256 = $selector.CompiledSha256 }
}
Assert-ReleaseTree $stage $required
Write-ReleaseFileManifest $stage $Version @($plugins.name) $manifest.externalComponents -InfectionSelector $selectorMetadata
$result = New-PortableReleaseZip $repoRoot $stage $zipRelative
Write-Output "Created: $($result.Path)"
Write-Output "SHA256: $($result.SHA256)"
Write-Output "Primary plugin count: $($plugins.Count); Snake is provided by CS2MiniGames when selected."
Write-Output 'No upload, deployment, Git operation or Workshop submission was performed.'
