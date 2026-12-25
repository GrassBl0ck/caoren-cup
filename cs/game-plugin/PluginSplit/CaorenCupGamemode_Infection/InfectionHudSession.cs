using System.Globalization;

namespace CaorenCup.Gamemodes.Infection;

internal enum InfectionHudRole { Observer, Guard, Infected }

// ControllerHandle is the full CSS entity handle (index AND serial), never a slot or Steam ID.
internal readonly record struct InfectionHudRecipient(int Slot, uint ControllerHandle);
internal readonly record struct InfectionHudPlayer(InfectionHudRecipient Recipient, InfectionHudRole Role,
    double? SpawnProtectionSeconds = null, InfectionTerritorySide? Territory = null, int CaptureBlend = 0);
internal readonly record struct InfectionHudEvent(string? Title, double RemainingSeconds);
internal readonly record struct InfectionHudRound(double RemainingSeconds, int GuardsRemaining, int GuardKills,
    InfectionHudEvent? Event = null);

internal interface IInfectionHudSurface
{
    bool IsAlive { get; }
    void Create();
    void Remove();
    void SetClass(InfectionHudRecipient player, string panel, string name, bool enabled);
    void SetText(InfectionHudRecipient player, string panel, string name, string value);
}

// Server-thread only. The caller decides when a round, event, or protection lease is live.
internal sealed class InfectionHudSession(IInfectionHudSurface surface, Action<string, Exception>? warn = null)
{
    internal const string Layout = "panorama/layout/custom_game/caoren_infection_hud.xml";
    internal const string Root = "infection_hud";
    internal const string TerritoryPanel = "infection_territory";
    internal const string TerritoryHidden = "InfectionTerritoryHidden";
    internal const string TerritoryRed = "InfectionTerritoryRed";
    internal const string TerritoryNeutral = "InfectionTerritoryNeutral";
    internal const string EventPanel = "infection_event_panel";
    internal const string SpawnPanel = "infection_spawn";
    internal const string Hidden = "InfectionHidden";
    internal const string GuardClass = "InfectionGuard";
    internal const string InfectedClass = "InfectionTerrorist";
    internal const double RefreshInterval = .125;
    internal const double RetryInterval = 2;

    private readonly record struct TextKey(int Seconds, int Guards, int Kills, string Event, int EventSeconds, int Spawn);

    private sealed record View(InfectionHudRole Role, string Clock, string Guards, string Kills,
        string Event, string EventClock, string Spawn, InfectionTerritorySide? Territory = null, int CaptureBlend = 0)
    {
        internal TextKey Text { get; init; }
        internal static readonly View Off = new(InfectionHudRole.Observer, "", "", "", "", "", "");
        internal bool Visible => Role != InfectionHudRole.Observer;
        internal bool ShowEvent => Event.Length != 0;
        internal bool ShowSpawn => Spawn.Length != 0;
    }

    private readonly Dictionary<int, (InfectionHudRecipient Recipient, View? View)> _sent = [];
    private readonly Dictionary<int, InfectionHudPlayer> _roster = [];
    private bool _enabled;
    private bool _ownsLayout;
    private bool _retiring;
    private bool _warnedDisplay;
    private bool _warnedRemoval;
    private double _sampleAt = double.NegativeInfinity;
    private double _retryAt = double.NegativeInfinity;
    private double _pollRemovalAt;
    private double _retryRemovalAt;

    internal void StartRound(double now, bool layoutAvailable = true)
    {
        Stop(now);
        _enabled = layoutAvailable;
    }

    internal void Stop(double now)
    {
        _enabled = false;
        _sampleAt = double.NegativeInfinity;
        Retire(now);
    }

    internal void ForgetSlot(int slot, double now)
    {
        // Native per-player layout state may outlive the managed controller at this slot.
        // Do not send a hide/clear to a recycled slot; retire this shared generation instead.
        if (_sent.ContainsKey(slot)) Retire(now);
    }

    internal void Pulse(double now, InfectionHudRound? round, IReadOnlyList<InfectionHudPlayer> players)
    {
        if (round is null) { Stop(now); return; }
        if (!DrainRemoval(now) || !_enabled || now < _retryAt) return;
        try
        {
            _roster.Clear();
            for (int i = 0; i < players.Count; i++)
            {
                var player = players[i];
                _roster.Add(player.Recipient.Slot, player);
            }
            foreach (var (slot, old) in _sent)
            {
                if (_roster.TryGetValue(slot, out var current) && current.Recipient == old.Recipient) continue;
                Retire(now); // Missing disconnect callback or replacement controller; never reuse this layout.
                return;
            }

            if (_ownsLayout && !surface.IsAlive)
            {
                _ownsLayout = false;
                _sent.Clear();
            }
            bool sample = now >= _sampleAt;
            if (sample) _sampleAt = now + RefreshInterval;

            var data = round.Value;
            int eventSeconds = data.Event is { } ev && !string.IsNullOrWhiteSpace(ev.Title)
                ? WholeSeconds(ev.RemainingSeconds) : 0;
            string? clock = null, guards = null, kills = null, eventClock = null;
            int seconds = WholeSeconds(data.RemainingSeconds);
            string title = eventSeconds > 0 ? data.Event!.Value.Title! : "";
            for (int i = 0; i < players.Count; i++)
            {
                var player = players[i];
                var recipient = player.Recipient;
                var role = player.Role is InfectionHudRole.Guard or InfectionHudRole.Infected
                    ? player.Role : InfectionHudRole.Observer;
                var before = _sent.GetValueOrDefault(recipient.Slot).View;
                if (role == InfectionHudRole.Observer && player.Territory is null &&
                    before?.Visible != true && before?.Territory is null) continue;

                int spawnSeconds = WholeSeconds(player.SpawnProtectionSeconds.GetValueOrDefault());
                // Color changes and visibility changes are not delayed by the text throttle.
                var text = new TextKey(seconds, data.GuardsRemaining, data.GuardKills, title, eventSeconds, spawnSeconds);
                if (before?.Role == role && before.Territory == player.Territory &&
                    before.CaptureBlend == player.CaptureBlend)
                {
                    if (role == InfectionHudRole.Observer || before.Text == text) continue;
                    if (!sample && before.ShowEvent == (eventSeconds > 0) && before.ShowSpawn == (spawnSeconds > 0))
                        continue;
                }

                var next = role == InfectionHudRole.Observer ? View.Off with { Territory = player.Territory, CaptureBlend = player.CaptureBlend } : new View(role,
                    clock ??= Clock(seconds),
                    guards ??= FormattableString.Invariant($"守卫剩 {Math.Max(0, data.GuardsRemaining)} 人"),
                    kills ??= FormattableString.Invariant($"有效击杀 {Math.Max(0, data.GuardKills)} · 减时 {Math.Max(0, data.GuardKills) * 0.5:0.#} 秒"),
                    title,
                    eventSeconds > 0 ? eventClock ??= Clock(eventSeconds) : "",
                    spawnSeconds > 0 ? FormattableString.Invariant($"出生保护 {spawnSeconds} 秒；移动或攻击解除") : "", player.Territory, player.CaptureBlend) { Text = text };
                if (next == before) continue;
                if (!_ownsLayout)
                {
                    _ownsLayout = true; // Create can fail after acquiring the entity; still retire it.
                    surface.Create();
                }
                _sent[recipient.Slot] = (recipient, before); // Include partial writes in emergency cleanup.
                Apply(recipient, before, next);
                _sent[recipient.Slot] = (recipient, next);
            }
        }
        catch (Exception ex)
        {
            _retryAt = now + RetryInterval;
            Retire(now);
            ReportOnce(ref _warnedDisplay, "生化 HUD 绑定失败，已暂停显示并限速重试。", ex);
        }
    }

    private static int WholeSeconds(double value) => double.IsFinite(value) && value > 0
        ? (int)Math.Min(int.MaxValue, Math.Ceiling(value)) : 0;

    private static string Clock(int seconds) => string.Create(CultureInfo.InvariantCulture,
        $"{seconds / 60:00}:{seconds % 60:00}");

    private void Apply(InfectionHudRecipient player, View? before, View next)
    {
        void SetClass(string panel, string name, bool enabled) => surface.SetClass(player, panel, name, enabled);
        void Text(string panel, string name, string? old, string value)
        {
            if (old != value) surface.SetText(player, panel, name, value);
        }

        // Hide before mutating any text, and reveal the root only after the first complete write.
        if (before is null || (before.Visible && !next.Visible)) SetClass(Root, Hidden, true);
        if (before is null || (before.ShowEvent && !next.ShowEvent)) SetClass(EventPanel, Hidden, true);
        if (before is null || (before.ShowSpawn && !next.ShowSpawn)) SetClass(SpawnPanel, Hidden, true);
        if (before?.Territory != next.Territory)
        {
            if (next.Territory is null) SetClass(TerritoryPanel, TerritoryHidden, true);
            else
            {
                SetClass(TerritoryPanel, TerritoryRed, next.Territory == InfectionTerritorySide.T);
                SetClass(TerritoryPanel, TerritoryNeutral, next.Territory == InfectionTerritorySide.Neutral);
                if (before?.Territory is null) SetClass(TerritoryPanel, TerritoryHidden, false);
            }
        }

        if ((before?.CaptureBlend ?? 0) != next.CaptureBlend)
        {
            if (before is { CaptureBlend: > 0 }) SetClass(TerritoryPanel, CaptureClass(before.CaptureBlend), false);
            if (next.CaptureBlend > 0) SetClass(TerritoryPanel, CaptureClass(next.CaptureBlend), true);
        }

        if (before is null || before.Role != next.Role)
        {
            // Clear the opposite color first; both colors are explicit on first attach.
            if (next.Role != InfectionHudRole.Guard && (before is null || before.Role == InfectionHudRole.Guard))
                SetClass(Root, GuardClass, false);
            if (next.Role != InfectionHudRole.Infected && (before is null || before.Role == InfectionHudRole.Infected))
                SetClass(Root, InfectedClass, false);
            if (next.Role == InfectionHudRole.Guard) SetClass(Root, GuardClass, true);
            if (next.Role == InfectionHudRole.Infected) SetClass(Root, InfectedClass, true);
        }

        Text(Root, "infection_role", before is null ? null : RoleLabel(before.Role), RoleLabel(next.Role));
        Text(Root, "infection_clock", before?.Clock, next.Clock);
        Text(Root, "infection_guards", before?.Guards, next.Guards);
        Text(Root, "infection_kills", before?.Kills, next.Kills);
        Text(EventPanel, "infection_event", before?.Event, next.Event);
        Text(EventPanel, "infection_event_timer", before?.EventClock, next.EventClock);
        Text(Root, "infection_spawn", before?.Spawn, next.Spawn);

        if (next.ShowEvent && before?.ShowEvent != true) SetClass(EventPanel, Hidden, false);
        if (next.ShowSpawn && before?.ShowSpawn != true) SetClass(SpawnPanel, Hidden, false);
        if (next.Visible && before?.Visible != true) SetClass(Root, Hidden, false);
    }

    internal static string CaptureClass(int blend) =>
        "InfectionCapture" + blend.ToString(CultureInfo.InvariantCulture);

    private static string RoleLabel(InfectionHudRole role) => role switch
    {
        InfectionHudRole.Guard => "守卫者",
        InfectionHudRole.Infected => "感染者",
        _ => "",
    };

    private void Retire(double now)
    {
        if (!_ownsLayout) return;
        if (!_retiring)
        {
            _retiring = true;
            _pollRemovalAt = _retryRemovalAt = now;
        }
        DrainRemoval(now);
    }

    private bool DrainRemoval(double now)
    {
        if (!_retiring) return true;
        if (now < _pollRemovalAt) return false;
        try
        {
            if (!surface.IsAlive)
            {
                _retiring = _ownsLayout = false;
                _sent.Clear();
                return true;
            }
            if (now >= _retryRemovalAt)
            {
                _retryRemovalAt = now + RetryInterval;
                surface.Remove();
            }
            // CSS Remove can be deferred: do not spawn a replacement while the old handle resolves.
            _pollRemovalAt = now + RefreshInterval;
        }
        catch (Exception ex)
        {
            _pollRemovalAt = _retryRemovalAt = now + RetryInterval;
            foreach (var (recipient, _) in _sent.Values)
            {
                try
                {
                    surface.SetClass(recipient, TerritoryPanel, TerritoryHidden, true);
                    surface.SetClass(recipient, Root, Hidden, true);
                }
                catch (Exception) { /* Recipient may no longer exist. Never target a replacement controller. */ }
            }
            ReportOnce(ref _warnedRemoval, "生化 HUD 实体清理失败，将限速重试。", ex);
        }
        return false;
    }

    private void ReportOnce(ref bool warned, string message, Exception error)
    {
        if (warned) return;
        warned = true;
        try { warn?.Invoke(message, error); }
        catch (Exception) { /* Optional display diagnostics must not change round control flow. */ }
    }
}
