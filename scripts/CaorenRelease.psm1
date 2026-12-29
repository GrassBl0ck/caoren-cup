Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Resolve-ReleasePath {
    param([string]$Root, [string]$Relative)
    if ([string]::IsNullOrWhiteSpace($Relative) -or [IO.Path]::IsPathRooted($Relative)) {
        throw "Expected a relative path: $Relative"
    }
    $rootFull = [IO.Path]::GetFullPath($Root).TrimEnd('\', '/')
    $full = [IO.Path]::GetFullPath((Join-Path $rootFull $Relative))
    if (-not $full.StartsWith($rootFull + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Path outside package workspace: $Relative"
    }
    $cursor = $full
    while ($cursor.Length -ge $rootFull.Length) {
        if (Test-Path -LiteralPath $cursor) {
            if (((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw "Reparse points are not allowed: $cursor"
            }
        }
        if ($cursor -eq $rootFull) { break }
        $cursor = Split-Path -Parent $cursor
    }
    return $full
}

function Read-ServerPackageManifest {
    param([string]$RepoRoot)
    $file = Resolve-ReleasePath $RepoRoot 'scripts/server-package-manifest.json'
    $manifest = Get-Content -LiteralPath $file -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($manifest.schemaVersion -ne 1 -or @($manifest.plugins).Count -eq 0) { throw 'Invalid package manifest' }
    $names = @{}
    $directories = @{}
    foreach ($plugin in $manifest.plugins) {
        if ($plugin.name -notmatch '^[A-Za-z][A-Za-z0-9_-]*$' -or $names.ContainsKey($plugin.name)) {
            throw "Duplicate or invalid module: $($plugin.name)"
        }
        if ($plugin.directory -match '(^|[\\/])\.\.([\\/]|$)' -or
            ($plugin.directory -split '[\\/]')[-1] -cne $plugin.name -or
            $directories.ContainsKey($plugin.directory)) { throw 'Invalid plugin destination' }
        $null = Resolve-ReleasePath $RepoRoot ('release-build/check/plugins/CaorenCup/' + $plugin.directory)
        $project = Resolve-ReleasePath $RepoRoot $plugin.project
        if (-not (Test-Path -LiteralPath $project -PathType Leaf)) { throw "Missing project: $($plugin.project)" }
        [xml]$projectXml = Get-Content -LiteralPath $project -Raw -Encoding UTF8
        $assembly = $projectXml.SelectSingleNode('//AssemblyName')
        $outputName = if ($assembly) { $assembly.InnerText } else { [IO.Path]::GetFileNameWithoutExtension($project) }
        if ($outputName -cne $plugin.name) { throw "Project/DLL mismatch: $($plugin.name)" }
        $names[$plugin.name] = $true
        $directories[$plugin.directory] = $true
    }
    $contractProject = Resolve-ReleasePath $RepoRoot $manifest.contracts.project
    if (-not (Test-Path -LiteralPath $contractProject -PathType Leaf)) { throw 'Missing contracts project' }
    if ($manifest.PSObject.Properties['adminApi']) {
        $api = $manifest.adminApi
        $apiProject = Resolve-ReleasePath $RepoRoot $api.project
        if ($api.name -cne 'CS2-SimpleAdminApi' -or -not (Test-Path -LiteralPath $apiProject -PathType Leaf) -or
            [IO.Path]::GetFileNameWithoutExtension($apiProject) -cne $api.name) {
            throw 'Missing or invalid shared administrator API project'
        }
    }
    return $manifest
}

function Select-ReleaseModules {
    param($Manifest, [string[]]$Modules)
    if (-not $Modules -or $Modules.Count -eq 0) { return @($Manifest.plugins) }
    if (@($Modules | Select-Object -Unique).Count -ne $Modules.Count) { throw 'Repeated module selection' }
    foreach ($name in $Modules) {
        if ($name -notin @($Manifest.plugins.name)) { throw "Unknown or excluded module: $name" }
    }
    return @($Manifest.plugins | Where-Object { $_.name -in $Modules })
}

function Test-ReleaseEntry {
    param([string]$Path)
    $name = $Path.Replace('\', '/')
    if ($name -match '(^|/)\.\.(/|$)' -or $name -match '^/|^[A-Za-z]:' -or
        $name -match '(^|/)(\.git|\.vs|node_modules|bin|obj|runtime|TestResults|release-build|release-output|tests?|backup[^/]*|Diagnostics|ParticleMenu|friberg-game|development)(/|$)' -or
        $name -match '(?i)\.(bak|backup|log|zip|rar|7z|vpk|nav|pem|key|pfx)(-|$|\.)' -or
        $name -match '(?i)(^|/)(CaorenCup[^/]*Diagnostics[^/]*|CaorenCupInterfaceProbe[^/]*|playerdata|player-stats|[^/]+\.erasures|private|prod-config)(/|$)' -or
        $name -match '(?i)\.previous\.(json|cjs|ya?ml|toml|conf)$' -or
        $name -match '(?i)\.(db|sqlite|sqlite3)($|-(wal|shm|journal)$)' -or
        $name -match '(?i)(^|/)(\.env(?:\.(?!example$)[^/]+)?|caoren_config\.json|ecosystem\.config\.cjs|player-preferences\.json|menu-user-preferences\.json|identity-store\.json|player-center-sessions\.json|live-session-snapshot\.json|id_rsa|server_io\.py)$') {
        return $false
    }
    return $true
}

function Read-ReleaseAudioCatalog {
    param([string]$EventsPath, [string]$AssetsPath)
    if (-not $EventsPath -or -not $AssetsPath) {
        throw 'PlaySound requires explicit matched audio-events.json and audio-assets.json; empty repository defaults must not replace accepted catalogs.'
    }
    foreach ($path in @($EventsPath, $AssetsPath)) {
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing audio catalog: $path" }
    }
    $eventsText = Get-Content -LiteralPath $EventsPath -Raw -Encoding UTF8
    $assetsText = Get-Content -LiteralPath $AssetsPath -Raw -Encoding UTF8
    if (-not $eventsText.TrimStart().StartsWith('[') -or -not $assetsText.TrimStart().StartsWith('[')) {
        throw 'Audio catalogs must be JSON arrays'
    }
    # Windows PowerShell 5.1 returns a JSON array as one pipeline object.
    # Enumerate the parsed values explicitly so single-entry catalogs stay flat.
    $parsedEvents = $eventsText | ConvertFrom-Json
    $parsedAssets = $assetsText | ConvertFrom-Json
    $events = @(foreach ($item in $parsedEvents) { $item })
    $assets = @(foreach ($item in $parsedAssets) { $item })
    if ($events.Count -eq 0 -or $assets.Count -eq 0) { throw 'Empty audio catalog is not a release input' }
    foreach ($entries in @($events, $assets)) {
        $ids = @{}
        foreach ($entry in $entries) {
            if ($entry.Id -notmatch '^[a-z0-9]+([._-][a-z0-9]+)*$' -or $ids.ContainsKey($entry.Id)) {
                throw 'Invalid or duplicate audio ID'
            }
            $ids[$entry.Id] = $true
        }
    }
    foreach ($event in $events) {
        if ($event.Source -notmatch '^[A-Za-z0-9_./-]+$' -or $event.Source -match '^/|(^|/)\.\.(/|$)' -or
            $event.Channel -notin @('Effect', 'Music', 'Broadcast') -or
            $event.DefaultVolume -lt 0 -or $event.DefaultVolume -gt 1 -or
            [double]::IsNaN([double]$event.DefaultVolume) -or [double]::IsInfinity([double]$event.DefaultVolume) -or
            $event.Loop -isnot [bool] -or $event.NativeEvent -ne $true) { throw 'Invalid audio event fields' }
    }
    foreach ($asset in $assets) {
        if ($asset.Id -notin @($events.Id) -or $asset.DurationSeconds -le 0 -or
            [double]::IsNaN([double]$asset.DurationSeconds) -or [double]::IsInfinity([double]$asset.DurationSeconds) -or
            @($asset.Resources).Count -ne 2) { throw 'Audio assets/events mismatch' }
        $event = @($events | Where-Object { $_.Id -ceq $asset.Id })[0]
        if ($event.Source -cne $asset.SoundEvent) { throw 'Audio event source mismatch' }
        if ($asset.LoopSoundEvent -notmatch '^[A-Za-z0-9_./-]+$' -or $asset.LoopSoundEvent -match '^/|(^|/)\.\.(/|$)') {
            throw 'Invalid loop sound event'
        }
        if ($asset.PSObject.Properties['SourceFile']) {
            if ($asset.SourceFile -match '^[\\/]|^[A-Za-z]:|(^|[\\/])\.\.([\\/]|$)') {
                throw 'SourceFile must not expose absolute/private paths'
            }
        }
        foreach ($resource in $asset.Resources) {
            if ($resource -notmatch '^sounds/[A-Za-z0-9_./-]+\.vsnd$' -or $resource -match '(^|/)\.\.(/|$)') {
                throw 'Invalid audio resource path'
            }
        }
    }
    return @{ Events = $events; Assets = $assets }
}

function Assert-WebReleaseBoundary {
    param([string]$RepoRoot, [string]$Version)
    if ($Version -match '^v1\.10\.') {
        $server = Get-Content -LiteralPath (Resolve-ReleasePath $RepoRoot 'web-command-center/src/server.ts') -Raw -Encoding UTF8
        if ($server -match 'registerSteamAuthRoutes|steam-auth-routes') {
            throw 'v1.10 web release blocked: deferred Steam login is still wired into server.ts. Isolate the deferred source changes first; packaging does not rewrite authentication code.'
        }
        $identity = Resolve-ReleasePath $RepoRoot 'web-command-center/src/identity'
        foreach ($file in Get-ChildItem -LiteralPath $identity -File -Filter '*.ts') {
            if ($file.Name -match '\.test\.ts$|^steam-(auth|openid)') { continue }
            $text = Get-Content -LiteralPath $file.FullName -Raw -Encoding UTF8
            if ($text -match 'findOrCreateSteamAccount|steam_only|hasBackupPassword') {
                throw "v1.10 web release blocked: deferred identity changes remain in $($file.Name)"
            }
        }
    }
}

function Get-ReleaseTrackedPaths {
    param([string]$RepoRoot, [string]$Scope)
    $entries = @(git -c core.quotepath=false -C $RepoRoot ls-tree -r --name-only HEAD -- $Scope)
    if ($LASTEXITCODE -ne 0 -or $entries.Count -eq 0) { throw "Release source requires a Git snapshot: $Scope" }
    git -C $RepoRoot diff --quiet HEAD -- $Scope
    if ($LASTEXITCODE -ne 0) { throw "Commit release source changes before packaging: $Scope" }
    return $entries
}

function Assert-ServerReleaseSource {
    param([string]$RepoRoot)
    $null = Get-ReleaseTrackedPaths $RepoRoot 'cs'
    git -C $RepoRoot diff --quiet HEAD -- Directory.Build.props Directory.Build.targets Directory.Packages.props global.json
    if ($LASTEXITCODE -ne 0) { throw 'Commit .NET build settings before packaging' }
    $untracked = @(git -c core.quotepath=false -C $RepoRoot ls-files --others -- cs Directory.Build.props Directory.Build.targets Directory.Packages.props global.json)
    if ($LASTEXITCODE -ne 0) { throw 'Could not verify .NET source checkout' }
    $extraInputs = @($untracked | Where-Object {
        $_ -notmatch '(^|/)(bin|obj)(/|$)' -and
        $_ -match '\.(cs|csproj|props|targets|resx|resources)$|(^|/)global\.json$'
    })
    if ($extraInputs.Count) { throw 'Server packaging requires a checkout without untracked .NET build inputs' }
}

function Copy-ReleaseWebTree {
    param([string]$RepoRoot, [string]$Destination, [string]$Version)
    $source = Resolve-ReleasePath $RepoRoot 'web-command-center'
    $testOnly = @(
        'src/fixtures/authoritative-round-telemetry.json'
        'src/identity/test-account-helper.ts'
        'docs/ability-bp-manual-test.md'
    )
    foreach ($entry in Get-ReleaseTrackedPaths $RepoRoot 'web-command-center') {
        $relative = $entry.Substring('web-command-center/'.Length)
        if (-not (Test-ReleaseEntry $relative) -or $relative -match '^(CaorenCupPlugin|CaorenCupPlugin.Tests|scripts|public/weaponpaints)/' -or
            $relative -match '\.test\.[jt]s$|postmatch-mock-test\.html$' -or
            $relative -in $testOnly -or
            ($Version -match '^v1\.10\.' -and $relative -match '(^|/)steam-(auth|openid)[^/]*\.ts$')) { continue }
        $itemPath = Resolve-ReleasePath $source $relative
        $target = Resolve-ReleasePath $Destination $relative
        $null = New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force
        Copy-Item -LiteralPath $itemPath -Destination $target
    }
    $data = Resolve-ReleasePath $RepoRoot 'cs/game-plugin/PluginSplit/CaorenCupQOLs/CaorenWeaponPaints/data'
    $dataScope = 'cs/game-plugin/PluginSplit/CaorenCupQOLs/CaorenWeaponPaints/data'
    foreach ($entry in Get-ReleaseTrackedPaths $RepoRoot $dataScope) {
        $relative = $entry.Substring($dataScope.Length + 1)
        if (-not (Test-ReleaseEntry $relative) -or $relative -notmatch '^skin-rarities\.json$|^(en|zh-CN)/(skins|stickers|music|keychains|gloves|collectibles|agents)\.json$') { continue }
        $itemPath = Resolve-ReleasePath $data $relative
        $target = Resolve-ReleasePath $Destination ('weaponpaints-data/' + $relative)
        $null = New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force
        Copy-Item -LiteralPath $itemPath -Destination $target
    }
    $component = Resolve-ReleasePath $RepoRoot 'cs/game-plugin/PluginSplit/CaorenCupQOLs/CaorenWeaponPaints'
    foreach ($name in @('LICENSE', 'UPSTREAM.md')) {
        Copy-Item -LiteralPath (Join-Path $component $name) -Destination (Resolve-ReleasePath $Destination ('weaponpaints-data/' + $name))
    }
}

function Copy-ReleasePublishTree {
    param([string]$Source, [string]$Destination)
    foreach ($item in Get-ChildItem -LiteralPath $Source -File -Recurse) {
        $relative = $item.FullName.Substring($Source.Length).TrimStart('\', '/').Replace('\', '/')
        if (-not (Test-ReleaseEntry $relative) -or
            $relative -match '^(resources|module-configs|gamedata)/' -or
            $item.Name -in @('CaorenCupContracts.dll', 'CaorenCupContracts.pdb', 'CaorenCupContracts.deps.json', 'CounterStrikeSharp.API.dll', 'CounterStrikeSharp.API.pdb', 'CounterStrikeSharp.API.xml')) { continue }
        $allowed = $relative -match '\.(dll|pdb|so|dylib)$|(\.deps|\.runtimeconfig)\.json$' -or
            $relative -match '^data/(skin-rarities\.json|(en|zh-CN)/(skins|stickers|music|keychains|gloves|collectibles|agents)\.json)$' -or
            $relative -match '^Database/Migrations/(Mysql|Sqlite)/[0-9]{3}_[A-Za-z0-9_]+\.sql$' -or
            $relative -match '^lang/[a-z]{2,3}(?:-[a-z]{4})?(?:-(?:[a-z]{2}|[0-9]{3}))?\.json$' -or
            $item.Name -in @('LICENSE', 'LICENSE.txt', 'README.md', 'UPSTREAM.md')
        if (-not $allowed) { continue }
        $null = Resolve-ReleasePath $Source $relative
        $target = Resolve-ReleasePath $Destination $relative
        $null = New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force
        Copy-Item -LiteralPath $item.FullName -Destination $target
    }
}

function Get-InfectionReleaseFiles {
    param([string]$RepoRoot, [string]$Project, [switch]$RequireTracked)
    # Only ship the supported territory profiles, never the game installation or a maps tree.
    $sourceRoot = (Split-Path -Parent $Project).Replace('\', '/')
    $mapIds = @('de_dust2', 'de_ancient', 'de_anubis', 'de_cache', 'de_cbble', 'de_inferno', 'de_mirage',
        'de_nuke', 'de_overpass', 'de_train')
    $profiles = @($mapIds | ForEach-Object { "maps/$_.territory.json" })
    foreach ($relative in ($profiles + 'LICENSE.SimpleZombieMode.txt')) {
        $sourceRelative = "$sourceRoot/$relative"
        $source = Resolve-ReleasePath $RepoRoot $sourceRelative
        if (-not (Test-Path -LiteralPath $source -PathType Leaf) -or (Get-Item -LiteralPath $source).Length -eq 0) {
            throw "Missing or empty Infection release input: $sourceRelative"
        }
        if ($RequireTracked -and $sourceRelative -cnotin @(Get-ReleaseTrackedPaths $RepoRoot $sourceRelative)) {
            throw "Infection release input must be tracked: $sourceRelative"
        }
        [pscustomobject]@{ Relative = $relative; Source = $source }
    }
}

function Copy-InfectionReleaseFiles {
    param($Files, [string]$Stage, [string]$PluginDirectory)
    foreach ($file in $Files) {
        $relative = "$PluginDirectory/$($file.Relative)"
        $target = Resolve-ReleasePath $Stage $relative
        $null = New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force
        Copy-Item -LiteralPath $file.Source -Destination $target
        $relative
    }
}

function Read-InfectionSelectorAsset {
    param([string]$AssetPath, [string]$SourcePath, [string]$ReceiptPath)
    if (-not $AssetPath -or -not $SourcePath -or -not $ReceiptPath) {
        throw 'Infection requires -InfectionSelectorAssetPath, -InfectionSelectorSourcePath and -InfectionSelectorReceiptPath from the same reviewed Valve resource build.'
    }
    $asset, $source, $receipt = foreach ($path in @($AssetPath, $SourcePath, $ReceiptPath)) {
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing Infection selector input: $path" }
        $item = Get-Item -LiteralPath $path -Force
        if ($item -isnot [IO.FileInfo] -or $item.Length -eq 0 -or
            ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Invalid Infection selector input (must be a non-empty regular file): $path"
        }
        $item
    }
    if ($asset.Name -cne 'caoren_infection_select_rifle.vjs_c' -or $source.Name -cne 'caoren_infection_select_rifle.js') {
        throw 'Infection selector input filenames must be caoren_infection_select_rifle.vjs_c and caoren_infection_select_rifle.js.'
    }
    try {
        $proof = Get-Content -LiteralPath $receipt.FullName -Raw -Encoding UTF8 | ConvertFrom-Json -NoEnumerate
    } catch {
        throw 'Invalid Infection selector compile receipt JSON.'
    }
    if ($proof -isnot [pscustomobject] -or -not $proof.PSObject.Properties['input_sha256'] -or
        -not $proof.PSObject.Properties['output_sha256'] -or $proof.input_sha256 -isnot [string] -or
        $proof.output_sha256 -isnot [string] -or $proof.input_sha256 -notmatch '\A[0-9a-f]{64}\z' -or
        $proof.output_sha256 -notmatch '\A[0-9a-f]{64}\z') {
        throw 'Infection selector compile receipt must provide input_sha256 (JS) and output_sha256 (.vjs_c) as 64-digit hexadecimal strings.'
    }
    if ((Get-FileHash -LiteralPath $source.FullName -Algorithm SHA256).Hash -ne $proof.input_sha256) {
        throw 'Infection selector source SHA256 does not match the compile receipt.'
    }
    if ((Get-FileHash -LiteralPath $asset.FullName -Algorithm SHA256).Hash -ne $proof.output_sha256) {
        throw 'Infection selector compiled asset SHA256 does not match the compile receipt.'
    }
    return @{
        AssetPath = $asset.FullName
        SourceSha256 = $proof.input_sha256.ToLowerInvariant()
        CompiledSha256 = $proof.output_sha256.ToLowerInvariant()
    }
}

function Assert-ReleaseTree {
    param([string]$Root, [string[]]$RequiredEntries)
    foreach ($required in $RequiredEntries) {
        if (-not (Test-Path -LiteralPath (Resolve-ReleasePath $Root $required) -PathType Leaf)) {
            throw "Package missing required entry: $required"
        }
    }
    foreach ($file in Get-ChildItem -LiteralPath $Root -File -Recurse -Force) {
        $relative = $file.FullName.Substring($Root.Length).TrimStart('\', '/').Replace('\', '/')
        $null = Resolve-ReleasePath $Root $relative
        if (-not (Test-ReleaseEntry $relative)) { throw "Forbidden package entry: $relative" }
    }
}

function Write-ReleaseFileManifest {
    param([string]$Root, [string]$Version, [string[]]$Modules, $ExternalComponents, $InfectionSelector)
    $files = @(Get-ChildItem -LiteralPath $Root -File -Recurse | Sort-Object FullName | ForEach-Object {
        @{
            path = $_.FullName.Substring($Root.Length).TrimStart('\', '/').Replace('\', '/')
            size = $_.Length
            sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
        }
    })
    $manifest = @{ version = $Version; modules = @($Modules); externalComponents = @($ExternalComponents); files = $files }
    if ($InfectionSelector) {
        $entry = @($files | Where-Object { $_.path -ceq $InfectionSelector.path })
        if ($entry.Count -ne 1 -or $entry[0].sha256 -ne $InfectionSelector.compiledSha256) {
            throw 'Staged Infection selector does not match the verified compile receipt.'
        }
        $manifest.infectionSelector = $InfectionSelector
    }
    [IO.File]::WriteAllText((Join-Path $Root 'package-manifest.json'), ($manifest | ConvertTo-Json -Depth 12), (New-Object Text.UTF8Encoding($false)))
}

function New-PortableReleaseZip {
    param([string]$RepoRoot, [string]$Stage, [string]$ZipRelativePath)
    $zipPath = Resolve-ReleasePath $RepoRoot $ZipRelativePath
    if (Test-Path -LiteralPath $zipPath) { throw "Output already exists: $zipPath" }
    Assert-ReleaseTree $Stage @('package-manifest.json')
    $null = New-Item -ItemType Directory -Path (Split-Path -Parent $zipPath) -Force
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $temporaryPath = Resolve-ReleasePath $RepoRoot ($ZipRelativePath + '.partial-' + [Guid]::NewGuid().ToString('N'))
    $archive = [IO.Compression.ZipFile]::Open($temporaryPath, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in Get-ChildItem -LiteralPath $Stage -File -Recurse | Sort-Object FullName) {
            $relative = $file.FullName.Substring($Stage.Length).TrimStart('\', '/').Replace('\', '/')
            $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, $relative, [IO.Compression.CompressionLevel]::Optimal)
        }
    } finally { $archive.Dispose() }
    $check = [IO.Compression.ZipFile]::OpenRead($temporaryPath)
    try {
        if ($check.Entries.Count -ne @(Get-ChildItem -LiteralPath $Stage -File -Recurse).Count) { throw 'ZIP entry count mismatch' }
        foreach ($entry in $check.Entries) {
            if ($entry.FullName.Contains('\') -or -not (Test-ReleaseEntry $entry.FullName)) { throw 'ZIP entry validation failed' }
        }
    } finally { $check.Dispose() }
    # Both paths were checked within RepoRoot. Failed candidates are retained for diagnosis.
    Move-Item -LiteralPath $temporaryPath -Destination $zipPath
    return @{ Path = $zipPath; SHA256 = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash }
}

function Get-PublicGuidePath {
    param([string]$RepoRoot, [string]$Relative)
    $parts = $Relative.Split('/')
    if ($Relative -notmatch '\.md$' -or $Relative.Contains('\') -or $Relative.Contains(':') -or
        $parts -contains '..' -or $parts -contains 'runtime' -or $parts -contains 'archive' -or
        $parts -contains 'AGENTS.md' -or @($parts | Where-Object { $_ -match '^(\.|backup)' }).Count -gt 0) {
        throw "Not a public Markdown entry: $Relative"
    }
    $path = Resolve-ReleasePath $RepoRoot $Relative
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing documentation: $Relative" }
    return $path
}

function Convert-GuideMarkdown {
    param([string]$RepoRoot, [string]$Source, [string]$Destination, [string]$Version, $Selected)
    $sourcePath = Get-PublicGuidePath $RepoRoot $Source
    $text = [IO.File]::ReadAllText($sourcePath, [Text.UTF8Encoding]::new($false, $true)).Replace("`r`n", "`n")
    $pattern = '(!?\[[^\]\n]*\]\()(<[^>\n]+>|[^\s)\n]+)((?:[ \t]+"[^"\n]*")?\))'
    $replace = {
        param($match)
        $target = $match.Groups[2].Value.Trim('<', '>')
        if ($target -match '^(https?://|mailto:|#)') { return $match.Value }
        if ($target -match '^[A-Za-z][A-Za-z0-9+.-]*:|^//|\?') { throw "Unsupported local documentation link: $target" }
        $fragmentIndex = $target.IndexOf('#')
        $pathPart = if ($fragmentIndex -ge 0) { $target.Substring(0, $fragmentIndex) } else { $target }
        $fragment = if ($fragmentIndex -ge 0) { $target.Substring($fragmentIndex) } else { '' }
        $sourceDirectory = Split-Path -Parent $Source
        $relativeInput = Join-Path $sourceDirectory ([Uri]::UnescapeDataString($pathPart))
        $resolved = Resolve-ReleasePath $RepoRoot $relativeInput
        if (-not (Test-Path -LiteralPath $resolved)) { throw "Missing documentation target: $Source -> $target" }
        $relative = [IO.Path]::GetRelativePath($RepoRoot, $resolved).Replace('\', '/')
        if ($Selected.Contains($relative)) {
            $outputDirectory = [IO.Path]::GetDirectoryName((Join-Path $RepoRoot $Destination))
            $outputTarget = Join-Path $RepoRoot ('guide/' + $relative)
            $link = [IO.Path]::GetRelativePath($outputDirectory, $outputTarget).Replace('\', '/')
            $link = (($link.Split('/') | ForEach-Object { [Uri]::EscapeDataString($_) }) -join '/')
        } else {
            $kind = if (Test-Path -LiteralPath $resolved -PathType Container) { 'tree' } else { 'blob' }
            $encoded = (($relative.Split('/') | ForEach-Object { [Uri]::EscapeDataString($_) }) -join '/')
            $link = "https://github.com/GrassBl0ck/caoren-cup/$kind/$Version/$encoded"
        }
        return $match.Groups[1].Value + $link + $fragment + $match.Groups[3].Value
    }.GetNewClosure()
    $output = [Text.StringBuilder]::new()
    $fence = ''
    foreach ($line in [regex]::Split($text, '(?<=\n)')) {
        $marker = [regex]::Match($line, '^\s*(`{3,}|~{3,})')
        if ($marker.Success) {
            $value = $marker.Groups[1].Value
            if (-not $fence) { $fence = $value }
            elseif ($value[0] -eq $fence[0] -and $value.Length -ge $fence.Length) { $fence = '' }
            $null = $output.Append($line)
        } elseif ($fence) {
            $null = $output.Append($line)
        } else {
            $null = $output.Append([regex]::Replace($line, $pattern, $replace))
        }
    }
    if ($fence) { throw "Unclosed Markdown code fence: $Source" }
    return $output.ToString()
}

function Copy-DeploymentGuide {
    param([string]$RepoRoot, [string]$Stage, [string]$Version,
        [string]$InstallationSource = 'docs/release-installation.md', [switch]$ValidateOnly)
    if ($Version -notmatch '^v\d+\.\d+\.\d+$') { throw 'Use a concrete vX.Y.Z release version' }
    $manifestPath = Resolve-ReleasePath $RepoRoot 'scripts/deployment-guide-manifest.json'
    $manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($manifest.schemaVersion -ne 1 -or @($manifest.files).Count -eq 0 -or
        @($manifest.installationSources).Count -eq 0 -or $InstallationSource -cnotin $manifest.installationSources) {
        throw 'Invalid deployment documentation manifest or installation source'
    }
    $selected = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($source in $manifest.files) {
        $null = Get-PublicGuidePath $RepoRoot $source
        if (-not $selected.Add($source)) { throw "Duplicate documentation entry: $source" }
    }
    if (-not $selected.Contains($manifest.entryPoint)) { throw 'Documentation entry point is not selected' }
    foreach ($source in $manifest.installationSources) { $null = Get-PublicGuidePath $RepoRoot $source }
    $outputs = [ordered]@{}
    foreach ($source in $manifest.files) {
        $destination = 'guide/' + $source
        $outputs[$destination] = Convert-GuideMarkdown $RepoRoot $source $destination $Version $selected
    }
    $outputs['INSTALL.md'] = Convert-GuideMarkdown $RepoRoot $InstallationSource 'INSTALL.md' $Version $selected
    if ($ValidateOnly) { return }
    foreach ($relative in $outputs.Keys) {
        $destination = Resolve-ReleasePath $Stage $relative
        if (Test-Path -LiteralPath $destination) { throw "Documentation output already exists: $relative" }
    }
    foreach ($relative in $outputs.Keys) {
        $destination = Resolve-ReleasePath $Stage $relative
        $null = New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force
        [IO.File]::WriteAllText($destination, $outputs[$relative], [Text.UTF8Encoding]::new($false))
    }
}

Export-ModuleMember -Function Resolve-ReleasePath, Read-ServerPackageManifest, Select-ReleaseModules, Test-ReleaseEntry, Assert-ServerReleaseSource, Read-ReleaseAudioCatalog, Assert-WebReleaseBoundary, Copy-ReleaseWebTree, Copy-ReleasePublishTree, Get-InfectionReleaseFiles, Copy-InfectionReleaseFiles, Read-InfectionSelectorAsset, Assert-ReleaseTree, Write-ReleaseFileManifest, New-PortableReleaseZip, Copy-DeploymentGuide
