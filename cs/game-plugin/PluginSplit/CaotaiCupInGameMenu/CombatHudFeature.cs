using CaotaiCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Timers;

namespace CaotaiCup.Features.InGameMenu;

public sealed partial class CaotaiCupInGameMenuPlugin
{
    private readonly CustomHudMenuSurface _combat = new("panorama/layout/custom_game/caoren_combat_hud.xml");
    private readonly Dictionary<ulong, CombatView> _combatViews = new();
    private readonly HashSet<ulong> _whiteCombatViews = new();

    private sealed class CombatView : HudInspection
    {
        public HudPaint Paint { get; } = new();
        public Dictionary<string, CombatHudItem> Items { get; } = new();
        public string Mode = string.Empty;
        public bool LowerEffects;
        public readonly Dictionary<string, (float End, string Label, string Flash, float Until)> Readings = [];

        public string Feedback(CombatHudItem item, float now)
        {
            if (item.Reading is not { } readout) return "";
            string flash = "";
            float until = 0;
            if (Readings.TryGetValue(item.Key, out var last))
            {
                (flash, until) = (last.Flash, last.Until);
                if (item.Key == "combat_overdrive" && readout.State == RandomHudState.Active &&
                    last.End > now && readout.Until > last.End)
                    (flash, until) = ($"+{readout.Until - last.End:0}s", now + .5f);
                if (item.Slot == 0 && readout.Label.Contains('/') && last.Label.Contains('/') &&
                    int.TryParse(readout.Label.Split('/')[0], out var count) && int.TryParse(last.Label.Split('/')[0], out var previous)
                    && count > previous) (flash, until) = ($"+{count - previous}", now + .5f);
            }
            Readings[item.Key] = (readout.Until, readout.Label, flash, until);
            return readout.Feedback.Length > 0 ? readout.Feedback : until > now ? flash : "";
        }
    }

    private void RegisterCombatHud()
    {
        RegisterHudEffects();
        RegisterEventHandler<EventPlayerDeath>((ev, _) =>
        {
            if (ev.Userid is { IsValid: true } dead && IsHuman(dead)) ForgetCombat(dead);
            return HookResult.Continue;
        });
        RegisterEventHandler<EventRoundEnd>((_, _) =>
        {
            foreach (var player in Utilities.GetPlayers().Where(IsHuman)) ForgetCombat(player);
            return HookResult.Continue;
        });
        AddMenuCommand("css_cchud_open", "css_crchud_open", "按住查看战斗 HUD", (player, _) =>
        {
            if (player is null || !IsHuman(player) || !_enabled || OtherMenuOwnsInput(player)) return;
            if (InspectResults(player, true) || ChaosInspection(player, true)) return;
            RefreshCombatHud(player);
            if (!_combatViews.TryGetValue(player.SteamID, out var view) || view.Held || view.Items.Count == 0) return;
            view.Begin(() =>
            {
                _combat.SetClass(player, "dialog", "Inspecting", true);
                _combat.SetInputCapture(player, true);
            });
            if (view.Mode == "random")
            {
                view.Select("hud_more", view.Items);
                RefreshCombatHud(player);
            }
        });
        AddMenuCommand("css_cchud_close", "css_crchud_close", "松开返回瞄准", (player, _) =>
        {
            if (player is { IsValid: true } && !InspectResults(player, false)) ReleaseCombatInput(player);
        });
        AddMenuCommand("css_cchud_bind", "css_crchud_bind", "查看个人 HUD 的绑键指引", CombatBindingGuide);
        AddTimer(0.1f, RefreshTigaWhite, TimerFlags.REPEAT);
        AddTimer(0.2f, () =>
        {
            if (!_enabled) return;
            var effectsRunning = CaotaiCupVisualEffects.CurrentRound("random") != 0 ||
                CaotaiCupVisualEffects.CurrentRound("chaos") != 0;
            foreach (var player in Utilities.GetPlayers())
            {
                if (!IsHuman(player)) continue;
                RefreshCombatHud(player);
                // Recover a pre-existing snapshot after a hot reload or entity recreation.
                if (effectsRunning && _effectsViews.GetValueOrDefault(player.Slot)?.Active != true)
                    OnHudEffectsChanged(player.Slot);
            }
        }, TimerFlags.REPEAT);
        RegisterListener<Listeners.OnMapEnd>(ClearCombatHud);
    }

    private void RefreshTigaWhite()
    {
        var random = _enabled ? CaotaiCupRandomAccess.TryGet() : null;
        if (random?.IsRunning != true && _whiteCombatViews.Count == 0) return;
        foreach (var player in Utilities.GetPlayers().Where(IsHuman))
        {
            if (random?.IsTigaWhite(player) == true)
            {
                if (!_combat.IsAlive)
                {
                    _combatViews.Clear();
                    _whiteCombatViews.Clear();
                    _combat.EnsureEntity();
                }
                if (_combat.IsAlive && _whiteCombatViews.Add(player.SteamID))
                    _combat.SetClass(player, "tiga_white", "HudVisible", true);
            }
            else if (_whiteCombatViews.Remove(player.SteamID))
                _combat.SetClass(player, "tiga_white", "HudVisible", false);
        }
    }

    private static void CombatBindingGuide(CCSPlayerController? player, CommandInfo command)
    {
        var key = command.ArgCount == 2 ? command.GetArg(1).ToLowerInvariant() : "";
        if (key.Length is < 1 or > 24 || command.ArgCount != 2 ||
            !key.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
        {
            CaotaiCupChat.Reply(player, "用法：/cchud_bind 键名（例如 F8）。默认留空，命令只显示指引。");
            return;
        }
        if (player is not { IsValid: true }) { CaotaiCupChat.Reply(null, "请在游戏内查看自己的绑键指引。"); return; }
        PrintCombatBinding(player, key);
    }

    private static void PrintCombatBinding(CCSPlayerController player, string key)
    {
        player.PrintToConsole($"[草台杯] 先输入 bind \"{key}\" 查询旧绑定，选空闲键或记下旧值。");
        player.PrintToConsole("alias +cc_inspect css_cchud_open");
        player.PrintToConsole("alias -cc_inspect css_cchud_close");
        player.PrintToConsole($"bind \"{key}\" +cc_inspect");
        player.PrintToConsole($"[草台杯] 解绑：unbind \"{key}\"。如原来有绑定，请重新绑定原指令。");
        CaotaiCupChat.Reply(player, "已在控制台显示查看 HUD 的绑键步骤。");
    }

    private bool OtherMenuOwnsInput(CCSPlayerController p)
    {
        var id = p.SteamID.ToString();
        return _atlases.ContainsKey(p.SteamID) || _personalViews.ContainsKey(id) || _navigator.HasSession(id) || _votePages.ContainsKey(id)
            || _heldMatchViews.ContainsKey(id) || IsVoteDraftAwaitingInput(id) || _chatRelays.ContainsKey(id)
            || FirstRoundGuideOwnsInput(p);
    }

    private static bool ChaosInspection(CCSPlayerController player, bool held) =>
        CaotaiCupGameModeRegistry.Find("chaos") is IServiceProvider service &&
        service.GetService(typeof(Func<CCSPlayerController, bool, bool>)) is Func<CCSPlayerController, bool, bool> show &&
        show(player, held);

    private static CombatHudContent? ReadCombat(CCSPlayerController player)
    {
        if (CaotaiCupRandomAccess.TryGet() is { IsRunning: true } random)
        {
            var description = CaotaiCupPreferencesAccess.TryGet()?.Get(player.SteamID.ToString()).RandomDescription
                ?? RandomDescriptionMode.Detailed;
            if (random is IRandomCombatHud live)
                return live.ReadCombatHud(player) is { } snapshot
                    ? CombatHudContent.FromSnapshot(snapshot, description, SavedLayout(player).Pins()) : null;
            return random.GetView(player) is { } view ? CombatHudContent.FromRandom(view, description) : null;
        }
        if (CaotaiCupAbilityAccess.TryGet() is ICombatAbilityHud ability && ability.GetHud(player) is { } role)
            return CombatHudContent.FromAbility(role);
        return null;
    }

    private static CombatHudLayout SavedLayout(CCSPlayerController player) =>
        CaotaiCupPreferencesAccess.TryGet()?.Get(player.SteamID.ToString()).HudLayout?.Clamp() ?? CombatHudLayout.Default;

    private void RefreshCombatHud(CCSPlayerController player)
    {
        if (OtherMenuOwnsInput(player) || !player.PawnIsAlive)
        {
            ForgetCombat(player);
            return;
        }
        var data = ReadCombat(player);
        if (data is null || data.Empty)
        {
            if (_combatViews.TryGetValue(player.SteamID, out var stale) && stale.Items.Count > 0)
                ForgetCombat(player);
            return;
        }
        if (!_combat.IsAlive)
        {
            _combatViews.Clear();
            _whiteCombatViews.Clear();
            _combat.EnsureEntity();
            if (!_combat.IsAlive) return;
        }
        if (!_combatViews.TryGetValue(player.SteamID, out var view)) _combatViews[player.SteamID] = view = new();
        if (view.Mode != data.Mode)
        {
            ReleaseCombatInput(player);
            view.Mode = data.Mode;
        }
        var paint = view.Paint;
        paint.Style(_combat, player, "dialog", "visible", "HudVisible");
        var blind = CaotaiCupRandomAccess.TryGet()?.GetBlindView(player);
        paint.Style(_combat, player, "blind_mask", "visible", blind is null ? "" : "HudVisible");
        if (blind is not null)
        {
            for (var index = 0; index < 20; index++)
                paint.Style(_combat, player, "blind_tile_" + index, "black", (blind.CoveredTiles & (1u << index)) != 0 ? "BlindCovered" : "");
            paint.Text(_combat, player, "blind_enemy_distances", blind.Distances);
        }
        var positions = SavedLayout(player);
        view.LowerEffects = HudEffectsPresentation.UseLowerStrip(positions, blind != null);
        paint.Position(_combat, player, "buffs", positions.Buffs);
        bool randomMode = data.Mode == "random";
        paint.Style(_combat, player, "skills", "mode", randomMode ? "SplitSkills" : "");
        paint.Position(_combat, player, "skills", positions.Skills);
        paint.Position(_combat, player, "intel", positions.Intel);
        view.Items.Clear();
        void Slot(string id, CombatHudItem? item)
        {
            paint.Style(_combat, player, id, "visible", item is null ? "" : "HudVisible");
            if (item is null) return;
            view.Items[id] = item;
            if (id.StartsWith("skill_", StringComparison.Ordinal) || id.StartsWith("buff_", StringComparison.Ordinal))
            {
                var reading = item.Reading;
                paint.Style(_combat, player, id, "state", reading == null ? "" : "State" + reading.State);
                var feedback = view.Feedback(item, Server.CurrentTime);
                if (id.StartsWith("skill_", StringComparison.Ordinal))
                {
                    paint.Text(_combat, player, id + "_feedback", feedback);
                    paint.Text(_combat, player, id + "_clock", reading?.Label ?? "");
                    int step = (int)MathF.Round(Math.Clamp(reading?.Progress ?? 0, 0, 1) * 20);
                    paint.Style(_combat, player, id + "_fill", "meter", "Fill" + step);
                }
                else if (feedback.Length > 0) item = item with { Caption = feedback };
            }
            paint.Glyph(_combat, player, id + "_icon", item.Icon, item.Quality);
            paint.Style(_combat, player, id + "_icon", "empty", item.Icon.Length == 0 ? "NoIcon" : "");
            string label = item.Slot > 0 && item.Reading != null
                ? $"[{item.KeyLabel}] {item.Reading.Counter}" : item.Caption;
            paint.Text(_combat, player, id + "_label", label);
            paint.Text(_combat, player, id + "_hint", item.Name + " · " + item.Hint);
            var styled = data.Mode == "random" && view.Held;
            paint.Style(_combat, player, id, "buff_text", styled ? "RbHudUsesStyles" : "");
            if (styled)
            {
                paint.Text(_combat, player, $"rb_tip_{id}_title", item.Name);
                var page = RandomDescriptionRendering.Preview(RandomDescriptionRendering.Pages(item.Hint, item.ColorNumbers, 11, 4));
                RandomDescriptionRendering.Paint(paint, _combat, player, "rb_tip_" + id, item.Quality, page, 4);
            }
        }
        for (var i = 0; i < CombatHudContent.CompactBuffCount; i++)
            Slot("buff_" + i, data.Buffs.ElementAtOrDefault(i));
        for (var i = 0; i < 3; i++)
        {
            var skill = randomMode ? data.Skills.FirstOrDefault(item => item.Slot == i + 1)
                : data.Skills.ElementAtOrDefault(i);
            Slot("skill_" + i, skill);
        }
        Slot("intel_item", data.Intel);
        var extra = data.Buffs.Count - CombatHudContent.CompactBuffCount;
        paint.Style(_combat, player, "hud_more", "visible", extra > 0 ? "HudVisible" : "");
        if (extra > 0) paint.Text(_combat, player, "hud_more_count", "+" + extra);
        else if (!randomMode) view.CollapseCollection();
        paint.Style(_combat, player, "collection", "visible", view.Expanded ? "HudVisible" : "");
        if (view.Expanded)
        {
            if (randomMode)
            {
                var stats = CaotaiCupRandomAccess.TryGet()?.GetOverviewStats(player);
                paint.Text(_combat, player, "summary_stats", stats == null ? "" :
                    $"生命上限 {stats.MaxHealth}   ·   持刀移速 {stats.KnifeSpeed:F0}   ·   伤害 ×{stats.DamageMultiplier:F2}");
                paint.Text(_combat, player, "summary_skills", string.Join("    ", data.Skills
                    .Where(skill => skill.Slot > 0).Select(skill => $"{skill.Name}  {skill.Caption}")));
            }
            for (var i = 0; i < RandomCollectionSlots; i++) Slot("all_" + i, data.Buffs.ElementAtOrDefault(i));
        }
        var detail = view.DetailKey is null ? null : view.Items.Values.FirstOrDefault(x => x.Key == view.DetailKey);
        if (detail is null) view.ClearDetail();
        paint.Style(_combat, player, "detail", "visible", detail is null ? "" : "HudVisible");
        if (detail is not null)
        {
            paint.Text(_combat, player, "hud_title", detail.Name);
            paint.Text(_combat, player, "hud_description", detail.Detail);
            paint.Style(_combat, player, "detail", "buff_text", data.Mode == "random" ? "RbHudUsesStyles" : "");
            if (data.Mode == "random")
            {
                var page = RandomDescriptionRendering.Preview(RandomDescriptionRendering.Pages(detail.Detail, detail.ColorNumbers, 22, 14));
                RandomDescriptionRendering.Paint(paint, _combat, player, "rb_combat_detail", detail.Quality, page, 14);
            }
        }
    }

    private bool HandleCombatClick(CCSPlayerController player, CCSCustomHudLayout layout, string id)
    {
        if (!_combat.IsOurLayout(layout)) return false;
        if (!_combatViews.TryGetValue(player.SteamID, out var view) || !view.Held || OtherMenuOwnsInput(player)) return true;
        view.Select(id, view.Items);
        RefreshCombatHud(player);
        return true;
    }

    private void ReleaseCombatInput(CCSPlayerController player)
    {
        ChaosInspection(player, false);
        if (!_combatViews.TryGetValue(player.SteamID, out var view) || !view.Held) return;
        view.Release(() => _combat.ReleaseInput(player));
        view.Paint.Style(_combat, player, "collection", "visible", "");
        view.Paint.Style(_combat, player, "detail", "visible", "");
        _combat.SetClass(player, "dialog", "Inspecting", false);
    }

    private void ForgetCombat(CCSPlayerController player)
    {
        ReleaseCombatInput(player);
        if (!_combatViews.ContainsKey(player.SteamID)) return;
        // Preserve the delta cache: the shared entity still has this player's per-panel classes.
        var view = _combatViews[player.SteamID];
        view.Readings.Clear();
        view.LowerEffects = false;
        view.Paint.Style(_combat, player, "dialog", "visible", "");
        view.Items.Clear();
    }

    private void ClearCombatHud()
    {
        foreach (var player in Utilities.GetPlayers().Where(IsHuman)) ReleaseCombatInput(player);
        ClearHudEffects();
        _combat.RemoveEntity();
        _combatViews.Clear();
        _whiteCombatViews.Clear();
        _editorStates.Clear();
        _cardPaint.Clear();
    }
}
