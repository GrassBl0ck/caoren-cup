using CaorenCup.Contracts;

namespace CaorenCup.Gamemodes.Infection;

internal static class InfectionModePolicy
{
    internal const string Map = "de_dust2";
    internal static GameModeDescriptor Descriptor { get; } = new("infection", "生化（固定点首测）",
        "CaorenCupGamemode_Infection", Array.AsReadOnly(new[] { Map }), Map, 15, InfectionSettings.Definitions);

    internal static bool SupportsCurrentMap(string? map) =>
        string.Equals(Map, map, StringComparison.OrdinalIgnoreCase);

    internal static GameModeResult Validate(GameModeStartRequest request, string? currentMap, InfectionTuning tuning)
    {
        if (!SupportsCurrentMap(request.MapName) || !SupportsCurrentMap(currentMap))
            return GameModeResult.Fail("生化固定点首测只能在当前原版 de_dust2 启动，请先切图。");
        if (request.Overrides.Count != 0)
            return GameModeResult.Fail("生化首测不接受 CVar 覆写，请使用插件配置调整平衡值。");
        if (!tuning.IsValid)
            return GameModeResult.Fail("生化首测参数超限：击杀 1–1000，守卫比例 1–49%，复活 0.1–30 秒，生命 1–1000。");
        return GameModeResult.Ok("生化固定点首测可启动。");
    }
}
