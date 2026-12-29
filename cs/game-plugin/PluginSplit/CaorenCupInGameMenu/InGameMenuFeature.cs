using System.Linq;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Events;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;
using CounterStrikeSharp.API.Modules.Timers;
using CaorenCup.Contracts;

namespace CaorenCup.Features.InGameMenu;

/// <summary>
/// CS2 风格管理员菜单、普通玩家投票页与左侧通知。
/// 管理入口 /ccmenu_admin（root），玩家入口 /ccmenu，公共返回/退出命令仅操作自己的界面。
/// </summary>
public sealed partial class CaorenCupInGameMenuPlugin : BasePlugin, IMenuHostActions, ICombatHudRenderer, ICaorenCupAdminToolMenu
{
    private const float ChatRelayTimeoutSeconds = 60f;

    public override string ModuleName => "Caotai Cup In Game Menu";
    public override string ModuleVersion => "2.10.0";
    public override string ModuleAuthor => "Graslock + AI";

    private IMenuHudSurface _surface = null!;
    private MenuNavigator _navigator = null!;

    private bool _enabled = true;

    private sealed record ChatRelayEntry(string Prompt, System.Action<string> OnText, Timer Timer);

    private readonly System.Collections.Generic.Dictionary<string, ChatRelayEntry> _chatRelays = new();

    public string GetHelpEntry() => _enabled
        ? "/ccmenu_admin 管理菜单(root)；/ccadmin_bind 绑键指引；/ccmenu 玩家菜单；/ccvote A 投票；/ccmenu_back 返回"
        : "/ccmenu_admin - 管理员游戏内菜单(当前禁用)";

    public string GetStatusInfo() =>
        (_enabled ? "已开启" : "已禁用")
        + $" | 会话:{_navigator?.Sessions.Count ?? 0}"
        + $" | HUD实体:{(_surface?.IsAlive == true ? "存活" : "无")}"
        + $" | 聊天接力等待:{_chatRelays.Count}";

    public string? GetPublicConfigInfo() => null;

    public string GetFeatureDescription() => "CS2 风格管理菜单、玩家投票页、地图内趣味数据及左侧结果提示；投票目前只公布结果，不执行后续操作。";

    private void ResetMenuState()
    {
        // 菜单是模式操作入口。开赛重置收起旧界面和投票，但不能禁用下一次打开。
        _enabled = true;
        CloseAllMenus(VoteEndReason.AdministratorCancelled);
    }

    private void AddMenuCommand(string name, string legacyName, string description, CommandInfo.CommandCallback handler)
    {
        AddCommand(name, description, handler);
        AddCommand(legacyName, description, handler);
    }

    public override void Load(bool hotReload)
    {
        _surface = new CustomHudMenuSurface();
        _navigator = new MenuNavigator();
        _commandHelp = CommandHelpCatalog.Load();
        new AdminMenuCatalog(this, _navigator).RegisterBroadcastPage();
        RegisterHeldMatchMenu();
        RegisterCombatHud();
        RegisterResults();
        RegisterAtlas();
        RegisterFirstRoundGuideMenu();
        RegisterMenuWarmup();
        CaorenCupAdminToolMenuAccess.Publish(this);

        AddMenuCommand("css_ccmenu_admin", "css_crcmenu_admin", "打开管理员游戏内菜单", OnMenuCommand);
        AddCommand("css_ca", "打开管理员游戏内菜单", OnMenuCommand);
        RegisterVotingHooks();
        RegisterPlayerStatsHooks();
        TickDispatch.Register(this, TickFirstGuide, TickMenuWarmup, RefreshRandomMenus,
            VoteTick, RefreshAudioMenus, RefreshAbilityMenus, RefreshAdminRandomMenus, OnPlayerStatsTick);
        RegisterListener<Listeners.OnCustomHudClicked>(OnHudClicked);
        RegisterListener<Listeners.OnMapStart>(OnMapStart);
        RegisterEventHandler<EventPlayerDisconnect>(OnPlayerDisconnect);
        AddCommandListener("say", OnChatRelayInput, HookMode.Pre);
        AddCommandListener("say_team", OnChatRelayInput, HookMode.Pre);
        CaorenCupModuleRegistry.Register(new CaorenCupModuleDescriptor(
            this, "ingamemenu", "管理员游戏内菜单 (InGameMenu)", "InGameMenuFeature",
            GetHelpEntry, GetStatusInfo, GetFeatureDescription, GetPublicConfigInfo,
            ResetMenuState));
    }

    public override void Unload(bool hotReload)
    {
        CaorenCupVisualEffects.HudChanged -= OnHudEffectsChanged;
        _menuWarmup?.Cancel();
        FinishPlayerStatsSession("plugin-unload");
        CaorenCupAdminToolMenuAccess.Withdraw(this);
        CloseAllMenus(VoteEndReason.PluginUnloaded);
        CaorenCupModuleRegistry.Unregister(this);
    }

    // === 命令入口 ===

    private void OnMenuCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null || !player.IsValid) return;

        if (!_enabled)
        {
            CaorenCupChat.PrintToChat(player, "管理员菜单当前禁用。");
            return;
        }

        if (!AdminManager.PlayerHasPermissions(player, "@css/root"))
        {
            CaorenCupChat.PrintToChat(player, "无权限使用管理员菜单。");
            return;
        }

        if (IsVoteDraftAwaitingInput(player.SteamID.ToString()))
        {
            Chat(player.SteamID.ToString(), "正在填写投票草稿，请先完成，或输入 cancel／/ccmenu_back 取消创建。");
            return;
        }

        if (_navigator.HasSession(player.SteamID.ToString()))
        {
            ClosePlayerMenu(player);
            return;
        }

        OpenMenu(player);
    }

    private void OpenMenu(CCSPlayerController player)
    {
        if (FirstRoundGuideOwnsInput(player)) return;
        CloseAtlas(player);
        CloseHeldMatchMenu(player.SteamID.ToString(), player);
        ForgetCombat(player);
        ClosePersonalMenu(player);
        CloseVotePage(player);
        var steamId = player.SteamID.ToString();
        _surface.EnsureEntity();
        if (!_surface.IsAlive)
        {
            CaorenCupChat.PrintToChat(player, "菜单面板实体创建失败(服务器缺少菜单资源或 CSSharp 版本过低)。");
            return;
        }

        if (_navigator.Open(steamId, "root"))
        {
            RenderPlayer(player);
            SetAdminVoteView(player, AdminVoteView.Home);
            _surface.SetClass(player, "dialog", "Hidden", false);
            _surface.SetInputCapture(player, true);
            ApplyPersonalAppearance(player, _surface, "dialog");
        }
    }

    // === HUD 点击 ===

    private void OnHudClicked(CCSPlayerController player, CCSCustomHudLayout layout, string buttonId)
    {
        if (!player.IsValid) return;
        if (HandleFirstGuideClick(player, layout, buttonId) || FirstRoundGuideOwnsInput(player)) return;
        if (ClickAtlas(player, layout, buttonId) || ResultClick(player, layout, buttonId) || HandleCombatClick(player, layout, buttonId)) return;
        if (HandleHeldMatchClick(player, layout, buttonId)) return;
        if (CustomHudMenuSurface.IsBusinessButton(buttonId) &&
            ((_personalSurface.IsOurLayout(layout) && _personalViews.ContainsKey(player.SteamID.ToString()))
            || (_voteSurface.IsOurLayout(layout) && _votePages.ContainsKey(player.SteamID.ToString()))
            || (_surface.IsOurLayout(layout) && _navigator.HasSession(player.SteamID.ToString()) && AdminManager.PlayerHasPermissions(player, "@css/root"))))
            CaorenCup.Contracts.CaorenCupAudioAccess.Play("menu.click", [player]);
        if (_personalSurface.IsOurLayout(layout)) { HandlePersonalClick(player, buttonId); return; }
        if (_voteSurface.IsOurLayout(layout))
        {
            HandleVoteHudClick(player, buttonId);
            return;
        }
        if (!_surface.IsOurLayout(layout)) return;

        var steamId = player.SteamID.ToString();
        var isRoot = AdminManager.PlayerHasPermissions(player, "@css/root");
        if (!isRoot)
        {
            ClosePlayerMenu(player);
            CaorenCupChat.PrintToChat(player, "无权限使用管理员菜单。");
            return;
        }
        if (_navigator.HasSession(steamId) && HandleAdminTrailClick(player, buttonId)) return;
        if (_navigator.HasSession(steamId) && HandleAdminToolClick(player, buttonId)) return;
        if (_navigator.HasSession(steamId) && HandleShortcutClick(player, buttonId)) return;
        if (_navigator.HasSession(steamId) && HandleAdminVotingClick(player, buttonId)) return;
        if (_navigator.HasSession(steamId) && HandleAdminAudioClick(player, buttonId)) return;
        if (_navigator.HasSession(steamId) && HandleAdminAbilityClick(player, buttonId)) return;
        if (_navigator.HasSession(steamId) && HandleAdminRandomClick(player, buttonId)) return;
        if (_navigator.HasSession(steamId) && HandleCommandHelpClick(player, buttonId)) return;
        if (_navigator.HasSession(steamId) && HandleAdminSettingsClick(player, buttonId)) return;
        if (_adminVoteViews.GetValueOrDefault(steamId) != AdminVoteView.Broadcast) return;
        var action = _navigator.HandleClick(steamId, buttonId, isRoot);

        if (action == MenuClickAction.None && !_navigator.HasSession(steamId))
        {
            ClosePlayerMenu(player);
            return;
        }

        switch (action)
        {
            case MenuClickAction.Close:
                ClosePlayerMenu(player);
                break;
            case MenuClickAction.Rerender:
                RenderPlayer(player);
                break;
        }
    }

    private void RenderPlayer(CCSPlayerController player)
    {
        var steamId = player.SteamID.ToString();
        var isRoot = AdminManager.PlayerHasPermissions(player, "@css/root");
        var render = _navigator.BuildRender(steamId, isRoot);
        if (render == null) return;

        _surface.SetVariable(player, "title", render.Title);
        _surface.SetVariable(player, "status", render.Status);
        _surface.SetVariable(player, "btn0", render.SlotTitles[0]);
    }


    // === 生命周期清理 ===

    private void ClosePlayerMenu(CCSPlayerController player)
    {
        _navigator.Close(player.SteamID.ToString());
        _adminVoteViews.Remove(player.SteamID.ToString());
        _adminToolSessions.Remove(player.SteamID.ToString());
        _abilityMenuStates.Remove(player.SteamID.ToString());
        _randomAdminMenus.Remove(player.SteamID.ToString());
        _shortcuts.Remove(player.SteamID.ToString());
        _adminTrails.Remove(player.SteamID.ToString());
        ForgetCommandHelp(player.SteamID.ToString());
        _surface.SetClass(player, "dialog", "Hidden", true);
        _surface.ReleaseInput(player);
        if (_navigator.Sessions.Count == 0)
        {
            _surface.RemoveEntity();
            ClearHelpRenderCache(_surface);
        }
    }

    private void CloseAllMenus(VoteEndReason reason = VoteEndReason.MapChanged)
    {
        ClearFirstGuides();
        ResetResults(true);
        _atlases.Clear();
        _atlas.RemoveEntity();
        ClearCombatHud();
        ResetVoting(reason);
        CloseAllHeldMatchMenus();
        _navigator.CloseAll();
        _surface.RemoveEntity();
        _shortcuts.Clear();
        _adminTrails.Clear();
        _playerTrails.Clear();
        CancelAllChatRelays();
    }

    private HookResult OnPlayerDisconnect(EventPlayerDisconnect @event, GameEventInfo info)
    {
        var player = @event.Userid;
        var steamId = @event.Xuid != 0 ? @event.Xuid.ToString()
            : player?.IsValid == true ? player.SteamID.ToString() : string.Empty;
        if (steamId.Length == 0) return HookResult.Continue;
        if (player is { IsValid: true })
        {
            if (_resultViews.Remove(player.EntityHandle.Raw, out var result)) HideResults(player, result);
            CloseAtlas(player);
            DisconnectHudEffects(player);
            ForgetCombat(player);
        }
        if (ulong.TryParse(steamId, out var departed))
        {
            if (_atlases.Remove(departed) && _atlases.Count == 0) _atlas.RemoveEntity();
            _combatViews.Remove(departed);
            CloseFirstGuide(departed, player);
        }
        _editorStates.Remove(steamId);
        _cardPaint.Remove(steamId);
        _randomMenus.Remove(steamId);
        CloseHeldMatchMenu(steamId, player);
        TrackDisconnectedPlayer(steamId);
        OnVotingPlayerDisconnected(steamId);
        _shortcuts.Remove(steamId);
        _adminTrails.Remove(steamId);
        _playerTrails.Remove(steamId);
        _navigator.Close(steamId);
        if (player?.IsValid == true)
        {
            _surface.SetClass(player, "dialog", "Hidden", true);
            _surface.ReleaseInput(player);
            CloseVotePage(player);
            ClosePersonalMenu(player);
        }
        if (_navigator.Sessions.Count == 0)
        {
            _surface.RemoveEntity();
            ClearHelpRenderCache(_surface);
        }

        if (_chatRelays.Remove(steamId, out var relay))
        {
            relay.Timer.Kill();
        }

        return HookResult.Continue;
    }

    private void OnMapStart(string mapName)
    {
        ResetPlayerStatsForMap();
        CloseAllMenus();
    }

    // === 聊天接力输入 ===

    private HookResult OnChatRelayInput(CCSPlayerController? speaker, CommandInfo info)
    {
        if (_chatRelays.Count == 0) return HookResult.Continue;

        if (speaker == null || !speaker.IsValid) return HookResult.Continue;

        var text = info.GetArg(1).Trim();
        if (text.Length == 0 || text.StartsWith('/') || text.StartsWith('!')) return HookResult.Continue;
        var steamId = speaker.SteamID.ToString();
        if (!_chatRelays.Remove(steamId, out var relay)) return HookResult.Continue;

        relay.Timer.Kill();
        if (text.Equals("cancel", System.StringComparison.OrdinalIgnoreCase))
        {
            CaorenCupChat.PrintToChat(speaker, "已取消输入。");
            return HookResult.Handled;
        }

        relay.OnText(text);
        return HookResult.Handled;
    }

    // === IMenuHostActions ===

    public void ExecAsPlayer(string steamId, string command)
    {
        var player = FindPlayer(steamId);
        if (player == null) return;
        player.ExecuteClientCommandFromServer(command);
    }

    public void Broadcast(string steamId, string message)
    {
        if (FindPlayer(steamId) is not { } player || !IsVoteAdministrator(player)) return;
        var body = CaorenCupChat.StripChatColors(message).Trim();
        if (body.Length == 0) return;
        CaorenCupChat.PrintToChatAll("全服广播：" + body);
        OpenMenu(player);
        SetAdminVoteView(player, AdminVoteView.Broadcast);
    }

    public void BeginChatRelay(string steamId, string prompt, System.Action<string> onText)
    {
        var player = FindPlayer(steamId);
        if (player == null) return;

        if (_chatRelays.Remove(steamId, out var old))
        {
            old.Timer.Kill();
        }

        // 输入捕获可能占掉聊天键,接力期间先收起菜单。
        ClosePlayerMenu(player);
        CaorenCupChat.PrintToChat(player, prompt);

        var timer = AddTimer(ChatRelayTimeoutSeconds, () =>
        {
            if (_chatRelays.Remove(steamId))
            {
                var p = FindPlayer(steamId);
                if (p != null) CaorenCupChat.PrintToChat(p, "输入超时,已取消。");
            }
        }, TimerFlags.STOP_ON_MAPCHANGE);

        _chatRelays[steamId] = new ChatRelayEntry(prompt, onText, timer);
    }

    public void Chat(string steamId, string message)
    {
        var player = FindPlayer(steamId);
        if (player != null) CaorenCupChat.PrintToChat(player, message);
    }

    private void CancelAllChatRelays()
    {
        foreach (var relay in _chatRelays.Values)
        {
            relay.Timer.Kill();
        }
        _chatRelays.Clear();
    }

    private CCSPlayerController? FindPlayer(string steamId) =>
        Utilities.GetPlayers().FirstOrDefault(p => p.IsValid && p.SteamID.ToString() == steamId);
}
