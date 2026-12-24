using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Features.InGameMenu;

public sealed partial class CaorenCupInGameMenuPlugin
{
    private readonly Dictionary<ulong, float> _nextFeatureTip = [];

    private void NotifyLateReaders()
    {
        if (!_enabled || ActiveGuideMode() is not ("random" or "chaos") ||
            Utilities.GetGameRules() is not { FreezePeriod: true, WarmupPeriod: false, TotalRoundsPlayed: > 0 }) return;
        var mode = ActiveGuideMode()!;
        foreach (var p in VoteHumans().Where(p => p.TeamNum is 2 or 3))
        {
            if (!GuideTips.Remember(p, mode, "start")) continue;
            string instruction = mode == "random" ? "冻结时点击卡牌购买，开打后用技能键。" : "揭晓后看上方目标，/chaosinfo 查本轮规则。";
            CaorenCupChat.Reply(p, instruction + " 输入 /cchelp 重看引导，/atlas 查图鉴。");
        }
    }

    private bool Tip(CCSPlayerController p, string feature, string text)
    {
        float now = Server.CurrentTime;
        if (_nextFeatureTip.GetValueOrDefault(p.SteamID) > now || !GuideTips.Remember(p, "random", feature)) return false;
        _nextFeatureTip[p.SteamID] = now + 3;
        CaorenCupChat.Reply(p, text);
        return true;
    }

    private void ShowShopTip(CCSPlayerController p, RandomMenuState state, RandomPlayerView data)
    {
        if (data.PendingActiveCard != null)
        {
            Tip(p, "replace", "主动槽已满，请选择要替换的个人技能，或放弃新牌。");
            return;
        }
        if (state.Page == RandomMenuPage.Owned)
        {
            Tip(p, "owned", "点卡牌查看详情。冻结期间可出售或升级；被动可固定到左下角。");
            return;
        }
        if (state.Page != RandomMenuPage.Offers) return;
        if (data.ActiveBindings.Count > 0 && Tip(p, "active", GuideTips.Keys(data.SkillKeys))) return;
        if (data.DirectedOffers.Count > 0 && Tip(p, "directed", "本轮可在「我的构筑」选择一张高亮卡定向升级。")) return;
        if (data.Offers.Any(card => card.Level > 1) && Tip(p, "repeat", "同名牌再次购买可升级，查看卡面上的数值变化。")) return;
        if (data.CanLock && data.Offers.Any(card => card.Cost > data.Coupons) &&
            Tip(p, "lock", "券不够时可锁住一张卡，留到下回合。")) return;
        if (data.CanExchange) Tip(p, "exchange", "可用游戏金钱换券，每次兑换后价格会提高。");
    }
}
