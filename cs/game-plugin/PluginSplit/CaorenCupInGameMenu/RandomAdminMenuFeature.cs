using CaorenCup.Contracts;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Features.InGameMenu;

public sealed partial class CaorenCupInGameMenuPlugin
{
    private const int RandomAdminSlots = 6;
    private enum RandomAdminPage { Players, Buffs, Detail, Actions, Levels, Filter, Clear, Coupons, Disable }
    private sealed class RandomAdminMenuState
    {
        public ChaosAdminState? Chaos;
        public readonly HudPaint DescriptionPaint = new();
        public RandomAdminPage Page;
        public int Index;
        public string Target = "";
        public string Buff = "";
        public string Quality = "";
        public string Operation = "";
        public long Revision;
        public int Round;
        public int Amount;
        public bool OnlyOwned;
        public bool Everyone => Target == "@all";
        // 点击按上一次实际显示的身份解析；列表刷新或离线不能把点击错配给另一位玩家。
        public string[] VisibleKeys = [];
    }

    private readonly Dictionary<string, RandomAdminMenuState> _randomAdminMenus = new();
    private double _nextRandomAdminRefresh;

    private RandomAdminMenuState RandomAdminState(string id)
    {
        if (!_randomAdminMenus.TryGetValue(id, out var state))
            _randomAdminMenus[id] = state = new();
        return state;
    }

    private bool HandleAdminRandomClick(CCSPlayerController player, string button)
    {
        if (HandleChaosAdminClick(player, button)) return true;
        var sid = player.SteamID.ToString();
        if (button == "admin_random_open")
        {
            if (IsVoteAdministrator(player) && RandomMenuAvailable && IsQuickView(_adminVoteViews.GetValueOrDefault(sid)))
            {
                _randomAdminMenus[sid] = new();
                SetAdminVoteView(player, AdminVoteView.Random);
            }
            return true;
        }
        if (_adminVoteViews.GetValueOrDefault(sid) != AdminVoteView.Random) return false;
        if (!IsVoteAdministrator(player)) { ClosePlayerMenu(player); return true; }
        if (!RandomMenuAvailable) { SetAdminVoteView(player, AdminVoteView.Home); return true; }
        var state = RandomAdminState(sid);
        switch (button)
        {
            case "admin_random_back": BackAdminRandom(player); return true;
            case "admin_random_prev": state.Index = Math.Max(0, state.Index - 1); break;
            case "admin_random_next": state.Index++; break;
            case "admin_random_refresh": break;
            default:
                const string prefix = "admin_random_row_";
                if (!button.StartsWith(prefix, StringComparison.Ordinal)
                    || !int.TryParse(button.AsSpan(prefix.Length), out var slot)) return false;
                if (slot < 0 || slot >= state.VisibleKeys.Length) return true;
                var key = state.VisibleKeys[slot];
                if (state.Page == RandomAdminPage.Players)
                {
                    state.Target = key;
                    state.OnlyOwned = false;
                    state.Quality = "";
                    state.Page = RandomAdminPage.Buffs;
                }
                else if (state.Page == RandomAdminPage.Buffs)
                {
                    if (key == "@filter") state.Page = RandomAdminPage.Filter;
                    else if (key == "@coupons")
                    {
                        state.Amount = 0;
                        state.Page = RandomAdminPage.Coupons;
                    }
                    else if (key == "@owned") state.OnlyOwned = !state.OnlyOwned;
                    else if (key == "@clear") state.Page = RandomAdminPage.Clear;
                    else { state.Buff = key; state.Page = RandomAdminPage.Actions; }
                }
                else if (state.Page == RandomAdminPage.Filter)
                { state.Quality = key == "all" ? "" : key; state.Page = RandomAdminPage.Buffs; }
                else if (state.Page == RandomAdminPage.Actions)
                {
                    if (key == "detail") state.Page = RandomAdminPage.Detail;
                    else if (key == "disable") state.Page = RandomAdminPage.Disable;
                    else if (key is "give" or "set") { state.Operation = key; state.Page = RandomAdminPage.Levels; }
                    else ExecuteAdminRandom(player, state, key, state.Buff);
                }
                else if (state.Page == RandomAdminPage.Coupons)
                {
                    if (key == "apply") ExecuteAdminRandom(player, state, "coupons", "", state.Amount);
                    else if (int.TryParse(key, out int step))
                        state.Amount = RandomAdminMenuPresentation.AdjustAmount(state.Amount, step, state.Everyone);
                }
                else if (state.Page == RandomAdminPage.Disable && key == "confirm")
                    ExecuteAdminRandom(player, state, "disable", state.Buff);
                else if (state.Page == RandomAdminPage.Levels && int.TryParse(key, out var level))
                    ExecuteAdminRandom(player, state, state.Operation, state.Buff, level);
                else if (state.Page == RandomAdminPage.Clear)
                    ExecuteAdminRandom(player, state, key.EndsWith("clear", StringComparison.Ordinal) ? "clear" : "reset", "", team: key.StartsWith("team", StringComparison.Ordinal));
                else return true;
                state.Index = 0;
                break;
        }
        RenderAdminRandomMenu(player);
        return true;
    }

    private void BackAdminRandom(CCSPlayerController player)
    {
        var state = RandomAdminState(player.SteamID.ToString());
        if (state.Chaos is { } chaos) { BackChaosAdmin(player, chaos); return; }
        if (state.Page == RandomAdminPage.Players) { SetAdminVoteView(player, AdminVoteView.Home); return; }
        state.Page = state.Page switch
        {
            RandomAdminPage.Detail or RandomAdminPage.Levels or RandomAdminPage.Disable => RandomAdminPage.Actions,
            RandomAdminPage.Buffs => RandomAdminPage.Players,
            _ => RandomAdminPage.Buffs
        };
        state.Index = 0;
        RenderAdminRandomMenu(player);
    }

    private void RenderAdminRandomMenu(CCSPlayerController player, bool preserveSlots = false)
    {
        if (!IsHuman(player) || !IsVoteAdministrator(player)) { ClosePlayerMenu(player); return; }
        var state = RandomAdminState(player.SteamID.ToString());
        if (state.Chaos is { } chaos) { RenderChaosAdmin(player, chaos); return; }
        var view = CaorenCupRandomAccess.TryGet()?.GetAdminView(player);
        var target = view?.Players.FirstOrDefault(entry => entry.SteamId == state.Target);
        if (view is null || state.Round != view.Round ||
            (state.Page != RandomAdminPage.Players && !state.Everyone && target is null))
        {
            state.Page = RandomAdminPage.Players;
            state.Index = 0;
            preserveSlots = false;
        }
        state.Round = view?.Round ?? 0;
        var buff = view?.Catalog.FirstOrDefault(entry => entry.Key == state.Buff);
        RenderAdminNavigation(player);
        state.Revision = state.Everyone ? state.Round : target?.Revision ?? 0;
        if (state.Page is RandomAdminPage.Detail or RandomAdminPage.Actions or RandomAdminPage.Levels or RandomAdminPage.Disable && buff is null)
        { state.Page = RandomAdminPage.Buffs; state.Index = 0; preserveSlots = false; }

        _surface.SetVariable(player, "admin_random_state", view is null ? "随机乱斗状态暂不可用"
            : view.Running ? $"第 {view.Round}/24 回合 · 管理员测试" : "随机乱斗未运行");
        bool listing = state.Page == RandomAdminPage.Players;
        _surface.SetVariable(player, "admin_random_title", listing ? "随机乱斗 · 玩家状态" :
            state.Everyone ? "随机乱斗 · 全员与卡池" : $"随机乱斗 · {target!.Name}");
        _surface.SetVariable(player, "admin_random_summary", listing ? "在线玩家与本局保留的离线玩家" :
            state.Everyone ? "发放给当前在线参赛者 · 禁牌下回合生效" :
            $"{RandomAdminMenuPresentation.Presence(target!)} · 强化券 {target!.Coupons} · 表现 +{target.PerformanceCoupons}");
        _surface.SetVariable(player, "admin_random_usage", listing ? "点击玩家查看构筑、经济或调整强化" :
            state.Everyone ? "团队牌按队发放 · 已有更高等级时保留" : RandomAdminMenuPresentation.RoundUsage(target!));

        var rows = new List<(string Key, string Text, string Hint)>();
        if (listing && view is not null)
        {
            if (view.Running && view.Round > 0)
                rows.Add(("@all", "全员发放 / 紧急禁牌", "发放卡牌、强化券，或下回合起禁用卡牌"));
            rows.AddRange(view.Players.Select(entry => (entry.SteamId, RandomAdminMenuPresentation.PlayerRow(entry), RandomAdminMenuPresentation.Presence(entry))));
        }
        else if (state.Page == RandomAdminPage.Buffs)
        {
            rows.Add(("@filter", "筛选品质 · " + (state.Quality.Length == 0 ? "全部" : state.Quality), $"按品质筛选{view!.Catalog.Count}项卡牌"));
            rows.Add(("@coupons", state.Everyone ? "全员发券" : "调整强化券", "选择数量并确认，立即生效"));
            if (!state.Everyone)
            {
                rows.Add(("@owned", state.OnlyOwned ? "查看全部卡牌" : $"查看已有构筑 · {target!.Owned.Count} 张", "切换全部卡牌与持牌列表"));
                rows.Add(("@clear", "清空或重置个人 / 全队", "个人和全队操作分别列出"));
            }
            foreach (var entry in view!.Catalog)
            {
                if (state.Quality.Length != 0 && entry.Quality != state.Quality) continue;
                var current = target?.Owned.FirstOrDefault(owned => owned.Key == entry.Key);
                if (state.OnlyOwned && current is null) continue;
                var level = state.Everyone ? "" : $" · 当前{current?.Level ?? 0}级";
                rows.Add((entry.Key, RandomAdminMenuPresentation.BuffRow(entry) + level,
                    entry.Scope + (state.Everyone ? " · 发放或禁用" : " · 免费测试，沿用已用次数")));
            }
        }
        else if (state.Page == RandomAdminPage.Filter)
            rows.AddRange(new[] { "all", "B", "A", "S" }.Select(key => (key, key == "all" ? "全部品质" : RandomMenuPresentation.QualityName(key), "点击应用筛选")));
        else if (state.Page == RandomAdminPage.Actions)
        {
            var scope = buff!.Scope == "团队" ? "全队共享" : "目标个人";
            rows.Add(("detail", "查看完整说明", buff.Name));
            if (state.Everyone)
            {
                rows.Add(("give", "向全员发放 · 选择等级", "立即生效，保留更高等级"));
                rows.Add(("disable", "紧急禁用此卡牌", "下回合起清除持牌，同步移出卡池"));
            }
            else
            {
                rows.Add(("give", "给予 BUFF · 选择等级", scope + "，保留更高等级"));
                rows.Add(("set", "设置等级 · 可降低", scope + "，已有次数继续沿用"));
                rows.Add(("remove", "移除此 BUFF", scope + "，立即恢复相关属性"));
                rows.Add(("reset", "重置此 BUFF 的次数与冷却", scope + "，取消相关待执行任务"));
                rows.Add(("trigger", "手动测试此 BUFF", "正式交战时执行效果，或准备真实触发条件"));
            }
        }
        else if (state.Page == RandomAdminPage.Coupons)
        {
            foreach (int step in new[] { 1, 10, 100, -1, -10 })
                rows.Add((step.ToString(), $"数量 {step:+0;-0} 张", "仅调整拟发数量，确认后生效"));
            rows.Add(("apply", state.Everyone ? $"确认每人发放 {state.Amount} 张" :
                $"确认个人调整 {state.Amount:+0;-0;0} 张", "立即生效，全服公示"));
        }
        else if (state.Page == RandomAdminPage.Disable)
            rows.Add(("confirm", $"确认禁用「{buff!.Name}」", "下回合移除持牌及锁牌，本局不再出现"));
        else if (state.Page == RandomAdminPage.Levels)
            rows.AddRange(Enumerable.Range(1, buff!.MaxLevel).Select(level => (level.ToString(), $"{buff.Name} · {level}级", buff.Scope + " · 免费测试")));
        else if (state.Page == RandomAdminPage.Clear)
        {
            rows.Add(("personal-clear", "清空目标个人 BUFF", "保留团队 BUFF"));
            rows.Add(("team-clear", "清空目标所属全队 BUFF", "影响该逻辑队伍的所有玩家"));
            rows.Add(("personal-reset", "重置目标全部个人次数与冷却", "保留所持卡牌和等级"));
            rows.Add(("team-reset", "重置全队共享次数与冷却", "影响该逻辑队伍的所有玩家"));
        }

        var detail = state.Page == RandomAdminPage.Detail;
        var pages = detail ? RandomDescriptionRendering.Pages(buff!.DetailedDescription, true, 36, 7) : [];
        var total = detail ? pages.Count : Math.Max(1, (rows.Count + RandomAdminSlots - 1) / RandomAdminSlots);
        state.Index = Math.Clamp(state.Index, 0, total - 1);
        state.VisibleKeys = RandomAdminMenuPresentation.PageKeys(rows.Select(row => row.Key), state.VisibleKeys, state.Index, preserveSlots);
        var byKey = rows.ToDictionary(row => row.Key, StringComparer.Ordinal);
        for (var slot = 0; slot < RandomAdminSlots; slot++)
        {
            var key = slot < state.VisibleKeys.Length ? state.VisibleKeys[slot] : "";
            var exists = byKey.TryGetValue(key, out var row);
            _surface.SetVariable(player, "admin_random_row" + slot, exists ? row.Text : "");
            _surface.SetVariable(player, "admin_random_hint" + slot, exists ? row.Hint : "");
            _surface.SetClass(player, "admin_random_row_" + slot + "_host", "Hidden", !exists);
        }
        _surface.SetClass(player, "admin_random_detail", "Hidden", !detail);
        _surface.SetVariable(player, "admin_random_buff", detail ? RandomAdminMenuPresentation.BuffRow(buff!) : "");
        _surface.SetVariable(player, "admin_random_description", detail ? pages[state.Index].Plain : "");
        if (detail) RandomDescriptionRendering.Paint(state.DescriptionPaint, _surface, player, "rb_admin_detail_text",
            buff!.Quality, pages[state.Index], 7);
        _surface.SetVariable(player, "admin_random_page", !detail && rows.Count == 0 ? (state.Page == RandomAdminPage.Buffs ? "尚未选择 BUFF" : "暂无本局玩家状态")
            : $"第 {state.Index + 1}/{total} 页{(detail ? "" : $" · 共 {rows.Count} 项")}");
        _surface.SetClass(player, "admin_random_prev_host", "Hidden", state.Index == 0);
        _surface.SetClass(player, "admin_random_next_host", "Hidden", state.Index >= total - 1);
        _surface.SetClass(player, "admin_random_refresh_host", "Hidden", detail);
        _surface.SetVariable(player, "admin_random_back_label", state.Page == RandomAdminPage.Players ? "返回快捷指令" : state.Page == RandomAdminPage.Buffs ? "返回玩家列表" : "返回上一级");
    }

    private void ExecuteAdminRandom(CCSPlayerController administrator, RandomAdminMenuState state,
        string operation, string card, int level = 1, bool team = false)
    {
        var api = CaorenCupRandomAccess.TryGet();
        var result = api?.Debug(administrator, new(operation, state.Target, card, level, state.Revision, team));
        Chat(administrator.SteamID.ToString(), result?.Message ?? "随机乱斗服务暂不可用。");
        if (result?.Success != true || operation == "trigger") return;
        state.Page = card.Length == 0 || operation == "disable" ? RandomAdminPage.Buffs : RandomAdminPage.Actions;
    }

    private void RefreshAdminRandomMenus()
    {
        if (VoteNow < _nextRandomAdminRefresh) return;
        _nextRandomAdminRefresh = VoteNow + 1;
        if (_adminVoteViews.Count == 0) return;
        foreach (var player in VoteHumans())
        {
            var sid = player.SteamID.ToString();
            if (!_navigator.HasSession(sid) || !_adminVoteViews.TryGetValue(sid, out var view)) continue;
            if (view == AdminVoteView.Home) RenderAdminModeAvailability(player);
            if (view == AdminVoteView.Ability && !AbilityMenuAvailable) SetAdminVoteView(player, AdminVoteView.Home);
            if (view != AdminVoteView.Random) continue;
            if (RandomAdminState(sid).Chaos != null ? ChaosAdminAvailable : RandomMenuAvailable)
                RenderAdminRandomMenu(player, preserveSlots: true);
            else SetAdminVoteView(player, AdminVoteView.Home);
        }
    }
}
