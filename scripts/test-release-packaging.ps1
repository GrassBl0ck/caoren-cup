Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
Import-Module (Join-Path $PSScriptRoot 'CaorenRelease.psm1') -Force
$fixture = Resolve-ReleasePath $repo ('release-build/package-tests-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $fixture
$script:passed = 0

function Check([bool]$Condition, [string]$Name) {
    if (-not $Condition) { throw "FAIL: $Name" }
    $script:passed++
    Write-Output "PASS: $Name"
}
function Reject([scriptblock]$Action, [string]$Name) {
    $rejected = $false
    try { $null = & $Action } catch { $rejected = $true }
    Check $rejected $Name
}
function Put([string]$Relative, [string]$Text) {
    $path = Resolve-ReleasePath $fixture $Relative
    $null = New-Item -ItemType Directory -Path (Split-Path -Parent $path) -Force
    [IO.File]::WriteAllText($path, $Text, (New-Object Text.UTF8Encoding($false)))
    return $path
}

$manifest = Read-ServerPackageManifest $repo
$props = [xml](Get-Content -LiteralPath (Join-Path $repo 'Directory.Build.props') -Raw)
$cssApi = $props.Project.PropertyGroup.CounterStrikeSharpApiVersion
$cssRuntime = $manifest.externalComponents | Where-Object name -eq 'CounterStrikeSharp'
Check ($cssApi -and $cssApi -ceq $cssRuntime.referenceVersion) 'CounterStrikeSharp API and server reference versions agree'
Check (@($manifest.externalComponents | Where-Object { !$_.referenceVersion -or $_.status -ne 'prerequisite-not-bundled' }).Count -eq 0) 'External frameworks are versioned but not bundled'

Check (@($manifest.plugins).Count -eq 22) '22 buildable plugin projects and destinations'
$effects = @(Select-ReleaseModules $manifest @('CaotaiCupEffects'))
Check ($effects.Count -eq 1 -and $effects[0].directory -ceq 'CaotaiCupEffects' -and
    $effects[0].project -ceq 'cs/game-plugin/PluginSplit/CaotaiCupEffects/CaotaiCupEffects.csproj') 'Shared effects plugin is installed alongside Core'
$infectionAndBridge = @(Select-ReleaseModules $manifest @('CaotaiCupGamemode_Infection', 'CaotaiCupPlugin'))
Check ($infectionAndBridge.Count -eq 2 -and
    $infectionAndBridge[0].directory -ceq 'CaotaiCupGamemodes/CaotaiCupGamemode_Infection' -and
    $infectionAndBridge[1].directory -ceq 'CaotaiCupWebBridge/CaotaiCupPlugin') 'Infection and the existing bridge retain distinct installation paths'
$infectionFiles = @(Get-InfectionReleaseFiles -RepoRoot $repo -Project $infectionAndBridge[0].project)
Check ($infectionFiles.Count -eq 11 -and $infectionFiles.Relative -ccontains 'LICENSE.SimpleZombieMode.txt') 'Ten stock maps and upstream license'
foreach ($profile in $infectionFiles | Where-Object { $_.Relative.EndsWith('.territory.json') }) {
    $map = (Get-Content -LiteralPath $profile.Source -Raw -Encoding UTF8 | ConvertFrom-Json).map
    Check ($profile.Relative -ceq "maps/$map.territory.json") "Infection profile matches map ID: $map"
}
$infectionStage = Resolve-ReleasePath $fixture 'infection-stage'
$infectionDir = 'addons/counterstrikesharp/plugins/CaotaiCup/' + $infectionAndBridge[0].directory
$infectionRequired = @(Copy-InfectionReleaseFiles -Files $infectionFiles -Stage $infectionStage -PluginDirectory $infectionDir)
Assert-ReleaseTree $infectionStage $infectionRequired
foreach ($file in $infectionFiles) {
    Check ((Get-FileHash -LiteralPath $file.Source).Hash -eq
        (Get-FileHash -LiteralPath (Join-Path $infectionStage "$infectionDir/$($file.Relative)")).Hash) "Infection content retained byte for byte: $($file.Relative)"
}
$null = Put "infection-stage/$infectionDir/maps/de_dust2.nav" 'must not ship'
Reject { Assert-ReleaseTree $infectionStage $infectionRequired } 'original Dust2 NAV blocked from release stage'
$cfgs = @($manifest.plugins | Where-Object { $_.PSObject.Properties['modeConfig'] } | ForEach-Object { $_.modeConfig } | Sort-Object -Unique)
Check (($cfgs -join ',') -eq 'default_ability.cfg,default_chaos.cfg,default_common.cfg,default_competitive.cfg,default_deathmatch.cfg,default_duel.cfg,default_infection.cfg,default_practice.cfg,default_random.cfg,default_rush.cfg,default_unbalanced.cfg,default_warmup.cfg') 'full server package includes every registered mode configuration'
foreach ($cfg in $cfgs) {
    Check (Test-Path -LiteralPath (Join-Path $repo "cs/game-plugin/PluginSplit/CaotaiCupCore/ModeConfigs/$cfg") -PathType Leaf) "mode CFG exists: $cfg"
}
$earlyWaitingCfg = Join-Path $repo 'cs/game-plugin/PluginSplit/CaotaiCupCore/ModeConfigs/waiting_humans_only.cfg'
Check ((@(Get-Content -LiteralPath $earlyWaitingCfg -Encoding UTF8 | Where-Object { $_ -and $_ -notmatch '^//' }) -join ',') -eq 'bot_quota 0,mp_autokick 0,mp_autoteambalance 0') 'early waiting config prevents native bot fill and inactivity kicks'
Check (@($manifest.externalComponents.name) -notcontains 'CS2Snake') 'Snake is maintained and distributed inside CS2MiniGames'
Check (@($manifest.plugins.name) -contains 'CS2-SimpleAdmin') 'The pinned SimpleAdmin fork is built from source'
Check (@($manifest.plugins.name) -contains 'CS2-SimpleAdmin_FunCommands') 'The installed FunCommands module is built from source'
Check (@($manifest.plugins.name) -contains 'CaotaiCupGamemode_Ability') 'The existing Ability mode remains in the server package'
$duelName = 'CaotaiCupGamemode_Duel'
$selected = @(Select-ReleaseModules $manifest @($duelName, 'CS2MiniGames'))
Check ($selected.Count -eq 2 -and $selected[0].name -ceq $duelName -and
    $selected[0].project -ceq 'cs/duel-plugin/CaorenDuel.csproj' -and
    $selected[0].directory -ceq 'CaotaiCupGamemodes/CaotaiCupGamemode_Duel') 'partial selection places Duel alongside other gamemodes'
Reject { Select-ReleaseModules $manifest @('ParticleMenu') } 'paused module cannot be selected'
Reject { Select-ReleaseModules $manifest @('CS2Snake') } 'unsupported external binary cannot be selected'
Reject { Select-ReleaseModules $manifest @($duelName, $duelName) } 'duplicate module selection'
Reject { Resolve-ReleasePath $fixture '../escape' } 'path traversal rejected'
Reject { Resolve-ReleasePath $fixture $repo } 'absolute relative-path input rejected'
foreach ($path in @('.env', '.env.production', 'data/player-preferences.json', 'runtime/identity-store.json',
    'node_modules/private.js', 'data/scores.db-wal', 'data/settings.sqlite', 'a.json.bak-old', 'backup_round001.txt',
    'server_io.py', 'private.key', 'resources/a.vpk', 'maps/de_dust2.nav', 'Diagnostics/a.dll',
    'CaotaiCupDiagnostics.dll', 'CaotaiCupInterfaceProbe.dll', 'friberg-game/a.ts')) {
    Check (-not (Test-ReleaseEntry $path)) ("excluded runtime/private entry: " + $path)
}
Check (Test-ReleaseEntry 'ecosystem.config.cjs.example') 'example config allowed'
Check (Test-ReleaseEntry 'runtimes/linux-x64/native/libe_sqlite3.so') 'native runtime dependency allowed'
Check (Test-ReleaseEntry 'Microsoft.Data.Sqlite.dll') 'SQLite library is not a user database'

$eventsPath = Put 'audio/events.json' '[{"Id":"music.demo","Source":"caotaicup.demo","DefaultVolume":1,"Channel":"Music","Loop":false,"NativeEvent":true}]'
$assetsPath = Put 'audio/assets.json' '[{"Id":"music.demo","DurationSeconds":3,"SoundEvent":"caotaicup.demo","LoopSoundEvent":"caotaicup.demo.loop","Resources":["sounds/demo.vsnd","sounds/demo_loop.vsnd"]}]'
$audio = Read-ReleaseAudioCatalog $eventsPath $assetsPath
Check ($audio.Events.Count -eq 1 -and $audio.Assets.Count -eq 1) 'matched explicit audio catalogs accepted'
$emptyPath = Put 'audio/empty.json' '[]'
Reject { Read-ReleaseAudioCatalog $emptyPath $assetsPath } 'empty catalog cannot replace accepted content'
$wrongPath = Put 'audio/wrong.json' '[{"Id":"music.other","DurationSeconds":3,"SoundEvent":"caotaicup.demo","Resources":["sounds/demo.vsnd","sounds/demo_loop.vsnd"]}]'
Reject { Read-ReleaseAudioCatalog $eventsPath $wrongPath } 'mismatched audio catalogs rejected'
Reject { Read-ReleaseAudioCatalog '' '' } 'audio catalogs require explicit input'
$invalidVolume = Put 'audio/invalid-volume.json' '[{"Id":"music.demo","Source":"caotaicup.demo","DefaultVolume":2,"Channel":"Music","Loop":false,"NativeEvent":true}]'
Reject { Read-ReleaseAudioCatalog $invalidVolume $assetsPath } 'invalid default volume rejected'
$privateSource = Put 'audio/private-source.json' '[{"Id":"music.demo","DurationSeconds":3,"SoundEvent":"caotaicup.demo","LoopSoundEvent":"caotaicup.demo.loop","Resources":["sounds/demo.vsnd","sounds/demo_loop.vsnd"],"SourceFile":"C:/private/audio.ogg"}]'
Reject { Read-ReleaseAudioCatalog $eventsPath $privateSource } 'absolute audio source path rejected'

$boundary = Resolve-ReleasePath $fixture 'boundary'
$null = Put 'boundary/web-command-center/src/server.ts' 'import { registerSteamAuthRoutes } from "./identity/steam-auth-routes";'
$null = Put 'boundary/web-command-center/src/identity/identity-types.ts' 'export type State = "active";'
Reject { Assert-WebReleaseBoundary $boundary 'v1.10.0' } 'deferred Steam server entry blocks v1.10'
$null = Put 'boundary/web-command-center/src/server.ts' 'console.log("existing login");'
$null = Put 'boundary/web-command-center/src/identity/identity-types.ts' 'export type State = "steam_only";'
Reject { Assert-WebReleaseBoundary $boundary 'v1.10.0' } 'deferred identity changes also block v1.10'
$null = Put 'boundary/web-command-center/src/identity/identity-types.ts' 'export type State = "active";'
Assert-WebReleaseBoundary $boundary 'v1.10.0'
Check $true 'clean existing-login fixture accepted'

$coreRoot = Resolve-ReleasePath $repo 'cs/game-plugin/PluginSplit/CaotaiCupCore'
[xml]$coreProject = Get-Content -LiteralPath (Join-Path $coreRoot 'CaotaiCupCore.csproj') -Raw -Encoding UTF8
Check ($coreProject.Project.PropertyGroup.PackageLicenseExpression -ceq 'AGPL-3.0-only') 'core project specifies AGPL v3 only'
$coreNotice = Get-Content -LiteralPath (Join-Path $coreRoot 'README.md') -Raw -Encoding UTF8
Check ($coreNotice.Contains('SPDX-License-Identifier: AGPL-3.0-only')) 'core notice specifies AGPL v3 only'
$defaultLicense = (Get-Content -LiteralPath (Join-Path $repo 'LICENSE') -Raw).Replace("`r", '')
$serverLicense = (Get-Content -LiteralPath (Join-Path $repo 'LICENSES/AGPL-3.0-only.txt') -Raw).Replace("`r", '')
Check ($serverLicense.Contains('GNU AFFERO GENERAL PUBLIC LICENSE') -and $serverLicense.Contains('13. Remote Network Interaction')) 'server license includes AGPL section 13'
Check ($serverLicense -ceq (Get-Content -LiteralPath (Join-Path $coreRoot 'LICENSE') -Raw).Replace("`r", '')) 'core license matches AGPL v3'
foreach ($app in 'desktop-client', 'web-command-center') {
    $metadata = Get-Content -LiteralPath (Join-Path $repo "$app/package.json") -Raw | ConvertFrom-Json -AsHashtable
    $lock = Get-Content -LiteralPath (Join-Path $repo "$app/package-lock.json") -Raw | ConvertFrom-Json -AsHashtable
    $expectedLicense = if ($app -eq 'web-command-center') { 'AGPL-3.0-only' } else { 'GPL-3.0-only' }
    Check ($metadata.license -ceq $expectedLicense -and $lock.packages[''].license -ceq $metadata.license) "$app license and lock metadata"
}
$desktop = Get-Content -LiteralPath (Join-Path $repo 'desktop-client/package.json') -Raw | ConvertFrom-Json
Check ($desktop.build.files -contains 'src/gpl-license.txt' -and $desktop.build.files -contains 'src/legacy-notice.txt') 'desktop bundles license and historic notice'
Check ((Get-Content -LiteralPath (Join-Path $repo 'desktop-client/src/gpl-license.txt') -Raw).Replace("`r", '') -ceq $defaultLicense) 'desktop carries complete GPL'
$coreDir = 'addons/counterstrikesharp/plugins/CaotaiCup/CaotaiCupCore'
$coreStage = Resolve-ReleasePath $fixture "stage/$coreDir"
$corePublish = Resolve-ReleasePath $fixture 'core-publish'
$null = New-Item -ItemType Directory -Path $corePublish
foreach ($file in 'LICENSE', 'README.md') {
    Copy-Item -LiteralPath (Join-Path $coreRoot $file) -Destination $corePublish
}
Copy-ReleasePublishTree $corePublish $coreStage

$null = Put 'publish/Demo.dll' 'fixture DLL'
$null = Put 'publish/Demo.deps.json' '{}'
$null = Put 'publish/CounterStrikeSharp.API.dll' 'must not ship'
$null = Put 'publish/CaotaiCupContracts.dll' 'shared only'
$null = Put 'publish/module-configs/presets.grass.json' '{}'
$null = Put 'publish/data/player-preferences.json' '{"private":true}'
$null = Put 'publish/data/en/skins.json' '[]'
$null = Put 'publish/runtimes/linux-x64/native/libe_sqlite3.so' 'native fixture'
$null = Put 'publish/Database/Migrations/Sqlite/001_CreateTables.sql' 'CREATE TABLE example (id INTEGER);'
$null = Put 'publish/Database/Migrations/Mysql/001_CreateTables.sql' 'CREATE TABLE example (id INT);'
$null = Put 'publish/Database/production-dump.sql' 'not part of the migrations'
$null = Put 'publish/lang/zh-cn.json' '{}'
$null = Put 'publish/lang/zh-Hans.json' '{"sa_title":"管理工具"}'
$null = Put 'publish/lang/zh-Hant-TW.json' '{}'
$null = Put 'publish/lang/credentials.json' '{"private":true}'
$publish = Resolve-ReleasePath $fixture 'publish'
$copy = Resolve-ReleasePath $fixture 'stage/addons/counterstrikesharp/plugins/CaotaiCup/Demo'
Copy-ReleasePublishTree $publish $copy
Check (Test-Path -LiteralPath (Join-Path $copy 'Demo.dll')) 'primary DLL copied'
Check (Test-Path -LiteralPath (Join-Path $copy 'Database/Migrations/Sqlite/001_CreateTables.sql')) 'SQLite migration copied'
Check (Test-Path -LiteralPath (Join-Path $copy 'Database/Migrations/Mysql/001_CreateTables.sql')) 'MySQL migration copied'
Check (-not (Test-Path -LiteralPath (Join-Path $copy 'Database/production-dump.sql'))) 'database export not copied'
Check (Test-Path -LiteralPath (Join-Path $copy 'lang/zh-cn.json')) 'supported localization copied'
Check (Test-Path -LiteralPath (Join-Path $copy 'lang/zh-Hans.json')) 'Simplified Chinese script locale copied'
Check (Test-Path -LiteralPath (Join-Path $copy 'lang/zh-Hant-TW.json')) 'language, script and region locale copied'
Check (-not (Test-Path -LiteralPath (Join-Path $copy 'lang/credentials.json'))) 'non-locale JSON not copied'
foreach ($module in @('CS2-SimpleAdmin', 'CS2-SimpleAdmin_FunCommands')) {
    $lang = Resolve-ReleasePath $repo "cs/admin-plugin/$module/lang"
    $english = Get-Content -LiteralPath (Join-Path $lang 'en.json') -Raw -Encoding UTF8 | ConvertFrom-Json -AsHashtable
    $chinese = Get-Content -LiteralPath (Join-Path $lang 'zh-Hans.json') -Raw -Encoding UTF8 | ConvertFrom-Json -AsHashtable
    $missing = @($english.Keys | Where-Object { -not $chinese.Contains($_) -or [string]::IsNullOrWhiteSpace($chinese[$_]) })
    Check ($missing.Count -eq 0) "$module Simplified Chinese covers every default message"
}
Check (-not (Test-Path -LiteralPath (Join-Path $copy 'CounterStrikeSharp.API.dll'))) 'framework API omitted'
Check (-not (Test-Path -LiteralPath (Join-Path $copy 'CaotaiCupContracts.dll'))) 'shared contract not duplicated'
Check (-not (Test-Path -LiteralPath (Join-Path $copy 'module-configs'))) 'default config not installed over runtime data'
Check (-not (Test-Path -LiteralPath (Join-Path $copy 'data/player-preferences.json'))) 'personal preferences not copied'
Check (Test-Path -LiteralPath (Join-Path $copy 'runtimes/linux-x64/native/libe_sqlite3.so')) 'native dependency copied'
Check (Test-Path -LiteralPath (Join-Path $copy 'data/en/skins.json')) 'item data copied'

$null = Put 'boundary/web-command-center/package.json' '{}'
$null = Put 'boundary/web-command-center/.env' 'must-not-ship'
$null = Put 'boundary/web-command-center/public/index.html' '<html>fixture</html>'
$null = Put 'boundary/web-command-center/src/fixtures/authoritative-round-telemetry.json' '{"fixture":true}'
$null = Put 'boundary/web-command-center/src/ability-catalog-contract.json' '{}'
$null = Put 'boundary/web-command-center/src/identity/test-account-helper.ts' 'test account helper'
$null = Put 'boundary/web-command-center/src/identity/private-store-files.ts' 'runtime storage helper'
$null = Put 'boundary/web-command-center/docs/ability-bp-manual-test.md' 'historical test record'
$null = Put 'boundary/web-command-center/docs/ability-v223-integration.md' 'integration guide'
$null = Put 'boundary/web-command-center/public/index.html.bak-old' 'must-not-ship'
$null = Put 'boundary/web-command-center/node_modules/private.txt' 'must-not-ship'
$null = Put 'boundary/cs/web-bridge/CaotaiCupPlugin/secret.dll' 'separate server package'
$null = Put 'boundary/cs/game-plugin/PluginSplit/CaotaiCupQOLs/CaorenWeaponPaints/data/skin-rarities.json' '{}'
$null = Put 'boundary/cs/game-plugin/PluginSplit/CaotaiCupQOLs/CaorenWeaponPaints/LICENSE' 'fixture license'
$null = Put 'boundary/cs/game-plugin/PluginSplit/CaotaiCupQOLs/CaorenWeaponPaints/UPSTREAM.md' 'fixture upstream'
$null = Put 'boundary/web-command-center/public/stats-copy.json' '{"sample":true}'
$null = Put 'boundary/web-command-center/public/identity-store.previous.json' '{"sample":true}'
git -C $boundary init --quiet
if ($LASTEXITCODE -ne 0) { throw 'Git fixture setup failed' }
git -c core.autocrlf=false -C $boundary add -- web-command-center/package.json web-command-center/public/index.html web-command-center/src web-command-center/docs cs/game-plugin/PluginSplit/CaotaiCupQOLs/CaorenWeaponPaints
if ($LASTEXITCODE -ne 0) { throw 'Git fixture add failed' }
git -c user.name=Fixture -c user.email=fixture@example.test -c commit.gpgSign=false -C $boundary commit --quiet -m 'release fixture'
if ($LASTEXITCODE -ne 0) { throw 'Git fixture commit failed' }
Assert-ServerReleaseSource $boundary
$null = Put 'boundary/cs/hidden/LocalExtra.cs' '// local candidate'
Reject { Assert-ServerReleaseSource $boundary } 'untracked server source is rejected before compilation'
$webStage = Resolve-ReleasePath $fixture 'web-stage'
Copy-ReleaseWebTree $boundary $webStage 'v1.10.0'
Check (-not (Test-Path -LiteralPath (Join-Path $webStage '.env'))) 'web production environment excluded'
Check (-not (Test-Path -LiteralPath (Join-Path $webStage 'public/stats-copy.json'))) 'untracked web export excluded'
Check (-not (Test-ReleaseEntry 'public/identity-store.previous.json')) 'previous account snapshot forbidden'
Check (-not (Test-Path -LiteralPath (Join-Path $webStage 'public/identity-store.previous.json'))) 'web backup excluded'
Check (-not (Test-Path -LiteralPath (Join-Path $webStage 'CaotaiCupPlugin'))) 'bridge not duplicated in web ZIP'
Check (-not (Test-Path -LiteralPath (Join-Path $webStage 'node_modules'))) 'web node_modules excluded'
Check (Test-Path -LiteralPath (Join-Path $webStage 'weaponpaints-data/LICENSE')) 'web data retains component license'
Check (-not (Test-Path -LiteralPath (Join-Path $webStage 'src/fixtures/authoritative-round-telemetry.json')) -and
    (Test-Path -LiteralPath (Join-Path $webStage 'src/ability-catalog-contract.json'))) 'web excludes test telemetry but keeps the ability contract'
Check (-not (Test-Path -LiteralPath (Join-Path $webStage 'src/identity/test-account-helper.ts')) -and
    (Test-Path -LiteralPath (Join-Path $webStage 'src/identity/private-store-files.ts'))) 'web excludes the test account helper but keeps runtime storage'
Check (-not (Test-Path -LiteralPath (Join-Path $webStage 'docs/ability-bp-manual-test.md')) -and
    (Test-Path -LiteralPath (Join-Path $webStage 'docs/ability-v223-integration.md'))) 'web excludes historical test notes but keeps the integration guide'

$null = Put 'stage/安装说明.txt' 'Unicode ZIP paths preserved'
$stage = Resolve-ReleasePath $fixture 'stage'
$guideManifest = Get-Content -LiteralPath (Join-Path $repo 'scripts/deployment-guide-manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$validateStage = Join-Path $fixture 'validate-only-guide'
Copy-DeploymentGuide -RepoRoot $repo -Stage $validateStage -Version 'v0.0.0' -ValidateOnly
Check (-not (Test-Path -LiteralPath $validateStage)) 'guide validation creates no stage'
Copy-DeploymentGuide -RepoRoot $repo -Stage $stage -Version 'v0.0.0'
$guideHome = Join-Path $stage 'guide/docs/deployment/README.md'
Check (Test-Path -LiteralPath $guideHome) 'full deployment guide collected'
Check ((Get-Content -LiteralPath (Join-Path $stage 'INSTALL.md') -Raw -Encoding UTF8).Contains('(guide/docs/deployment/README.md)')) 'package INSTALL points to offline guide'
$csGuide = Get-Content -LiteralPath (Join-Path $stage 'guide/docs/deployment/04-cs.md') -Raw -Encoding UTF8
Check ($csGuide.Contains('/blob/v0.0.0/cs/game-plugin/Features/HeadSizeFeature.cs')) 'unbundled source points to the exact release tag'
$guideFiles = @(Get-ChildItem -LiteralPath (Join-Path $stage 'guide') -File -Recurse)
Check ($guideFiles.Count -eq @($guideManifest.files).Count) 'only explicit public documentation selected'
Reject { Copy-DeploymentGuide -RepoRoot $repo -Stage $stage -Version 'v0.0.0' } 'guide collection refuses existing output'
$invalidGuideManifest = '{"schemaVersion":1,"entryPoint":".env","files":[".env"],"installationSources":[".env"]}'
$null = Put 'invalid-guide/scripts/deployment-guide-manifest.json' $invalidGuideManifest
Reject { Copy-DeploymentGuide -RepoRoot (Join-Path $fixture 'invalid-guide') -Version 'v0.0.0' -InstallationSource '.env' -ValidateOnly } 'private guide manifest input rejected'
Assert-ReleaseTree $stage @('addons/counterstrikesharp/plugins/CaotaiCup/Demo/Demo.dll')
Reject { Assert-ReleaseTree $stage @('missing.dll') } 'missing primary entry rejected'
Write-ReleaseFileManifest $stage 'v0.0.0' @('Demo') @()
$zipRelative = $fixture.Substring($repo.Length).TrimStart('\', '/').Replace('\', '/') + '/fixture.zip'
$result = New-PortableReleaseZip $repo $stage $zipRelative
$zip = [IO.Compression.ZipFile]::OpenRead($result.Path)
try {
    $names = @($zip.Entries.FullName)
    foreach ($file in 'LICENSE', 'README.md') {
        $entry = $zip.GetEntry("$coreDir/$file")
        $stream = $entry.Open()
        try { $hash = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash }
        finally { $stream.Dispose() }
        Check ($hash -eq (Get-FileHash -LiteralPath (Join-Path $coreRoot $file)).Hash) "core $file preserved in ZIP"
    }
    Check ($names -contains '安装说明.txt') 'Unicode ZIP entry round trip'
    Check ($names -contains 'addons/counterstrikesharp/plugins/CaotaiCup/Demo/Demo.dll') 'ZIP nested installation tree preserved'
    $entry = $zip.GetEntry('package-manifest.json')
    $reader = New-Object IO.StreamReader($entry.Open(), [Text.Encoding]::UTF8)
    try { $text = $reader.ReadToEnd() } finally { $reader.Dispose() }
    Check (-not $text.Contains($repo) -and -not $text.Contains($fixture)) 'file manifest contains no private absolute paths'
    $packageManifest = $text | ConvertFrom-Json
    $guideRow = @($packageManifest.files | Where-Object { $_.path -eq 'guide/docs/deployment/README.md' })
    Check ($guideRow.Count -eq 1) 'guide included in package manifest'
    Check ($guideRow[0].sha256 -eq (Get-FileHash -LiteralPath $guideHome -Algorithm SHA256).Hash.ToLowerInvariant()) 'guide SHA256 matches packaged content'
    Check ($names -contains 'guide/docs/deployment/README.md') 'guide included in ZIP'
} finally { $zip.Dispose() }
Reject { New-PortableReleaseZip $repo $stage $zipRelative } 'existing ZIP cannot be overwritten'
Check ($result.SHA256.Length -eq 64) 'ZIP SHA256 provided'
Write-Output "Passed: $script:passed checks. Fixture retained inside ignored release-build for inspection."
