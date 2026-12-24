using CounterStrikeSharp.API.Core;

namespace CaorenCup.Contracts;

public static class GuideTips
{
    public static string Keys(RandomSkillKeys keys) =>
        $"主动槽：{keys.Label(1)} / {keys.Label(2)} / {keys.Label(3)}。未同步时可输入 /rbcast 1。";

    public static bool Remember(CCSPlayerController player, string mode, string feature)
    {
        if (!player.IsValid || player.IsBot || player.IsHLTV || player.SteamID == 0) return false;
        try
        {
            return CaorenCupPreferencesAccess.TryGet() is IGuidePreferences memory &&
                memory.Remember(player.SteamID, mode, feature);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"[草台杯] 引导记录未保存：{ex.Message}");
            return false;
        }
    }
}
