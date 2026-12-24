using CaorenCup.Contracts;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Features.InGameMenu;

public sealed partial class CaorenCupInGameMenuPlugin
{
    private enum ChaosAdminPage { Home, Games, Modifiers, BanGame, BanModifier }

    private sealed class ChaosAdminState
    {
        public ChaosAdminPage Page;
        public int Index;
        public string? Game;
        public readonly List<string> Modifiers = [];
        public long Revision = -1;
        public string[] Visible = [];

        public string Heading => Page switch
        {
            ChaosAdminPage.Games => "指定玩法",
            ChaosAdminPage.Modifiers => "搭配小修改",
            ChaosAdminPage.BanGame => "禁用玩法",
            ChaosAdminPage.BanModifier => "禁用小修改",
            _ => "规则轮盘"
        };

        public void Open(ChaosAdminPage page, string? game = null)
        {
            Page = page;
            Game = game;
            Modifiers.Clear();
            Index = 0;
        }
    }

    private static IChaosAdminSource? ChaosAdmin => CaorenCupGameModeRegistry.Find("chaos") as IChaosAdminSource;
    private static bool ChaosAdminAvailable => ChaosAdmin?.IsRunning == true;

    private bool HandleChaosAdminClick(CCSPlayerController player, string button)
    {
        var sid = player.SteamID.ToString();
        var view = _adminVoteViews.GetValueOrDefault(sid);
        if (button == "admin_random_open" && ChaosAdminAvailable)
        {
            if (IsVoteAdministrator(player) && IsQuickView(view))
            {
                _randomAdminMenus[sid] = new() { Chaos = new() };
                SetAdminVoteView(player, AdminVoteView.Random);
            }
            return true;
        }
        if (view != AdminVoteView.Random || !_randomAdminMenus.TryGetValue(sid, out var menu)
            || menu.Chaos is not { } state) return false;
        if (!IsVoteAdministrator(player)) { ClosePlayerMenu(player); return true; }
        if (!ChaosAdminAvailable) { SetAdminVoteView(player, AdminVoteView.Home); return true; }
        switch (button)
        {
            case "admin_random_back": BackChaosAdmin(player, state); return true;
            case "admin_random_prev": state.Index = Math.Max(0, state.Index - 1); break;
            case "admin_random_next": state.Index++; break;
            case "admin_random_refresh":
                state.Open(ChaosAdminPage.Home);
                state.Revision = -1;
                break;
            default:
                const string prefix = "admin_random_row_";
                if (!button.StartsWith(prefix, StringComparison.Ordinal) ||
                    !int.TryParse(button.AsSpan(prefix.Length), out var slot)) return false;
                if (slot < 0 || slot >= state.Visible.Length) return true;
                SelectChaosRow(player, state, state.Visible[slot]);
                break;
        }
        RenderChaosAdmin(player, state);
        return true;
    }

    private void BackChaosAdmin(CCSPlayerController player, ChaosAdminState state)
    {
        if (state.Page == ChaosAdminPage.Home) { SetAdminVoteView(player, AdminVoteView.Home); return; }
        state.Open(state.Game != null ? ChaosAdminPage.Games : ChaosAdminPage.Home);
        RenderChaosAdmin(player, state);
    }

    private void SelectChaosRow(CCSPlayerController player, ChaosAdminState state, string key)
    {
        var api = ChaosAdmin;
        var snapshot = api?.GetChaosAdminView(player);
        if (api == null || snapshot == null) return;
        string sid = player.SteamID.ToString();
        if (state.Revision != snapshot.Revision)
        {
            Chat(sid, "回合或安排已更新，请重新选择。");
            return;
        }

        void Execute(string operation, params string[] arguments)
        {
            var result = api.ManageChaos(player, state.Revision, operation, arguments);
            if (result.Message.Length > 0) Chat(sid, result.Message);
            if (result.Success)
            {
                state.Open(ChaosAdminPage.Home);
                state.Revision = -1;
            }
        }

        switch (state.Page)
        {
            case ChaosAdminPage.Home:
                if (key == "games") state.Open(ChaosAdminPage.Games);
                else if (key == "mods")
                {
                    state.Open(ChaosAdminPage.Modifiers);
                    state.Modifiers.AddRange(snapshot.ScheduledItems);
                }
                else if (key == "banGame") state.Open(ChaosAdminPage.BanGame);
                else if (key == "banMod") state.Open(ChaosAdminPage.BanModifier);
                else Execute(key);
                break;
            case ChaosAdminPage.Games:
                state.Open(ChaosAdminPage.Modifiers, key);
                if (snapshot.ScheduledGame == key) state.Modifiers.AddRange(snapshot.ScheduledItems);
                break;
            case ChaosAdminPage.Modifiers:
                if (key == "apply") Execute(state.Game ?? "mods", state.Modifiers.ToArray());
                else if (state.Modifiers.Contains(key)) state.Modifiers.Remove(key);
                else if (state.Modifiers.Count < snapshot.MaxModifiers) state.Modifiers.Add(key);
                else Chat(sid, $"最多搭配 {snapshot.MaxModifiers} 条小修改，请先取消一条。");
                break;
            case ChaosAdminPage.BanGame:
            case ChaosAdminPage.BanModifier:
                Execute("ban", key);
                break;
        }
    }

    private static List<(string Key, string Text, string Hint)> ChaosRows(ChaosAdminState state, ChaosAdminView data)
    {
        if (state.Page == ChaosAdminPage.Home)
            return [
                ("current", "查看当前完整规则", "完整说明仅发给自己"),
                ("next", "查看下一回合安排", data.Next),
                ("games", "指定玩法和小修改", "先选玩法，可不加小修改"),
                ("mods", "单独指定小修改", data.ScheduledGame == null ? "从兼容玩法中随机选择" : "修改已指定玩法的搭配"),
                ("cancel", "取消下一组指定或重抽", "恢复原有轮换"),
                ("repeat", "重复当前组", "沿用相同玩法和小修改"),
                ("reroll", "下一组重新随机", "替换待执行安排，提前轮换"),
                ("banGame", "临时禁用玩法", "下一组起至本场结束"),
                ("banMod", "临时禁用小修改", "下一组起至本场结束")
            ];

        var rows = new List<(string, string, string)>();
        if (state.Page == ChaosAdminPage.Modifiers)
        {
            var game = data.Games.FirstOrDefault(g => g.Id == (state.Game ?? data.ScheduledGame));
            var selected = data.Modifiers.Where(m => state.Modifiers.Contains(m.Id)).Select(m => m.Name);
            rows.Add(("apply", "确认指定 · " + (game?.Name ?? "兼容玩法随机"),
                state.Modifiers.Count == 0 ? "不添加小修改" : string.Join("＋", selected)));
            foreach (var mod in data.Modifiers.Where(m => game?.Allow?.Contains(m.Id) ?? true))
                rows.Add((mod.Id, (state.Modifiers.Contains(mod.Id) ? "已选 · " : "") + mod.Id + " " + mod.Name, mod.Hint));
            return rows;
        }
        var entries = state.Page == ChaosAdminPage.BanModifier ? data.Modifiers : data.Games;
        foreach (var item in entries)
            rows.Add((item.Id, item.Id + " " + item.Name, state.Page == ChaosAdminPage.Games ? item.Hint : "点击禁用至本场结束"));
        return rows;
    }

    private void RenderChaosAdmin(CCSPlayerController player, ChaosAdminState state)
    {
        if (!IsHuman(player) || !IsVoteAdministrator(player)) { ClosePlayerMenu(player); return; }
        if (ChaosAdmin?.GetChaosAdminView(player) is not { } data)
        {
            SetAdminVoteView(player, AdminVoteView.Home);
            return;
        }
        if (state.Revision >= 0 && state.Revision != data.Revision)
        {
            // A concurrent change must never turn the previously displayed row into a different action.
            state.Visible = [];
            _surface.SetVariable(player, "admin_random_summary", "回合或安排已更新，请点击刷新");
            _surface.SetVariable(player, "admin_random_usage", "");
            for (int slot = 0; slot < RandomAdminSlots; slot++)
                _surface.SetClass(player, "admin_random_row_" + slot + "_host", "Hidden", true);
            return;
        }
        state.Revision = data.Revision;
        RenderAdminNavigation(player);
        var rows = ChaosRows(state, data);
        int pinned = state.Page == ChaosAdminPage.Modifiers ? 1 : 0;
        int slots = RandomAdminSlots - pinned;
        var total = Math.Max(1, (rows.Count - pinned + slots - 1) / slots);
        state.Index = Math.Clamp(state.Index, 0, total - 1);
        var visible = rows.Take(pinned).Concat(rows.Skip(pinned + state.Index * slots).Take(slots)).ToArray();
        state.Visible = visible.Select(row => row.Key).ToArray();
        _surface.SetVariable(player, "admin_random_title", state.Heading);
        _surface.SetVariable(player, "admin_random_state", $"第 {data.Round} 回合 · {data.Current}");
        _surface.SetVariable(player, "admin_random_summary", data.Next);
        _surface.SetVariable(player, "admin_random_usage", state.Page == ChaosAdminPage.Modifiers
            ? $"已选 {state.Modifiers.Count}/{data.MaxModifiers} 条，点击首行确认" : "不改变当前组；注意脚底先完成身份交换");
        for (int slot = 0; slot < RandomAdminSlots; slot++)
        {
            bool shown = slot < visible.Length;
            _surface.SetVariable(player, "admin_random_row" + slot, shown ? visible[slot].Text : "");
            _surface.SetVariable(player, "admin_random_hint" + slot, shown ? visible[slot].Hint : "");
            _surface.SetClass(player, "admin_random_row_" + slot + "_host", "Hidden", !shown);
        }
        _surface.SetClass(player, "admin_random_detail", "Hidden", true);
        _surface.SetVariable(player, "admin_random_page", rows.Count == 0 ? "没有可选项目" : $"第 {state.Index + 1}/{total} 页 · 共 {rows.Count - pinned} 项");
        _surface.SetClass(player, "admin_random_prev_host", "Hidden", state.Index == 0);
        _surface.SetClass(player, "admin_random_next_host", "Hidden", state.Index >= total - 1);
        _surface.SetClass(player, "admin_random_refresh_host", "Hidden", false);
        _surface.SetVariable(player, "admin_random_back_label", state.Page == ChaosAdminPage.Home ? "返回快捷指令" : "返回上一级");
    }
}
