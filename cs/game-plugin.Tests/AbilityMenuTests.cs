using System.Collections.Generic;
using CaotaiCup.Contracts;
using CaotaiCup.Features.InGameMenu;
using Xunit;
using static CaotaiCup.Features.InGameMenu.CaotaiCupInGameMenuPlugin;

namespace CaotaiCup.GamePlugin.Tests;

/// <summary>异能职业分配菜单的导航与命令下发测试。</summary>
public sealed class AbilityMenuTests
{
    [Fact]
    public void Returning_from_vote_keeps_the_selected_page_but_not_a_destroyed_surfaces_cache()
    {
        var state = new PlayerAbilityMenuState
        {
            Tab = PlayerAbilityTab.Catalog, Page = 1, FocusedRole = "tank", Rows = ["tank"],
            LastView = new GameAbilityMenuView("match", "turn", "AbilityDraft", [], [], null)
        };
        state.Text["pability_row0"] = "坦克";
        state.Classes[("player_ability_row_0", "Hidden")] = false;

        state.InvalidateSurface();

        Assert.Empty(state.Text);
        Assert.Empty(state.Classes);
        Assert.Empty(state.Rows);
        Assert.Null(state.LastView);
        Assert.Equal(PlayerAbilityTab.Catalog, state.Tab);
        Assert.Equal(1, state.Page);
        Assert.Equal("tank", state.FocusedRole);
    }

    [Fact]
    public void Personal_catalog_never_labels_a_banned_or_claimed_role_as_available()
    {
        var role = new GameAbilityRole("tank", "坦克", "", "", true, false);
        var seat = new GameAbilitySeat(PlayerSid, "pick", true, false, 0, 1, 1, 1, [], ["tank"], []);
        var view = new GameAbilityMenuView("match", "turn", "AbilityDraft", ["tank"], [role], seat);
        Assert.Equal("已禁用", CaotaiCupInGameMenuPlugin.RoleLabel(role, view, catalog: true));
        Assert.Equal("已禁用", CaotaiCupInGameMenuPlugin.RoleLabel(role, view, catalog: false));
        Assert.Equal("已被选定", CaotaiCupInGameMenuPlugin.RoleLabel(role, view with { Banned = [] }, catalog: true));
        Assert.Equal("本局可用", CaotaiCupInGameMenuPlugin.RoleLabel(role, null, catalog: true));
    }

    [Fact]
    public void Quick_assignment_uses_the_displayed_player_and_does_not_follow_a_reused_user_id()
    {
        var api = BuildApi();
        var target = new CaotaiCupAbilitySeatInfo(PlayerSid, "Kano", "", UserId: 12);
        var other = new CaotaiCupAbilitySeatInfo("76561198000000003", "其他人", "", UserId: 18);
        api.OnlinePlayers = [target, other];
        var state = new AbilityMenuState();
        var notices = new List<string>();
        int second = 1;
        string? Press(string button) => HandleAbilitySelection(state, api, button, notices.Add, second++);

        BuildAbilityRows(state, api);
        api.OnlinePlayers = [other, target];
        Assert.Null(Press("ability_row_0"));
        Assert.Equal("Kano", state.TargetName);
        BuildAbilityRows(state, api);
        api.OnlinePlayers = [other with { UserId = 12 }];
        Assert.Null(Press("ability_row_0"));
        Assert.Single(notices);
        Assert.Equal(AbilityMenuMode.Players, state.Mode);

        api.OnlinePlayers = [target];
        BuildAbilityRows(state, api);
        Assert.Null(Press("ability_row_0"));
        BuildAbilityRows(state, api);
        Assert.Equal("css_ability_role #12 medic", Press("ability_row_0"));
        Assert.Equal(AbilityMenuMode.Players, state.Mode);
    }

    [Fact]
    public void Quick_assignment_requires_a_separate_confirmation_for_clearing_everyone()
    {
        var api = BuildApi();
        var state = new AbilityMenuState();
        string? Press(string button) => HandleAbilitySelection(state, api, button, Assert.Fail, 1);
        Assert.Null(Press("ability_clear"));
        Assert.Null(Press("ability_clear"));
        ResetAbilityMenuState(state);
        BuildAbilityRows(state, api);
        Assert.Null(Press("ability_row_0"));
        Assert.Equal(AbilityMenuMode.Roles, state.Mode);
        ResetAbilityMenuState(state);
        Assert.Null(Press("ability_clear"));
        BuildAbilityRows(state, api);
        Assert.Equal("css_ability_roles_clear", Press("ability_row_0"));
        Assert.Equal(AbilityMenuMode.Players, state.Mode);
        Assert.Null(Press("ability_row_0"));
    }

    [Fact]
    public void Quick_assignment_ignores_a_double_click_on_the_same_slot_and_returns_to_the_player_page()
    {
        var api = BuildApi();
        api.OnlinePlayers = Enumerable.Range(1, 7)
            .Select(n => new CaotaiCupAbilitySeatInfo($"p{n}", $"玩家{n}", "", UserId: n)).ToArray();
        var state = new AbilityMenuState { Page = 1 };
        string? Click(double now) => HandleAbilitySelection(state, api, "ability_row_0", Assert.Fail, now);

        BuildAbilityRows(state, api);
        Assert.Null(Click(1));
        Assert.Equal("玩家7", state.TargetName);
        BuildAbilityRows(state, api);
        Assert.Null(Click(1.1));
        Assert.Equal(AbilityMenuMode.Roles, state.Mode);
        Assert.Equal("css_ability_role #7 medic", Click(1.4));
        Assert.Equal(1, state.Page);
    }

    private const string AdminSid = "76561198000000001";
    private const string PlayerSid = "76561198000000002";

    private sealed class FakeAbilityApi : ICaotaiCupAbilityApi
    {
        public int ContractVersion => CaotaiCupAbilityAccess.CurrentContractVersion;
        public bool IsRunning => true;
        public string StatusText => "运行中 | 席位 1";
        public IReadOnlyList<CaotaiCupAbilityRoleInfo> Roles { get; init; } = [];
        public IReadOnlyList<CaotaiCupAbilitySeatInfo> OnlinePlayers { get; set; } = [];
        public IReadOnlyList<CaotaiCupAbilitySeatInfo> AssignedPlayers { get; init; } = [];
    }

    private static MenuNavigator BuildCatalog(FakeMenuHost host)
    {
        var navigator = new MenuNavigator();
        new AdminMenuCatalog(host, navigator).RegisterAll();
        return navigator;
    }

    private static FakeAbilityApi BuildApi() => new()
    {
        Roles = [new CaotaiCupAbilityRoleInfo("medic", "医师", true), new CaotaiCupAbilityRoleInfo("tank", "坦克", false)],
        OnlinePlayers = [new CaotaiCupAbilitySeatInfo(PlayerSid, "Kano", string.Empty)],
        AssignedPlayers = [],
    };

    [Fact]
    public void Ability_page_opens_for_admin()
    {
        var api = BuildApi();
        CaotaiCupAbilityAccess.Publish(api);
        try
        {
            var host = new FakeMenuHost();
            var nav = BuildCatalog(host);

            Assert.True(nav.Open(AdminSid, "ability"));
            Assert.Equal("异能职业分配", nav.BuildRender(AdminSid, true)!.Title);
        }
        finally
        {
            CaotaiCupAbilityAccess.Withdraw(api);
        }
    }

    [Fact]
    public void Assigning_role_sends_ability_role_command()
    {
        var api = BuildApi();
        CaotaiCupAbilityAccess.Publish(api);
        try
        {
            var host = new FakeMenuHost();
            var nav = BuildCatalog(host);

            Assert.True(nav.Open(AdminSid, "ability"));
            nav.HandleClick(AdminSid, "menu_btn_0", true); // 为在线玩家分配职业
            Assert.Equal("选择玩家", nav.BuildRender(AdminSid, true)!.Title);

            nav.HandleClick(AdminSid, "menu_btn_0", true); // 玩家 Kano
            Assert.Contains("Kano", nav.BuildRender(AdminSid, true)!.Title);

            // 仅 medic 放行,因此第 1 槽是医师
            nav.HandleClick(AdminSid, "menu_btn_0", true);
            Assert.Contains($"css_ability_role {PlayerSid} medic", host.PlayerCommands);
        }
        finally
        {
            CaotaiCupAbilityAccess.Withdraw(api);
        }
    }

    [Fact]
    public void Clearing_role_sends_ability_role_clear_command()
    {
        var api = BuildApi();
        CaotaiCupAbilityAccess.Publish(api);
        try
        {
            var host = new FakeMenuHost();
            var nav = BuildCatalog(host);

            Assert.True(nav.Open(AdminSid, "ability"));
            nav.HandleClick(AdminSid, "menu_btn_0", true); // 为在线玩家分配职业
            nav.HandleClick(AdminSid, "menu_btn_0", true); // 玩家 Kano

            nav.HandleClick(AdminSid, "menu_btn_1", true); // 清除该玩家职业 -> 需要二次确认
            Assert.Equal("操作确认", nav.BuildRender(AdminSid, true)!.Title);
            nav.HandleClick(AdminSid, "menu_btn_0", true); // 确认
            Assert.Contains($"css_ability_role_clear {PlayerSid}", host.PlayerCommands);
        }
        finally
        {
            CaotaiCupAbilityAccess.Withdraw(api);
        }
    }
}
