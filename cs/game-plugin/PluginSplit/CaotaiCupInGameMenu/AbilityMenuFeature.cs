using CaotaiCup.Contracts;
using CounterStrikeSharp.API.Core;

namespace CaotaiCup.Features.InGameMenu;

/// <summary>
/// 管理员菜单的异能职业分配页:在线玩家列表 → 职业列表。
/// 布局是静态行,因此用固定 6 个占位行 + 变量填充实现数据驱动,未使用的行整行隐藏。
/// </summary>
public sealed partial class CaotaiCupInGameMenuPlugin
{
    private const int AbilityMenuSlots = 6;

    internal enum AbilityMenuMode { Players, Roles, ConfirmClear }

    internal sealed class AbilityMenuState
    {
        public AbilityMenuMode Mode = AbilityMenuMode.Players;
        public int Page;
        public int PlayerPage;
        public CaotaiCupAbilitySeatInfo? Target;
        public string? TargetName => Target?.IsBot == true ? $"{Target.PlayerName} [BOT]" : Target?.PlayerName;
        public int PlayerSlot;
        public double SelectedAt;
        public AbilityMenuRow[] VisibleRows = [];
    }

    /// <summary>一行的完整文案、悬停提示与点击后要下发的数据。Row 是按钮上直接可见的文字。</summary>
    internal readonly record struct AbilityMenuRow(string Row, string Hint,
        CaotaiCupAbilitySeatInfo? Player = null, string? AbilityId = null);

    private readonly Dictionary<string, AbilityMenuState> _abilityMenuStates = new();
    private double _nextAbilityRefresh;
    private static bool AbilityMenuAvailable =>
        CaotaiCupMatchAdministration.GetActiveGameModeId(CaotaiCupCoreAccess.TryGet()?.GameModes) == "ability" &&
        CaotaiCupAbilityAccess.TryGet() is not null;

    private AbilityMenuState GetAbilityMenuState(string steamId)
    {
        if (!_abilityMenuStates.TryGetValue(steamId, out var state))
        {
            state = new AbilityMenuState();
            _abilityMenuStates[steamId] = state;
        }
        return state;
    }

    internal static void ResetAbilityMenuState(AbilityMenuState state)
    {
        if (state.Mode != AbilityMenuMode.Players) state.Page = state.PlayerPage;
        state.Mode = AbilityMenuMode.Players;
        state.Target = null;
        state.VisibleRows = [];
    }

    private bool HandleAdminAbilityClick(CCSPlayerController player, string buttonId)
    {
        var sid = player.SteamID.ToString();
        var view = _adminVoteViews.GetValueOrDefault(sid);
        if (buttonId == "admin_ability_open")
        {
            if (IsQuickView(view) && AbilityMenuAvailable)
            {
                _abilityMenuStates[sid] = new();
                SetAdminVoteView(player, AdminVoteView.Ability);
            }
            return true;
        }
        if (view != AdminVoteView.Ability) return false;
        if (!IsVoteAdministrator(player)) return true;
        if (!AbilityMenuAvailable) { SetAdminVoteView(player, AdminVoteView.Home); return true; }

        var state = GetAbilityMenuState(sid);
        switch (buttonId)
        {
            case "ability_back":
                if (state.Mode != AbilityMenuMode.Players)
                {
                    ResetAbilityMenuState(state);
                    RenderAbilityMenu(player);
                }
                else SetAdminVoteView(player, AdminVoteView.Home);
                return true;
            case "ability_prev":
                state.Page = Math.Max(0, state.Page - 1);
                RenderAbilityMenu(player);
                return true;
            case "ability_next":
                state.Page++;
                RenderAbilityMenu(player);
                return true;
        }

        if (buttonId != "ability_clear" && !buttonId.StartsWith("ability_row_", StringComparison.Ordinal))
            return false;
        if (CaotaiCupAbilityAccess.TryGet() is not { } ability) return true;
        var command = HandleAbilitySelection(state, ability, buttonId, message => Chat(sid, message), VoteNow);
        if (command is not null) ExecAsPlayer(sid, command);
        RenderAbilityMenu(player);
        return true;
    }

    internal static string? HandleAbilitySelection(AbilityMenuState state, ICaotaiCupAbilityApi ability,
        string buttonId, Action<string> notify, double now)
    {
        if (buttonId == "ability_clear")
        {
            if (state.Mode == AbilityMenuMode.Players)
            {
                state.PlayerPage = state.Page;
                state.Mode = AbilityMenuMode.ConfirmClear;
                state.Page = 0;
                state.VisibleRows = [];
            }
            return null;
        }

        const string prefix = "ability_row_";
        if (!buttonId.StartsWith(prefix, StringComparison.Ordinal)
            || !int.TryParse(buttonId.AsSpan(prefix.Length), out var slot)
            || (uint)slot >= state.VisibleRows.Length) return null;

        var row = state.VisibleRows[slot];
        if (state.Mode == AbilityMenuMode.ConfirmClear)
        {
            ResetAbilityMenuState(state);
            return slot == 0 ? "css_ability_roles_clear" : null;
        }

        // 职业页复用同一组行按钮，双击玩家不应连带选中下一页同一位置的职业。
        if (state.Mode == AbilityMenuMode.Roles && state.PlayerSlot == slot && now - state.SelectedAt is >= 0 and < .2)
            return null;

        // 按实际显示的身份处理；有人掉线或列表换序不能把操作转给补位玩家。
        var target = row.Player ?? state.Target;
        if (target is null || !ability.OnlinePlayers.Any(p => p.SteamId == target.SteamId && p.UserId == target.UserId))
        {
            notify("该玩家已离开或重新连接，请重新选择。");
            ResetAbilityMenuState(state);
            return null;
        }
        if (state.Mode == AbilityMenuMode.Players)
        {
            state.PlayerPage = state.Page;
            state.Mode = AbilityMenuMode.Roles;
            state.Page = 0;
            state.Target = target;
            state.PlayerSlot = slot;
            state.SelectedAt = now;
            state.VisibleRows = [];
            return null;
        }

        ResetAbilityMenuState(state);
        if (!ability.Roles.Any(role => role.Enabled && role.AbilityId == row.AbilityId))
        {
            notify("该职业已不可用，请重新选择。");
            return null;
        }
        // bot 昵称可能有空格，沿用用户编号定位。
        var selector = target.UserId > 0 ? $"#{target.UserId}" : target.SteamId;
        return $"css_ability_role {selector} {row.AbilityId}";
    }

    internal static List<AbilityMenuRow> BuildAbilityRows(AbilityMenuState state, ICaotaiCupAbilityApi? ability)
    {
        var rows = CreateAbilityRows(state, ability);
        state.Page = Math.Clamp(state.Page, 0, Math.Max(0, (rows.Count - 1) / AbilityMenuSlots));
        state.VisibleRows = rows.Skip(state.Page * AbilityMenuSlots).Take(AbilityMenuSlots).ToArray();
        return rows;
    }

    private static List<AbilityMenuRow> CreateAbilityRows(AbilityMenuState state, ICaotaiCupAbilityApi? ability)
    {
        if (ability is null) return [];
        if (state.Mode == AbilityMenuMode.ConfirmClear)
            return [new("确认清空全部分配", "将移除所有手动分配的职业，包括已离线玩家。")];

        if (state.Mode == AbilityMenuMode.Players)
        {
            var nameById = ability.Roles.ToDictionary(role => role.AbilityId, role => role.DisplayName, StringComparer.Ordinal);
            var rows = new List<AbilityMenuRow>();
            foreach (var seat in ability.OnlinePlayers)
            {
                var hasRole = !string.IsNullOrEmpty(seat.AbilityId);
                var roleName = hasRole ? nameById.GetValueOrDefault(seat.AbilityId, seat.AbilityId) : "无";
                var displayName = seat.IsBot ? $"{seat.PlayerName} [BOT]" : seat.PlayerName;
                rows.Add(new AbilityMenuRow(
                    $"{displayName} · {roleName} · {(hasRole ? "更改" : "分配")}",
                    hasRole ? $"当前职业：{roleName} · 点击后可更改" : "还没有分配职业 · 点击后选择",
                    Player: seat));
            }
            return rows;
        }

        return ability.Roles
            .Where(role => role.Enabled)
            .OrderBy(role => role.AbilityId, StringComparer.Ordinal)
            .Select(role => new AbilityMenuRow(
                $"{role.DisplayName} · 选择", $"职业 ID：{role.AbilityId}", AbilityId: role.AbilityId))
            .ToList();
    }

    private void RenderAbilityMenu(CCSPlayerController player)
    {
        var sid = player.SteamID.ToString();
        var state = GetAbilityMenuState(sid);
        var ability = CaotaiCupAbilityAccess.TryGet();
        RenderAdminNavigation(player);

        _surface.SetVariable(player, "ability_state", ability is null
            ? "异能模式插件未加载，无法分配职业"
            : ability.StatusText);

        var rows = BuildAbilityRows(state, ability);
        var pageCount = Math.Max(1, (rows.Count + AbilityMenuSlots - 1) / AbilityMenuSlots);
        var header = state.Mode switch
        {
            AbilityMenuMode.ConfirmClear => "确认清空全部手动分配？",
            AbilityMenuMode.Roles => $"职业 · {state.TargetName}",
            _ => "异能职业分配"
        };
        var empty = state.Mode == AbilityMenuMode.Players
            ? "当前没有可分配的在线玩家(观察位不计入)"
            : "没有已放行的职业,请先在 ability-roles.json 中开启";
        _surface.SetVariable(player, "ability_page", rows.Count == 0
            ? empty
            : $"{header} · 第 {state.Page + 1}/{pageCount} 页 · 共 {rows.Count} 项");

        for (var i = 0; i < AbilityMenuSlots; i++)
        {
            var has = i < state.VisibleRows.Length;
            _surface.SetVariable(player, "ability_row" + i, has ? state.VisibleRows[i].Row : "");
            _surface.SetVariable(player, "ability_hint" + i, has ? state.VisibleRows[i].Hint : "");
            _surface.SetClass(player, "ability_row_" + i, "Hidden", !has);
        }

        _surface.SetClass(player, "ability_prev_host", "Hidden", state.Page == 0);
        _surface.SetClass(player, "ability_next_host", "Hidden", state.Page >= pageCount - 1);
        _surface.SetClass(player, "ability_clear_host", "Hidden", state.Mode != AbilityMenuMode.Players || ability is null);
        _surface.SetClass(player, "ability_back_host", "Hidden", state.Mode == AbilityMenuMode.Players);
        _surface.SetVariable(player, "ability_back_label", "返回玩家列表");
    }

    /// <summary>在线玩家或职业列表变化时刷新当前停留在异能页的管理员;玩家列表每 1 秒最多刷新一次。</summary>
    private void RefreshAbilityMenus()
    {
        if (VoteNow < _nextAbilityRefresh) return;
        _nextAbilityRefresh = VoteNow + 1.0;
        if (!_adminVoteViews.ContainsValue(AdminVoteView.Ability)) return;
        foreach (var player in VoteHumans())
        {
            var sid = player.SteamID.ToString();
            if (_adminVoteViews.GetValueOrDefault(sid) != AdminVoteView.Ability) continue;
            if (!IsVoteAdministrator(player)) continue;
            RenderAbilityMenu(player);
        }
    }
}
