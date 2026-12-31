using CaotaiCup.Contracts;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;
using Microsoft.Extensions.Logging;

namespace CaotaiCup.Features.InGameMenu;

public sealed partial class CaotaiCupInGameMenuPlugin
{
    private enum PersonalView { Home, Commands, Detail, Stats, Settings, Random, HudEditor, Ability }
    private IMenuHudSurface _personalSurface = null!;
    private MenuPreferences _preferences = null!;
    private readonly Dictionary<(IMenuHudSurface Surface, string SteamId, string Panel), int> _menuSoundVolumes = new();
    private CommandHelpCatalog _playerCommands = null!;
    private readonly Dictionary<string, PersonalView> _personalViews = new();
    private readonly Dictionary<string, int> _personalPages = new();
    private readonly Dictionary<string, (CommandHelpEntry Entry, int Page)> _personalDetails = new();
    private readonly Dictionary<string, int> _personalStatsPages = new();
    private readonly Dictionary<string, PersonalView> _voteReturnViews = new();
    private readonly Dictionary<(IMenuHudSurface Surface, string SteamId, string Panel), int> _appearanceValues = new();

    private void RegisterPersonalMenu()
    {
        _personalSurface = new CustomHudMenuSurface("panorama/layout/custom_game/caoren_player_menu.xml");
        _preferences = new MenuPreferences(Path.Combine(ModuleDirectory, "data", "menu-user-preferences.json"), useCore: true);
        _playerCommands = CommandHelpCatalog.LoadPlayer();
        Console.WriteLine("[草台杯] 玩家对局指令目录已加载：" + _playerCommands.Entries.Count + " 项（" + string.Join("、", _playerCommands.Entries.Select(entry => entry.Name)) + "）。");
        AddMenuCommand("css_ccmenu", "css_crcmenu", "打开普通玩家菜单", OnPersonalMenuCommand);
        AddCommand("css_cm", "打开普通玩家菜单", OnPersonalMenuCommand);
        RegisterRandomMenu();
        AddTimer(0.5f, RefreshPlayerAbilityMenus, CounterStrikeSharp.API.Modules.Timers.TimerFlags.REPEAT);
    }
    public override void OnAllPluginsLoaded(bool hotReload)
    {
        RegisterGuideHelpAlias();
        if (CaotaiCup.Contracts.CaotaiCupPreferencesAccess.TryGet() is not { } core) return;
        try { _preferences.EnsureImported(core); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { Console.WriteLine("[草台杯] 个人偏好迁移停止，旧数据保留：" + ex.Message); }
    }
    private void OnPersonalMenuCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null || !IsHuman(player) || !_enabled) return;
        var sid = player.SteamID.ToString();
        if (_personalViews.ContainsKey(sid)) { ClosePersonalMenu(player); return; }
        if (IsVoteDraftAwaitingInput(sid)) { Chat(sid, "请先完成或取消投票草稿。"); return; }
        OpenPersonalMenu(player);
    }
    private void OpenPersonalMenu(CCSPlayerController player, PersonalView view = PersonalView.Home, bool preservePage = false)
    {
        if (FirstRoundGuideOwnsInput(player)) return;
        var sid = player.SteamID.ToString();
        CloseAtlas(player);
        CloseHeldMatchMenu(sid, player);
        ForgetCombat(player);
        if (!preservePage) ClearPersonalPageState(sid);
        ClosePlayerMenu(player); CloseVotePage(player);
        _personalSurface.EnsureEntity();
        if (!_personalSurface.IsAlive) { Chat(sid, "菜单界面不可用，投票可用 /ccvote A 提交。"); return; }
        SetPersonalView(player, view == PersonalView.Random && !RandomMenuAvailable ? PersonalView.Home : view);
        _personalSurface.SetClass(player, "dialog", "Hidden", false);
        _personalSurface.SetInputCapture(player, true);
        ApplyPersonalAppearance(player, _personalSurface, "dialog");
    }
    private void SetPersonalView(CCSPlayerController player, PersonalView view)
    {
        var sid = player.SteamID.ToString(); _personalViews[sid] = view;
        if (view != PersonalView.HudEditor) _editorStates.Remove(sid);
        _personalSurface.SetClass(player, "dialog", "StandardMenuFrame", view != PersonalView.Random);
        _personalSurface.SetClass(player, "dialog", "ContentRichMenu", view is PersonalView.Stats
            or PersonalView.Ability or PersonalView.HudEditor or PersonalView.Detail or PersonalView.Settings);
        _personalSurface.SetClass(player, "dialog", "WideMenu", view == PersonalView.Random);
        _personalSurface.SetClass(player, "dialog", "RbFloatingOffers", false);
        _personalSurface.SetClass(player, "dialog", "RbFloatingOwned", false);
        _personalSurface.SetClass(player, "dialog", "RbReplacing", false);
        _personalSurface.SetClass(player, "dialog", "CompactDetail", view == PersonalView.Detail);
        _personalSurface.SetClass(player, "player_back", "Hidden", view == PersonalView.Home);
        foreach (var pair in new[] { (PersonalView.Home, "player_home"), (PersonalView.Commands, "player_commands"),
            (PersonalView.Detail, "player_detail"), (PersonalView.Stats, "player_stats"),
            (PersonalView.Settings, "player_settings"), (PersonalView.Random, "player_random"),
            (PersonalView.HudEditor, "hud_editor"), (PersonalView.Ability, "player_ability") })
            _personalSurface.SetClass(player, pair.Item2, "Hidden", view != pair.Item1);
        _personalSurface.SetClass(player, "player_home_open", "CaorenTabSelected", view == PersonalView.Home);
        _personalSurface.SetClass(player, "player_commands_open", "CaorenTabSelected", view is PersonalView.Commands or PersonalView.Detail);
        _personalSurface.SetClass(player, "player_stats_open", "CaorenTabSelected", view == PersonalView.Stats);
        _personalSurface.SetClass(player, "player_settings_open", "CaorenTabSelected", view is PersonalView.Settings or PersonalView.HudEditor);
        _personalSurface.SetClass(player, "player_random_open", "CaorenTabSelected", view == PersonalView.Random);
        _personalSurface.SetClass(player, "player_random_open", "Hidden", !RandomMenuAvailable);
        _personalSurface.SetClass(player, "player_ability_open", "Hidden", !PlayerAbilityMenuAvailable(player) && view != PersonalView.Ability);
        _personalSurface.SetClass(player, "player_ability_open", "CaorenTabSelected", view == PersonalView.Ability);
        RenderPlayerNavigation(player);
        RenderPersonalView(player);
    }
    private void HandlePersonalClick(CCSPlayerController player, string id)
    {
        var sid = player.SteamID.ToString(); if (!_personalViews.TryGetValue(sid, out var view)) return;
        if (HandlePlayerTrailClick(player, id)) return;
        if (id == "player_exit") { ExitOwnMenus(player); return; }
        if (id == "player_back") { HandlePersonalBack(player); return; }
        if (id == "player_home_open") { SetPersonalView(player, PersonalView.Home); return; }
        if (id == "player_random_open") { OpenRandomMenu(player); return; }
        if (id == "player_ability_open") { OpenPlayerAbilityMenu(player); return; }
        if (view == PersonalView.Ability && HandlePlayerAbilityClick(player, id)) return;
        if (view == PersonalView.Random && HandleRandomClick(player, id)) return;
        if (id == "player_commands_open") { _personalDetails.Remove(sid); SetPersonalView(player, PersonalView.Commands); return; }
        if (id == "player_stats_open") { SetPersonalView(player, PersonalView.Stats); return; }
        if (id == "player_settings_open") { SetPersonalView(player, PersonalView.Settings); return; }
        if (id == "player_vote_open") { OpenVotePage(player, false, true); return; }
        if (view == PersonalView.Home && id == "player_home_atlas") { OpenAtlas(player, "", true); return; }
        if (view == PersonalView.Home && HandlePersonalHomeClick(player, id)) return;
        if (view == PersonalView.HudEditor) { HandleEditorClick(player, id); return; }
        if (view == PersonalView.Settings && id == "hud_edit_open") { OpenHudEditor(player); return; }
        if (view == PersonalView.Settings && id.StartsWith("hud_bind_", StringComparison.Ordinal))
        {
            var key = id[9..];
            if (key is "f8" or "mouse4" or "mouse5") PrintCombatBinding(player, key);
            return;
        }
        if (view == PersonalView.Settings && HandlePreferenceClick(player, id, _personalSurface)) return;
        if (view == PersonalView.Stats && (id is "player_stats_prev" or "player_stats_next"))
        {
            RenderPersonalStats(player, id == "player_stats_prev" ? -1 : 1);
            return;
        }
        if (view == PersonalView.Commands)
        {
            if (id is "player_cmd_prev" or "player_cmd_next")
            {
                _personalPages[sid] = Math.Clamp(_personalPages.GetValueOrDefault(sid) + (id == "player_cmd_prev" ? -1 : 1), 0, _playerCommands.ListPageCount - 1);
                RenderPersonalView(player); return;
            }
            const string prefix = "player_cmd_";
            if (id.StartsWith(prefix) && int.TryParse(id.AsSpan(prefix.Length), out var i))
            {
                var page = _playerCommands.ListPage(_personalPages.GetValueOrDefault(sid));
                if (i >= 0 && i < page.Count) { _personalDetails[sid] = (page[i], 0); SetPersonalView(player, PersonalView.Detail); }
            }
        }
        else if (view == PersonalView.Detail && (id is "player_detail_prev" or "player_detail_next") && _personalDetails.TryGetValue(sid, out var detail))
        {
            var count = _playerCommands.DetailPages(detail.Entry).Count;
            _personalDetails[sid] = (detail.Entry, Math.Clamp(detail.Page + (id == "player_detail_prev" ? -1 : 1), 0, count - 1));
            RenderPersonalView(player);
        }
    }
    private void RenderPersonalView(CCSPlayerController player)
    {
        var sid = player.SteamID.ToString(); var view = _personalViews.GetValueOrDefault(sid);
        if (view == PersonalView.Home) { RenderPersonalHome(player); return; }
        if (view == PersonalView.HudEditor) { RenderHudEditor(player); return; }
        if (view == PersonalView.Random) { RenderRandomMenu(player); return; }
        if (view == PersonalView.Ability) { RenderPlayerAbilityMenu(player); return; }
        if (view == PersonalView.Stats) { RenderPersonalStats(player); return; }
        if (view == PersonalView.Settings) { RenderPersonalSettings(player, _personalSurface); return; }
        if (view == PersonalView.Commands)
        {
            var index = _personalPages.GetValueOrDefault(sid); var page = _playerCommands.ListPage(index);
            _personalSurface.SetClass(player, "player_cmd_prev", "Hidden", index == 0);
            _personalSurface.SetClass(player, "player_cmd_next", "Hidden", index >= _playerCommands.ListPageCount - 1);
            _personalSurface.SetVariable(player, "player_commands_page", $"{index + 1}/{_playerCommands.ListPageCount} 页 · {_playerCommands.Entries.Count} 项");
            for (var i = 0; i < 8; i++)
            {
                var entry = i < page.Count ? page[i] : null;
                _personalSurface.SetVariable(player, "player_cmd_name" + i, entry?.Name ?? "");
                _personalSurface.SetVariable(player, "player_cmd_summary" + i, entry?.Summary ?? "");
                _personalSurface.SetClass(player, "player_cmd_" + i, "Hidden", entry == null);
            }
        }
        else if (view == PersonalView.Detail && _personalDetails.TryGetValue(sid, out var detail))
        {
            var pages = _playerCommands.DetailFragmentPages(detail.Entry); var count = pages.Count;
            _personalSurface.SetClass(player, "player_detail_prev", "Hidden", detail.Page == 0);
            _personalSurface.SetClass(player, "player_detail_next", "Hidden", detail.Page >= count - 1);
            _personalSurface.SetVariable(player, "player_detail_name", detail.Entry.Name);
            _personalSurface.SetVariable(player, "player_detail_summary", detail.Entry.Summary);
            _personalSurface.SetVariable(player, "player_detail_meta", $"模块：{detail.Entry.Module}　权限：{detail.Entry.Permission}");
            RenderHelpRows(player, _personalSurface, "player", pages[detail.Page]);
            _personalSurface.SetVariable(player, "player_detail_page", $"{detail.Page + 1}/{count} 页");
        }
    }

    private void RenderPersonalHome(CCSPlayerController player)
    {
        var modes = CaotaiCupCoreAccess.TryGet()?.GameModes;
        var modeId = CaotaiCupMatchAdministration.GetActiveGameModeId(modes);
        var current = modes?.AvailableModes.FirstOrDefault(mode => mode.Id == modeId)?.DisplayName;
        _personalSurface.SetVariable(player, "player_current_mode", current is null ? "当前没有进行中的模式" : $"当前模式：{current}");
        _personalSurface.SetClass(player, "player_home_random", "Hidden", !RandomMenuAvailable);
        _personalSurface.SetClass(player, "player_home_chaos", "Hidden", modeId != "chaos");
    }

    private bool HandlePersonalHomeClick(CCSPlayerController player, string id)
    {
        if (id == "player_home_random") { if (RandomMenuAvailable) OpenRandomMenu(player); return true; }
        if (id == "player_home_vote") { OpenVotePage(player, false, true); return true; }
        if (id == "player_home_chaos" && CaotaiCupMatchAdministration.GetActiveGameModeId(CaotaiCupCoreAccess.TryGet()?.GameModes) != "chaos") return true;
        var command = id switch
        {
            "player_home_chaos" => "css_chaosinfo",
            "player_home_minigames" => "css_minigames",
            _ => null
        };
        if (command is null) return false;
        ClosePersonalMenu(player);
        ExecAsPlayer(player.SteamID.ToString(), command);
        return true;
    }
    private bool HandlePersonalBack(CCSPlayerController player)
    {
        var sid = player.SteamID.ToString(); if (!_personalViews.TryGetValue(sid, out var view)) return false;
        if (view == PersonalView.HudEditor) { SetPersonalView(player, PersonalView.Settings); return true; }
        if (view == PersonalView.Random && HandleRandomBack(player)) return true;
        if (view == PersonalView.Home) ClosePersonalMenu(player);
        else SetPersonalView(player, view == PersonalView.Detail ? PersonalView.Commands : PersonalView.Home);
        return true;
    }
    private void ClosePersonalMenu(CCSPlayerController player, bool preservePage = false)
    {
        var sid = player.SteamID.ToString();
        _personalViews.Remove(sid);
        _playerTrails.Remove(sid);
        if (!preservePage) ClearPersonalPageState(sid);
        else if (_playerAbilityMenus.TryGetValue(sid, out var ability))
        {
            // 临时切到投票时可能销毁整个布局。保留页码和选择，返回时完整重绘。
            ability.InvalidateSurface();
        }
        if (_personalSurface == null) return;
        _personalSurface.SetClass(player, "dialog", "Hidden", true); _personalSurface.ReleaseInput(player);
        if (_personalViews.Count == 0) { _personalSurface.RemoveEntity(); _cardPaint.Clear(); ClearHelpRenderCache(_personalSurface); }
    }

    private void ClearPersonalPageState(string steamId)
    {
        _editorStates.Remove(steamId);
        _personalPages.Remove(steamId);
        _personalDetails.Remove(steamId);
        _personalStatsPages.Remove(steamId);
        _randomMenus.Remove(steamId);
        _playerAbilityMenus.Remove(steamId);
    }
    private void ReturnFromVotePage(CCSPlayerController player)
    {
        var fromPersonal = _voteReturnViews.Remove(player.SteamID.ToString(), out var origin);
        CloseVotePage(player);
        if (fromPersonal && _enabled) OpenPersonalMenu(player, origin, preservePage: true);
    }
    private bool HandleAdminSettingsClick(CCSPlayerController player, string id)
    {
        if (id == "admin_settings_open") { SetAdminVoteView(player, AdminVoteView.Settings); return true; }
        return _adminVoteViews.GetValueOrDefault(player.SteamID.ToString()) == AdminVoteView.Settings && HandlePreferenceClick(player, id, _surface);
    }
    private bool HandlePreferenceClick(CCSPlayerController player, string id, IMenuHudSurface surface)
    {
        if (id.StartsWith("settings_carnival_", StringComparison.Ordinal) && int.TryParse(id["settings_carnival_".Length..],out var level) && level is >=0 and <=3)
        {
            if (FestivalPreference()?.Invoke(player.SteamID,level)!=level)
                Chat(player.SteamID.ToString(),"轮盘装饰设置暂时无法保存。");
            RenderPersonalSettings(player,surface);
            return true;
        }
        if (id.StartsWith("settings_random_", StringComparison.Ordinal))
        {
            var mode = id switch
            {
                "settings_random_simple" => RandomDescriptionMode.Simple,
                "settings_random_complete" => RandomDescriptionMode.Complete,
                _ => RandomDescriptionMode.Detailed
            };
            try { _preferences.SetRandomDescription(player.SteamID.ToString(), mode); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Logger.LogWarning(ex, "Could not persist a Random Brawl description preference");
                Chat(player.SteamID.ToString(), "设置暂时无法保存，请稍后再试。");
            }
            RenderPersonalSettings(player, surface);
            return true;
        }
        var alpha = id.StartsWith("settings_alpha_", StringComparison.Ordinal);
        var volume = id.StartsWith("settings_volume_", StringComparison.Ordinal);
        if (!alpha && !volume) return false;
        var prefix = alpha ? "settings_alpha_" : "settings_volume_";
        var delta = id[prefix.Length..] switch { "minus5" => -5, "minus1" => -1, "plus1" => 1, "plus5" => 5, _ => 0 };
        if (delta == 0) return true;
        var current = _preferences.Get(player.SteamID.ToString());
        var value = alpha ? current.Transparency : current.Volume;
        if ((value == 0 && delta < 0) || (value == 100 && delta > 0)) return true;
        try { _preferences.Set(player.SteamID.ToString(), transparency: alpha ? current.Transparency + delta : null, volume: volume ? current.Volume + delta : null); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Logger.LogWarning(ex, "Could not persist a game menu preference");
            Chat(player.SteamID.ToString(), "设置暂时无法保存，请稍后再试。");
        }
        RenderPersonalSettings(player, surface);
        ApplyPersonalAppearance(player, surface, "dialog");
        return true;
    }
    private static Func<ulong,int,int>? FestivalPreference() =>
        (CaotaiCupGameModeRegistry.Find("chaos") as IServiceProvider)?.GetService(typeof(Func<ulong,int,int>)) as Func<ulong,int,int>;

    private void RenderPersonalSettings(CCSPlayerController player, IMenuHudSurface surface)
    {
        var preference = _preferences.Get(player.SteamID.ToString());
        var level=FestivalPreference()?.Invoke(player.SteamID,-1) ?? 1;
        for (var n=0;n<=3;n++) surface.SetClass(player, $"settings_carnival_{n}", "CaorenTabSelected", n==level);
        surface.SetVariable(player, "settings_alpha", preference.Transparency + "%");
        surface.SetVariable(player, "settings_volume", preference.Volume + "%");
        surface.SetClass(player, "settings_random_simple", "CaorenTabSelected", preference.RandomDescription == RandomDescriptionMode.Simple);
        surface.SetClass(player, "settings_random_detailed", "CaorenTabSelected", preference.RandomDescription == RandomDescriptionMode.Detailed);
        surface.SetClass(player, "settings_random_complete", "CaorenTabSelected", preference.RandomDescription == RandomDescriptionMode.Complete);
        foreach (var prefix in new[] { "settings_alpha_", "settings_volume_" })
        {
            var value = prefix == "settings_alpha_" ? preference.Transparency : preference.Volume;
            surface.SetClass(player, prefix + "minus5", "AtBoundary", value == 0);
            surface.SetClass(player, prefix + "minus1", "AtBoundary", value == 0);
            surface.SetClass(player, prefix + "plus1", "AtBoundary", value == 100);
            surface.SetClass(player, prefix + "plus5", "AtBoundary", value == 100);
        }
    }
    private void ApplyPersonalAppearance(CCSPlayerController player, IMenuHudSurface surface, string panel)
    {
        var preference = _preferences.Get(player.SteamID.ToString());
        var key = (surface, player.SteamID.ToString(), panel);
        surface.SetClass(player, panel, "MenuSoundOn", preference.Volume > 0);
        if (_menuSoundVolumes.TryGetValue(key, out var previousVolume)) surface.SetClass(player, panel, "MenuVolume" + previousVolume, false);
        surface.SetClass(player, panel, "MenuVolume" + preference.Volume, true);
        _menuSoundVolumes[key] = preference.Volume;
        // 新布局默认 10%；只撤去默认值和上次值，避免每次刷新发送 101 次类更新。
        surface.SetClass(player, panel, "UserAlpha10", false);
        if (_appearanceValues.TryGetValue(key, out var previous) && previous != 10)
            surface.SetClass(player, panel, "UserAlpha" + previous, false);
        surface.SetClass(player, panel, "UserAlpha" + preference.Transparency, true);
        _appearanceValues[key] = preference.Transparency;
    }
}
