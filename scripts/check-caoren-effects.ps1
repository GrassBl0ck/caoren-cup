# 只读核对工坊粒子。旧 KV3 输入即使编译成功，也可能把发射数量转换为 0。
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Cs2Root,
    [Parameter(Mandatory)][string]$Compiled
)
$ErrorActionPreference = 'Stop'
$tool = Join-Path $Cs2Root 'game/bin/win64/resourceinfo.exe'
$game = Join-Path $Cs2Root 'game/csgo'
$relative = 'particles/caoren/effects'
$source = Join-Path $PSScriptRoot "../cs/game-plugin/Features/InGameMenu/resources/$relative"
$inputs = @(Get-ChildItem -LiteralPath $source -File -Filter '*.vpcf')
if (!$inputs.Count) { throw '没有找到特效粒子源文件。' }

function Read-Number([string]$Text, [string]$Field) {
    # 源码可能是标量，编译后常为带 m_flLiteralValue 的输入对象。
    $pattern = '\b' + $Field + '\s*=\s*(?:\{[^}]*?\bm_flLiteralValue\s*=\s*)?(-?\d+(?:\.\d+)?)'
    $match = [regex]::Match($Text, $pattern)
    if (!$match.Success) { return 0.0 }
    return [double]::Parse($match.Groups[1].Value, [Globalization.CultureInfo]::InvariantCulture)
}

foreach ($inputFile in $inputs) {
    $path = Join-Path $Compiled "$relative/$($inputFile.Name)_c"
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "缺少粒子：$path" }
    $definition = Get-Content -LiteralPath $inputFile.FullName -Raw -Encoding utf8
    $data = (& $tool -game $game -i $path -all 2>&1 | Out-String)
    if ($LASTEXITCODE -ne 0 -or !$data.Contains('CParticleSystemDefinition')) { throw "无法回读粒子：$path" }
    $texture = [regex]::Match($definition, 'm_hTexture\s*=\s*resource:"([^"]+\.vtex)"')
    if (!$texture.Success -or !$data.Contains($texture.Groups[1].Value)) { throw "贴图引用不一致：$path" }
    if ((Read-Number $data 'm_nParticlesToEmit') -le 0 -and (Read-Number $data 'm_flEmitRate') -le 0) {
        throw "粒子没有有效发射器：$path"
    }
    foreach ($field in 'm_nParticlesToEmit', 'm_flEmitRate', 'm_flInitialRadius',
                         'm_flInitialSpeedMin', 'm_flInitialSpeedMax', 'm_flRotRate') {
        $expected = Read-Number $definition $field
        $actual = Read-Number $data $field
        if ([Math]::Abs($expected - $actual) -gt 0.0001) {
            throw "$($inputFile.Name) $field 不匹配：源文件 $expected，编译结果 $actual"
        }
    }
}
Write-Output "已核对 $($inputs.Count) 项粒子的编译参数和贴图引用。"
