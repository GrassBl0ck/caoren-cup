using CaorenCup.Contracts;

namespace CaorenCup.Gamemodes.Infection;

internal static class InfectionModePolicy
{
    internal static GameModeDescriptor Descriptor { get; } = new("infection", "生化（领地首测）",
        "CaorenCupGamemode_Infection", InfectionStockMaps.All, null, GameModeDefaults.WarmupSeconds, InfectionSettings.Definitions,
        ConfigFileName: "default_infection.cfg");

    internal static bool SupportsCurrentMap(string? map) =>
        InfectionStockMaps.IsKnown(map);

    internal static GameModeResult Validate(GameModeStartRequest request, string? currentMap, InfectionTuning tuning)
    {
        if (!SupportsCurrentMap(currentMap) || !string.Equals(request.MapName, currentMap, StringComparison.OrdinalIgnoreCase))
            return GameModeResult.Fail("生化只能在当前已支持的原版地图开赛，请先切图。");
        if (request.Overrides.Count != 0)
            return GameModeResult.Fail("生化首测不接受 CVar 覆写，请使用插件配置调整平衡值。");
        if (!tuning.IsValid)
            return GameModeResult.Fail("生化首测参数超限：击杀 1–1000，守卫比例 1–49%，复活 0.1–30 秒，生命 1–1000。");
        return GameModeResult.Ok("生化领地首测可启动。");
    }
}
