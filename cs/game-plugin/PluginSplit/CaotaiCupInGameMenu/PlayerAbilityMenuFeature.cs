using CaotaiCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;

namespace CaotaiCup.Features.InGameMenu;

public sealed partial class CaotaiCupInGameMenuPlugin
{
    private const int PlayerAbilityRows = 5;
    internal enum PlayerAbilityTab { Draft, Catalog, Mine }

    internal sealed class PlayerAbilityMenuState
    {
        public PlayerAbilityTab Tab { get; set; }
        public int Page { get; set; }
        public string? FocusedRole { get; set; }
        public string[] Rows { get; set; } = [];
        public GameAbilityMenuView? LastView { get; set; }
        public (string Match, string Round, int Price)? PendingPurchase { get; set; }
        public Dictionary<string, string> Text { get; } = new(StringComparer.Ordinal);
        public Dictionary<(string Id, string Class), bool> Classes { get; } = new();

        public void InvalidateSurface()
        {
            Rows = [];
            LastView = null;
            Text.Clear();
            Classes.Clear();
        }
    }

    private readonly Dictionary<string, PlayerAbilityMenuState> _playerAbilityMenus = new(StringComparer.Ordinal);

    private static bool PlayerAbilityMenuAvailable(CCSPlayerController player) =>
        CaotaiCupGameAbilityMenuAccess.Current?.Read(player) is not null || CaotaiCupAbilityAccess.TryGet()?.IsRunning == true;

    private void OpenPlayerAbilityMenu(CCSPlayerController player)
    {
        if (!PlayerAbilityMenuAvailable(player)) return;
        var view = CaotaiCupGameAbilityMenuAccess.Current?.Read(player);
        _playerAbilityMenus[player.SteamID.ToString()] = new()
        {
            Tab = view?.Phase is "AbilityBan" or "AbilityDraft" ? PlayerAbilityTab.Draft : PlayerAbilityTab.Mine,
        };
        SetPersonalView(player, PersonalView.Ability);
    }

    private bool HandlePlayerAbilityClick(CCSPlayerController player, string id)
    {
        if (!id.StartsWith("player_ability_", StringComparison.Ordinal)
            || !_playerAbilityMenus.TryGetValue(player.SteamID.ToString(), out var menu)) return false;
        switch (id)
        {
            case "player_ability_draft": menu.Tab = PlayerAbilityTab.Draft; break;
            case "player_ability_catalog": menu.Tab = PlayerAbilityTab.Catalog; break;
            case "player_ability_mine": menu.Tab = PlayerAbilityTab.Mine; break;
            case "player_ability_prev": menu.Page--; break;
            case "player_ability_next": menu.Page++; break;
            case "player_ability_confirm":
                if (menu.Tab == PlayerAbilityTab.Draft && menu.LastView?.Seat is { CanAct: true } seat)
                    SubmitPlayerAbilityAction(player, menu.LastView, new("confirm", ExpectedSelection: seat.Selected));
                break;
            case "player_ability_buy":
                if (menu.Tab == PlayerAbilityTab.Mine && CaotaiCupAbilityAccess.TryGet() is IAbilityPersonalMenu personal
                    && personal.ReadPersonalAbility(player) is { MatchId: { } matchId, RoundKey: { } roundKey } offer)
                    menu.PendingPurchase = (matchId, roundKey, offer.NextChargePrice);
                break;
            case "player_ability_buy_yes":
                if (menu.Tab == PlayerAbilityTab.Mine && menu.PendingPurchase is { } purchase)
                {
                    menu.PendingPurchase = null;
                    (CaotaiCupAbilityAccess.TryGet() as IAbilityPersonalMenu)?.PurchaseCharge(player, purchase.Match, purchase.Round, purchase.Price);
                }
                break;
            case "player_ability_buy_no": menu.PendingPurchase = null; break;
            default:
                const string rowPrefix = "player_ability_row_";
                if (!id.StartsWith(rowPrefix, StringComparison.Ordinal) || !int.TryParse(id[rowPrefix.Length..], out var index)
                    || (uint)index >= menu.Rows.Length) return true;
                var roleId = menu.Rows[index];
                menu.FocusedRole = roleId;
                if (menu.Tab == PlayerAbilityTab.Draft && menu.LastView?.Seat is { CanAct: true } active
                    && !active.Blocked.Contains(roleId))
                    SubmitPlayerAbilityAction(player, menu.LastView, new("select", roleId, !active.Selected.Contains(roleId)));
                break;
        }
        if (id is "player_ability_draft" or "player_ability_catalog" or "player_ability_mine")
        {
            menu.Page = 0;
            menu.FocusedRole = null;
            menu.PendingPurchase = null;
        }
        RenderPlayerAbilityMenu(player);
        return true;
    }

    private static void SubmitPlayerAbilityAction(CCSPlayerController player, GameAbilityMenuView view, GameAbilityMenuAction action)
    {
        if (CaotaiCupGameAbilityMenuAccess.Current?.Submit(player, view, action) != true)
            CaotaiCupChat.PrintToChat(player, "禁选状态已更新或正在提交，请稍后重试。");
    }

    private void RefreshPlayerAbilityMenus()
    {
        if (_personalViews.Count == 0) return;
        foreach (var player in Utilities.GetPlayers().Where(IsHuman))
        {
            if (!_personalViews.TryGetValue(player.SteamID.ToString(), out var view)) continue;
            _personalSurface.SetClass(player, "player_ability_open", "Hidden", !PlayerAbilityMenuAvailable(player) && view != PersonalView.Ability);
            if (view == PersonalView.Ability) RenderPlayerAbilityMenu(player);
        }
    }

    private void RenderPlayerAbilityMenu(CCSPlayerController player)
    {
        if (!_playerAbilityMenus.TryGetValue(player.SteamID.ToString(), out var menu)) return;
        var view = CaotaiCupGameAbilityMenuAccess.Current?.Read(player);
        var seat = view?.Seat;
        var ability = CaotaiCupAbilityAccess.TryGet();
        IReadOnlyList<GameAbilityRole> catalog = view?.Catalog ?? (ability as IAbilityRoleCatalogSource)?.AbilityCatalog
            ?? ability?.Roles.Select(role =>
            new GameAbilityRole(role.AbilityId, role.DisplayName, "", "", role.Enabled, role.AbilityId == "istaru")).ToArray() ?? [];
        menu.LastView = view;
        void Text(string name, string text)
        {
            if (menu.Text.TryGetValue(name, out var old) && old == text) return;
            menu.Text[name] = text;
            _personalSurface.SetVariable(player, name, text);
        }
        void Class(string id, string className, bool enabled)
        {
            var key = (id, className);
            if (menu.Classes.TryGetValue(key, out var old) && old == enabled) return;
            menu.Classes[key] = enabled;
            _personalSurface.SetClass(player, id, className, enabled);
        }
        var personal = menu.Tab == PlayerAbilityTab.Mine ? (ability as IAbilityPersonalMenu)?.ReadPersonalAbility(player) : null;
        if (menu.PendingPurchase is { } pending
            && (personal?.MatchId != pending.Match || personal.RoundKey != pending.Round || personal.NextChargePrice != pending.Price))
            menu.PendingPurchase = null;
        var roles = menu.Tab switch
        {
            PlayerAbilityTab.Catalog => catalog,
            PlayerAbilityTab.Draft when seat is not null => catalog.Where(role => role.Available).ToArray(),
            _ => [],
        };
        var pageCount = Math.Max(1, (roles.Count + PlayerAbilityRows - 1) / PlayerAbilityRows);
        menu.Page = Math.Clamp(menu.Page, 0, pageCount - 1);
        var rows = roles.Skip(menu.Page * PlayerAbilityRows).Take(PlayerAbilityRows).ToArray();
        menu.Rows = rows.Select(role => role.Id).ToArray();
        for (var i = 0; i < PlayerAbilityRows; i++)
        {
            var visible = i < rows.Length;
            Class("player_ability_row_" + i, "Hidden", !visible);
            Text("pability_row" + i, visible ? rows[i].Name : "");
            Text("pability_tag" + i, visible ? RoleLabel(rows[i], view, menu.Tab == PlayerAbilityTab.Catalog) : "");
            var canSelect = visible && menu.Tab == PlayerAbilityTab.Draft && seat is { CanAct: true }
                && !seat.Blocked.Contains(rows[i].Id);
            Text("pability_tip" + i, !visible ? "" : canSelect ? "查看或调整当前选择" : "查看技能说明");
        }
        var detail = catalog.FirstOrDefault(role => role.Id == menu.FocusedRole);
        var buying = menu.PendingPurchase is not null;
        var personalStatus = personal?.Status;
        foreach (var (id, tab) in new[] { ("draft", PlayerAbilityTab.Draft), ("catalog", PlayerAbilityTab.Catalog), ("mine", PlayerAbilityTab.Mine) })
            Class("player_ability_" + id, "CaorenTabSelected", menu.Tab == tab);
        Text("pability_page", roles.Count > PlayerAbilityRows ? $"第 {menu.Page + 1} / {pageCount} 页" : "");
        Text("pability_status", menu.Tab switch
        {
            PlayerAbilityTab.Draft => DescribePlayerAbilityDraft(view, seat),
            PlayerAbilityTab.Catalog => "选择职业查看被动和主动技能。",
            _ => personalStatus is not null ? $"{personalStatus.Role} · {personalStatus.Charge} · {personalStatus.Status}" : "比赛开始后显示本人的职业和充能。",
        });
        var detailText = menu.Tab == PlayerAbilityTab.Mine
            ? menu.PendingPurchase is { } offer ? $"确认花费 ${offer.Price} 购买 1 点充能？" : personalStatus is not null
                ? string.Join("  ", new[] { "/ult 释放主动技能。", personalStatus.Effect, personalStatus.ChargeRule, personalStatus.Preview, personalStatus.Countdown }
                    .Where(text => !string.IsNullOrWhiteSpace(text))) : ""
            : detail is not null && detail.Passive.Length > 0 ? $"被动：{detail.Passive}  主动：{detail.Active}" : "";
        Text("pability_detail", detailText);
        Text("pability_team", menu.Tab == PlayerAbilityTab.Draft && seat is not null
            ? string.Join(" · ", seat.Teammates.Select(mate => $"{mate.Name}：{(mate.Choices.Length == 0 ? "无选择" : string.Join("、", mate.Choices.Select(id => catalog.FirstOrDefault(role => role.Id == id)?.Name ?? id)))}{(mate.Confirmed ? " ✓" : "")}"))
            : buying ? "" : personalStatus?.Prompt ?? "");
        foreach (var (id, hidden) in new (string, bool)[]
        {
            ("prev", menu.Page == 0), ("next", menu.Page >= pageCount - 1),
            ("confirm", menu.Tab != PlayerAbilityTab.Draft || seat is not { CanAct: true }
                || (seat.Mode == "pick" && seat.Selected.Length == 0)),
            ("buy", menu.Tab != PlayerAbilityTab.Mine || personal?.RoundKey is null || buying),
            ("buy_yes", !buying), ("buy_no", !buying),
        })
            Class("player_ability_" + id, "Hidden", hidden);
    }

    internal static string RoleLabel(GameAbilityRole role, GameAbilityMenuView? view, bool catalog)
    {
        var seat = view?.Seat;
        if (!role.Available) return "未开放";
        if (view?.Banned.Contains(role.Id) == true) return "已禁用";
        if (seat?.Blocked.Contains(role.Id) == true) return "已被选定";
        if (catalog) return role.GlobalUnique ? "可用 · 全场唯一" : "本局可用";
        return seat?.Selected.Contains(role.Id) == true ? (seat.Confirmed ? "已锁定" : "已选") : "";
    }

    private static string DescribePlayerAbilityDraft(GameAbilityMenuView? view, GameAbilitySeat? seat)
    {
        if (view?.Phase is not ("AbilityBan" or "AbilityDraft")) return "目前没有进行中的禁选。";
        if (seat is null) return "使用本场已绑定的参赛账号才能操作。";
        var seconds = Math.Max(0, (int)Math.Ceiling((seat.Deadline - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) / 1000.0));
        var phase = seat.Mode == "ban" ? $"暗禁 · {seat.Selected.Length} / {seat.Limit}" : $"职业选择 · 第 {seat.Batch} / {seat.BatchCount} 批";
        var status = seat.Confirmed ? "已确认" : seat.CanAct ? "选择后确认" : "等待当前操作完成或轮到你";
        return $"{phase} · 剩余 {seconds} 秒 · {status}";
    }
}
