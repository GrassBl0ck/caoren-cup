using System.Text.Json;
using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Extensions;

namespace CaorenCup.Gamemodes.Chaos;

public sealed partial class ChaosPlugin
{
    private Dictionary<ulong, int>? _decorations;
    private bool _invalidDecorationFile;
    private static Dictionary<ulong, int> ReadDecorations(string path) =>
        JsonSerializer.Deserialize<Dictionary<ulong, int>>(File.ReadAllText(path)) ?? [];

    private void PrepareDecorations()
    {
        if (_invalidDecorationFile || _decorations != null) return;
        var path = Path.Combine(ModuleDirectory, "chaos-decorations.json");
        // Do not mark the live cache invalid on a transient read failure.
        if (File.Exists(path)) _decorations = ReadDecorations(path);
    }

    private int Decoration(ulong steamId, int level)
    {
        if (_invalidDecorationFile) return level < 0 ? 1 : -1;
        if (level < 0 && _decorations != null) return Math.Clamp(_decorations.GetValueOrDefault(steamId, 1), 0, 3);
        var path = Path.Combine(ModuleDirectory, "chaos-decorations.json");
        try
        {
            _decorations ??= File.Exists(path) ? ReadDecorations(path) : [];
            if (level is >= 0 and <= 3 && steamId != 0)
            {
                var updated = new Dictionary<ulong, int>(_decorations) { [steamId] = level };
                File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(updated));
                File.Move(path + ".tmp", path, true);
                _decorations = updated;
            }
            return Math.Clamp(_decorations.GetValueOrDefault(steamId, 1), 0, 3);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            LogHudError(ex.Message);
            if (_decorations == null) _invalidDecorationFile = true;
            return level < 0 ? 1 : -1;
        }
    }

    private sealed partial class Festival
    {
        private readonly Dictionary<uint, (string Message, double Until)> feedback = [];
        private readonly HashSet<uint> scopedDot = [];
        private double nextFallback, nextClock;
        private string phase = "";
        private readonly Dictionary<uint, string> sentPhase = [];
        private string objective = "";
        public float PurchaseEnds;
        private bool warnedRecall;
        private void Notice(CCSPlayerController p, string message, double seconds = 1.4)
        {
            if (p.IsBot || p.IsHLTV) return;
            feedback[p.EntityHandle.Raw] = (message, Now + seconds);
            p.PrintToCenter(message);
        }

        public string PhaseText(bool showPurchase = true)
        {
            if (!timer.IsRunning) return paused ? "暂停中 · 恢复后继续" : "准备中";
            var shopLeft = PurchaseEnds == float.MaxValue ? 0 : Math.Max(0, Math.Ceiling(PurchaseEnds - Server.CurrentTime));
            string buy = showPurchase && shopLeft > 0 ? $" · 购买 {shopLeft}s" : "";
            if (Timed(id)) return $"{Names[id]} · {Math.Max(0, Math.Ceiling(clock.Seconds - Now))} 秒{buy}";
            if (recall) return $"正在归位 · {Math.Max(0, Math.Ceiling(clock.Seconds + 5 - Now))} 秒后恢复移动";
            if (!live) return $"狂欢 · 无限复活 · {Math.Max(0, Math.Ceiling(clock.Seconds - Now))} 秒后归位{buy}";
            var rules = Utilities.GetGameRules() ?? Proxy().GameRules!;
            if (rules.BombPlanted)
            {
                var bomb = Utilities.FindAllEntitiesByDesignerName<CPlantedC4>("planted_c4").FirstOrDefault(c => c.IsValid && c.BombTicking);
                return bomb == null ? "炸弹已安放 · 保护或拆除" :
                    $"炸弹已安放 · {Math.Max(0, Math.Ceiling(bomb.C4Blow - Server.CurrentTime))} 秒";
            }
            int left = Math.Max(0, (int)Math.Ceiling(rules.RoundStartTime + rules.RoundTime - Server.CurrentTime));
            return $"爆破 · 不再复活 · {left / 60}:{left % 60:00}";
        }

        private string PhaseFor(CCSPlayerController player) =>
            id == 5 && Tiny(player) ? PhaseText(showPurchase: false) : phase;

        private string Status(CCSPlayerController p)
        {
            uint key = p.EntityHandle.Raw;
            if (recall) return "锁定移动 · 补齐装备 · 准备爆破";
            if (!p.PawnIsAlive && !live && id != 7 && lives.TryGetValue(key, out var state) && double.IsFinite(state.Due))
                return $"复活 {Math.Max(0, state.Due - Now):F1} 秒";
            if (feedback.TryGetValue(key, out var msg) && Now < msg.Until) return msg.Message;
            var signal = signals.GetValueOrDefault(key, "");
            return signal.Length != 0 ? signal : objective;
        }

        private CCSCustomHudLayout? hud;
        private bool hudFailed, splitHud;
        private readonly Dictionary<uint, (int Level, string Signal, int Cracks)> shown = [];
        private readonly Dictionary<uint, string> signals = [];
        private int steps = 40;
        private bool pulse, showRecall, showBar;
        private readonly Dictionary<uint, string> themes = [];
        private string Theme(CCSPlayerController p)
        {
            if (recall) return "";
            var motionState = motion.GetValueOrDefault(p.EntityHandle.Raw);
            return id switch
            {
                3 when motionState?.Punished == true => "Stop",
                3 => light switch { 0 => "Green", 1 => "Yellow", _ => "Red" },
                4 when p.PlayerPawn.Value?.AbsVelocity.Length2D() > 80 => "Fast",
                7 when motionState?.Frozen == true => "Ice",
                8 when motionState?.Speed >= 650 => "Red",
                8 when motionState?.Speed >= 350 => "Yellow",
                9 when Now < glitchUntil => "Glitch",
                10 => gear switch { 0 => "Slow", 1 => "Ice", 3 => "Yellow", 4 => "Fast", 5 => "Red", _ => "" },
                11 when motionState?.Controlled == true => "Gazed",
                12 when motionState is { Diving: true } => motionState.Heavy ? "Red" : "Ice",
                14 when motionState?.Casting == true => "Yellow",
                16 when outfits.TryGetValue(p.EntityHandle.Raw, out var outfit) && outfit.Active => Now - outfit.Started >= 6 ? "Expiring" : "Cloaked",
                _ => ""
            };
        }
        public void Display(Func<ulong, int, int> decoration, HashSet<uint> nativeHud, bool split)
        {
            if (finished || Server.TickCount % 6 != 0) return;
            if (paused)
            {
                if (Server.TickCount % 30 == 0)
                    foreach (var p in Players().Where(p => !p.IsBot)) p.PrintToCenter("暂停中 · 恢复后继续");
                return;
            }
            if (!timer.IsRunning) return;
            var viewers = Utilities.GetPlayers().Where(p => p.IsValid && !p.IsBot && !p.IsHLTV).ToArray();
            if (viewers.Length == 0) return;
            try
            {
                if (IsCarnival && !recall && !warnedRecall && clock.Seconds - Now <= 3)
                {
                    warnedRecall = true;
                    CaorenCupAudioAccess.Play("menu.click");
                    ChaosChat.Global("3 秒后归位，随后开始爆破，不再复活。");
                }
                if (Now >= nextClock)
                {
                    nextClock = Now + .2;
                    phase = PhaseText();
                    objective = live ? "T 安放炸弹 · CT 阻止或拆除" : "";
                }
                if (Now >= nextFallback)
                {
                    nextFallback = Now + .5;
                    foreach (var viewer in viewers)
                    {
                        if (hudFailed || nativeHud.Contains(viewer.EntityHandle.Raw))
                            viewer.PrintToCenterHtml($"<font color='#ffd864'>{PhaseFor(viewer)}</font><br>{System.Net.WebUtility.HtmlEncode(Status(viewer))}");
                        else if (recall || IsCarnival && clock.Seconds - Now <= 3)
                            viewer.PrintToCenter(phase);
                    }
                }
                if (hud == null && !hudFailed)
                {
                    hud = Utilities.CreateEntityByName<CCSCustomHudLayout>("custom_hud_layout");
                    if (hud == null) { hudFailed = true; return; }
                    hud.StrLayout = "panorama/layout/custom_game/caoren_carnival.xml";
                    hud.DispatchSpawn();
                    return;
                }
                if (hud is not { IsValid: true }) { hudFailed = true; return; }
                if (split != splitHud)
                    hud.SetHasClass("festival", "SplitHud", splitHud = split);
                var remaining = clock.Seconds - Now;
                bool bar = IsCarnival && !recall;
                if (bar != showBar) hud.SetHasClass("festival", "Carnival", showBar = bar);
                if (recall != showRecall) hud.SetHasClass("festival", "Recall", showRecall = recall);
                bool urgent = bar && remaining <= 3;
                if (urgent != pulse) hud.SetHasClass("festival", "Pulse", pulse = urgent);
                if (bar)
                {
                    int count = Math.Clamp((int)Math.Ceiling(40 * remaining / clock.Seconds), 0, 40);
                    while (steps > count) hud.SetHasClass("step" + (--steps), "Spent", true);
                }
                foreach (var p in viewers)
                {
                    var key = p.EntityHandle.Raw;
                    string heading = PhaseFor(p);
                    if (sentPhase.GetValueOrDefault(key) != heading)
                    {
                        hud.SetDialogVariableStringForPlayer(p, "festival", "phase", heading);
                        sentPhase[key] = heading;
                    }
                    var theme = Theme(p);
                    var previous = themes.GetValueOrDefault(key, "");
                    if (theme != previous)
                    {
                        if (previous != "") hud.SetHasClassForPlayer(p, "festival", previous, false);
                        if (theme != "") hud.SetHasClassForPlayer(p, "festival", theme, true);
                        themes[key] = theme;
                    }
                    int level = decoration(p.SteamID, -1);
                    string signal = Status(p);
                    if (id == 1)
                    {
                        bool dot = p.PawnIsAlive && p.PlayerPawn.Value is { IsScoped: false } pawn &&
                            pawn.WeaponServices?.ActiveWeapon.Value?.DesignerName == "weapon_ssg08";
                        if (dot ? scopedDot.Add(key) : scopedDot.Remove(key))
                            hud.SetHasClassForPlayer(p, "festival", "ScoutDot", dot);
                    }
                    bool known = shown.TryGetValue(key, out var prior);
                    int cracks = theme == "Gazed" ? Math.Clamp(motion[key].Jumps, 0, 6) : 0;
                    for (int i = Math.Min(prior.Cracks, cracks) + 1; i <= Math.Max(prior.Cracks, cracks); i++)
                        hud.SetHasClassForPlayer(p, "festival", "Crack" + i, i <= cracks);
                    if (!known || level != prior.Level)
                    {
                        hud.SetHasClassForPlayer(p, "festival", "Decor", level > 0);
                        hud.SetHasClassForPlayer(p, "festival", "More", level >= 2);
                        hud.SetHasClassForPlayer(p, "festival", "Max", level == 3);
                    }
                    if (!known || signal != prior.Signal) hud.SetDialogVariableStringForPlayer(p, "festival", "signal", signal);
                    shown[key] = (level, signal, cracks);
                }
            }
            catch (Exception ex)
            {
                hudFailed = true;
                LogHudError(ex.Message);
                RemoveHud();
            }
        }
        private void RemoveHud()
        {
            var old = hud;
            hud = null;
            if (old is { IsValid: true }) old.Remove();
        }
    }
}
