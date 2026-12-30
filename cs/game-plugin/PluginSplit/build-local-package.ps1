# 仅生成本地检查包，不上传、不覆盖服务器文件。
param([string]$Configuration = 'Release')

$ErrorActionPreference = 'Stop'
$splitDir = [IO.Path]::GetFullPath($PSScriptRoot)
$gameDir = [IO.Path]::GetFullPath((Join-Path $splitDir '..'))
$solution = Join-Path $gameDir 'CaotaiCup.sln'
$outputRoot = Join-Path $splitDir ('bin\local-package-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))

if (-not $outputRoot.StartsWith($splitDir + [IO.Path]::DirectorySeparatorChar,
        [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Package path outside PluginSplit'
}
if (Test-Path -LiteralPath $outputRoot) { throw 'Package target already exists' }

& dotnet build $solution -c $Configuration
if ($LASTEXITCODE -ne 0) { throw 'Solution build failed' }

$adminConsoleSource = 'PluginSplit\CaotaiCupQOLs\CaotaiCupAdminConsole'
& dotnet build (Join-Path $gameDir "$adminConsoleSource\CaotaiCupAdminConsole.csproj") -c $Configuration
if ($LASTEXITCODE -ne 0) { throw 'Admin console build failed' }

$duelSource = '..\duel-plugin'
& dotnet build (Join-Path $gameDir "$duelSource\CaorenDuel.csproj") -c $Configuration
if ($LASTEXITCODE -ne 0) { throw 'Duel build failed' }

$cfgTarget = Join-Path $outputRoot 'cfg/grass'
$null = New-Item -ItemType Directory -Path $cfgTarget -Force
$manifest = Get-Content -LiteralPath (Join-Path $splitDir '../../../scripts/server-package-manifest.json') -Raw -Encoding utf8 | ConvertFrom-Json
$modeConfigs = $manifest.plugins | Where-Object { $_.PSObject.Properties['modeConfig'] } | ForEach-Object { $_.modeConfig }
foreach ($name in ($modeConfigs | Sort-Object -Unique)) {
    Copy-Item -LiteralPath (Join-Path $splitDir "CaotaiCupCore/ModeConfigs/$name") -Destination $cfgTarget
}

$base = Join-Path $outputRoot 'addons\counterstrikesharp'
$group = Join-Path $base 'plugins\CaotaiCup'
$projects = @(
    @{ Name = 'CaotaiCupCore'; Source = 'PluginSplit\CaotaiCupCore'; Subdir = 'CaotaiCupCore' },
    @{ Name = 'CaotaiCupEffects'; Source = 'PluginSplit\CaotaiCupEffects'; Subdir = 'CaotaiCupEffects' },
    @{ Name = 'CaotaiCupFunCommands'; Source = '.'; Subdir = 'CaotaiCupFunCommands' },
    @{ Name = 'CaotaiCupInGameMenu'; Source = 'PluginSplit\CaotaiCupInGameMenu'; Subdir = 'CaotaiCupInGameMenu' },
    @{ Name = 'CaotaiCupGamemode_Competitive'; Source = 'PluginSplit\CaotaiCupGamemode_Competitive'; Subdir = 'CaotaiCupGamemodes\CaotaiCupGamemode_Competitive' },
    @{ Name = 'CaotaiCupGamemode_Unbalanced'; Source = 'PluginSplit\CaotaiCupGamemode_Unbalanced'; Subdir = 'CaotaiCupGamemodes\CaotaiCupGamemode_Unbalanced' },
    @{ Name = 'CaotaiCupGamemode_Random'; Source = 'PluginSplit\CaotaiCupGamemode_Random'; Subdir = 'CaotaiCupGamemodes\CaotaiCupGamemode_Random' },
    @{ Name = 'CaotaiCupGamemode_Chaos'; Source = 'PluginSplit\CaotaiCupGamemode_Chaos'; Subdir = 'CaotaiCupGamemodes\CaotaiCupGamemode_Chaos' },
    @{ Name = 'CaotaiCupGamemode_RUSH'; Source = 'PluginSplit\CaotaiCupGamemode_RUSH'; Subdir = 'CaotaiCupGamemodes\CaotaiCupGamemode_RUSH' },
    @{ Name = 'CaotaiCupGamemode_Ability'; Source = 'PluginSplit\CaotaiCupGamemode_Ability'; Subdir = 'CaotaiCupGamemodes\CaotaiCupGamemode_Ability' },
    @{ Name = 'CaotaiCupGamemode_Duel'; Source = $duelSource; Subdir = 'CaotaiCupGamemodes\CaotaiCupGamemode_Duel' },
    @{ Name = 'CaotaiCupQOL_PlaySound'; Source = 'PluginSplit\CaotaiCupQOL_PlaySound'; Subdir = 'CaotaiCupQOLs\CaotaiCupQOL_PlaySound' },
    @{ Name = 'CaotaiCupAdminConsole'; Source = $adminConsoleSource; Subdir = 'CaotaiCupQOLs\CaotaiCupAdminConsole' },
    @{ Name = 'CaotaiCupQOL_SimpleHP'; Source = 'PluginSplit\CaotaiCupQOL_SimpleHP'; Subdir = 'CaotaiCupQOLs\CaotaiCupQOL_SimpleHP' }
)

foreach ($entry in $projects) {
    $source = Join-Path (Join-Path $gameDir $entry.Source) "bin\$Configuration\net10.0"
    $dest = Join-Path $group $entry.Subdir
    if (Test-Path -LiteralPath $dest) { throw "Unexpected package destination: $dest" }
    New-Item -ItemType Directory -Path $dest | Out-Null
    foreach ($extension in @('.dll', '.deps.json', '.pdb')) {
        $name = $entry.Name + $extension
        $from = Join-Path $source $name
        if (-not (Test-Path -LiteralPath $from -PathType Leaf)) { throw "Missing build output: $from" }
        Copy-Item -LiteralPath $from -Destination (Join-Path $dest $name)
    }
}

foreach ($file in 'LICENSE', 'README.md') {
    Copy-Item -LiteralPath (Join-Path $splitDir "CaotaiCupCore/$file") -Destination (Join-Path $group 'CaotaiCupCore')
}

# 换肤插件保留独立的 net10.0 项目及依赖，发布到与源码对应的 QOL 目录。
$weaponPaintsSource = Join-Path $splitDir 'CaotaiCupQOLs\CaorenWeaponPaints'
$weaponPaintsProject = Join-Path $weaponPaintsSource 'CaorenWeaponPaints.csproj'
$weaponPaintsDest = Join-Path $group 'CaotaiCupQOLs\CaorenWeaponPaints'
if (Test-Path -LiteralPath $weaponPaintsDest) { throw "Unexpected package destination: $weaponPaintsDest" }
& dotnet publish $weaponPaintsProject -c $Configuration -o $weaponPaintsDest
if ($LASTEXITCODE -ne 0) { throw 'WeaponPaints publish failed' }
if (-not (Test-Path -LiteralPath (Join-Path $weaponPaintsDest 'CaorenWeaponPaints.dll') -PathType Leaf)) {
    throw 'WeaponPaints primary DLL missing from package'
}
if (-not (Test-Path -LiteralPath (Join-Path $weaponPaintsDest 'data') -PathType Container)) {
    throw 'WeaponPaints item data missing from package'
}
$globalGamedataDest = Join-Path $base 'gamedata'
New-Item -ItemType Directory -Path $globalGamedataDest | Out-Null
Copy-Item -LiteralPath (Join-Path $weaponPaintsSource 'gamedata\weaponpaints.json') -Destination (Join-Path $globalGamedataDest 'weaponpaints.json')

$contractSource = Join-Path $splitDir "CaotaiCupContracts\bin\$Configuration\net10.0\CaotaiCupContracts.dll"
$randomNative = Join-Path $group 'CaotaiCupGamemodes\CaotaiCupGamemode_Random\native'
$null = New-Item -ItemType Directory -Path $randomNative -Force
Copy-Item -LiteralPath (Join-Path $gameDir "Native\CaotaiCupEngine\bin\linux-x64\libcaotaicup_engine.so") -Destination $randomNative
Copy-Item -LiteralPath (Join-Path $splitDir 'CaotaiCupGamemode_Random\catalog-source.json') -Destination (Join-Path $group 'CaotaiCupGamemodes\CaotaiCupGamemode_Random\catalog-source.json')
Copy-Item -LiteralPath (Join-Path $splitDir 'CaotaiCupGamemode_Chaos\chaos-pool.json') -Destination (Join-Path $group 'CaotaiCupGamemodes\CaotaiCupGamemode_Chaos\chaos-pool.json')
$contractDest = Join-Path $base 'shared\CaotaiCupContracts'
New-Item -ItemType Directory -Path $contractDest | Out-Null
Copy-Item -LiteralPath $contractSource -Destination (Join-Path $contractDest 'CaotaiCupContracts.dll')

# 新安装需要的预设库；已有服务器数据须单独备份并保留，不能用此文件直接覆盖。
$presetDest = Join-Path $group 'module-configs'
New-Item -ItemType Directory -Path $presetDest | Out-Null
Copy-Item -LiteralPath (Join-Path $gameDir 'module-configs\presets.grass.json') -Destination (Join-Path $presetDest 'presets.grass.json')

$menuResources = Join-Path $gameDir 'Features\InGameMenu\resources'
if (Test-Path -LiteralPath $menuResources -PathType Container) {
    $menuDest = Join-Path $group 'CaotaiCupInGameMenu\resources'
    Copy-Item -LiteralPath $menuResources -Destination $menuDest -Recurse
}

$pluginDlls = @(Get-ChildItem -LiteralPath (Join-Path $base 'plugins') -Recurse -File -Filter '*.dll')
$weaponPaintsDlls = @($pluginDlls | Where-Object {
    $_.FullName.StartsWith($weaponPaintsDest + [IO.Path]::DirectorySeparatorChar,
        [StringComparison]::OrdinalIgnoreCase)
})
$otherPluginDlls = @($pluginDlls | Where-Object {
    -not $_.FullName.StartsWith($weaponPaintsDest + [IO.Path]::DirectorySeparatorChar,
        [StringComparison]::OrdinalIgnoreCase)
})
$mismatched = @($otherPluginDlls | Where-Object { $_.BaseName -cne $_.Directory.Name })
if ($otherPluginDlls.Count -ne $projects.Count -or $mismatched.Count -ne 0 -or
    @($weaponPaintsDlls | Where-Object { $_.Name -ceq 'CaorenWeaponPaints.dll' }).Count -ne 1) {
    throw "Plugin directory validation failed: primary=$($otherPluginDlls.Count), weaponpaints=$($weaponPaintsDlls.Count), mismatched=$($mismatched.Count)"
}
$contractCopies = @(Get-ChildItem -LiteralPath $base -Recurse -File -Filter 'CaotaiCupContracts.dll')
if ($contractCopies.Count -ne 1) { throw "Expected one shared contract DLL; found $($contractCopies.Count)" }

Write-Output "LOCAL_PACKAGE=$outputRoot"
Write-Output "PLUGIN_DLLS=$($projects.Count + 1)"
Write-Output 'This package has not been loaded by CS2 and must not be deployed as verified.'
