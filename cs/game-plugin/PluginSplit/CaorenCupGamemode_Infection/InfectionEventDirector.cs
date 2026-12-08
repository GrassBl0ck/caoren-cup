namespace CaorenCup.Gamemodes.Infection;

internal enum InfectionEventKind { C4, Insight, Timescale }
internal enum InfectionEventSiteLabel { A, B }
internal readonly record struct InfectionEventCue(InfectionEventKind Kind, InfectionEventSiteLabel? Site);
internal readonly record struct InfectionEventHud(InfectionEventKind Kind, int SecondsLeft, InfectionEventSiteLabel? Site);

internal interface IInfectionEventEffects
{
    void Start(InfectionEventCue cue, Func<bool> isCurrent);
    // False means the effect was superseded by another owner.
    bool Maintain(InfectionEventCue cue);
    // First call releases the native bomb; later calls drain native think/death callbacks.
    bool Blast(Func<bool> isCurrent, Func<double> elapsed);
    void Clean();
}

// Game-thread only. Round time decides when to draw; a monotonic wall clock decides when to end.
// No scheduled native callbacks: every pulse must present its original round identity.
internal sealed class InfectionEventDirector(IInfectionEventEffects effects, TimeProvider clock,
    Func<int, int> draw, Action<Exception> report)
{
    internal const int C4Seconds = 20;
    // R42/R44, on the measured Linux build at 1x: C4Blow=now -> native event in ~1s.
    // This is a release target, not a guarantee about a different engine or a stalled tick.
    internal const double C4ReleaseAt = C4Seconds - 1.0;

    private sealed class Active(InfectionEventCue cue, int seconds)
    {
        internal InfectionEventCue Cue => cue;
        internal int Seconds => seconds;
        internal bool Released { get; set; }
        internal bool NativeFinished { get; set; }
        internal long? Started { get; set; }
        internal double Elapsed(TimeProvider time) => Started is { } start ? time.GetElapsedTime(start).TotalSeconds : 0;
    }

    private InfectionRoundId? _round;
    private int _minute;
    private Active? _active;
    private bool _busy;
    private bool _needsCleanup;
    private bool _reportedCleanup;

    internal void Open(InfectionRoundId round)
    {
        if (!double.IsFinite(round.Deadline)) throw new ArgumentOutOfRangeException(nameof(round));
        if (_round is { } previous) Close(previous);
        RequireClean();
        _minute = 0;
        _round = round;
    }

    internal void Close(InfectionRoundId round)
    {
        if (!ReferenceEquals(_round, round)) return;
        _round = null;
        _active = null; // Invalidate before touching native state, even on reentry.
        RetryCleanup();
    }

    internal InfectionEventHud? Hud
    {
        get
        {
            if (_active is not { Started: not null } active) return null;
            var left = active.Seconds - active.Elapsed(clock);
            return left > 0 ? new(active.Cue.Kind, (int)Math.Ceiling(left), active.Cue.Site) : null;
        }
    }

    internal void Pulse(InfectionRoundId round, double now, bool accepting, bool paused)
    {
        if (!ReferenceEquals(round, _round) || _busy || !double.IsFinite(now)) return;
        var minute = 0;
        for (int i = 1; i <= 5 && now >= round.Deadline - (InfectionRound.DurationSeconds - 60 * i); i++) minute = i;
        var due = minute > _minute;
        _minute = Math.Max(_minute, minute); // Consume a crossed slot even if busy, paused, or unavailable.

        if (!accepting || minute == 5)
        {
            Close(round); // A closed game cannot become eligible again under the same token.
            return;
        }
        if (paused)
        {
            _active = null;
            RetryCleanup();
            return;
        }
        if (_active is { } active)
        {
            Run(() =>
            {
                var elapsed = active.Elapsed(clock);
                if (elapsed < active.Seconds && !effects.Maintain(active.Cue))
                {
                    _active = null;
                    return;
                }
                if (!IsCurrent(round, active)) return;
                if (active.Cue.Kind != InfectionEventKind.C4)
                {
                    if (elapsed >= active.Seconds) _active = null;
                    return;
                }
                if (elapsed < C4ReleaseAt) return;
                active.Released = true;
                if (!active.NativeFinished)
                    active.NativeFinished = effects.Blast(() => IsCurrent(round, active), () => active.Elapsed(clock));
                // Keep the rule/HUD at 20 seconds even if confirmation is observed earlier.
                if (elapsed >= active.Seconds && active.NativeFinished && IsCurrent(round, active)) _active = null;
            });
            return; // Do not start another event in the same pulse as any old effect.
        }
        RetryCleanup();
        if (!due || _needsCleanup || !ReferenceEquals(round, _round)) return;
        Run(() =>
        {
            var kind = draw(3) switch
            {
                0 => InfectionEventKind.C4,
                1 => InfectionEventKind.Insight,
                2 => InfectionEventKind.Timescale,
                _ => throw new InvalidOperationException("回合事件抽签超界。"),
            };
            InfectionEventSiteLabel? site = kind == InfectionEventKind.C4 ? draw(2) switch
            {
                0 => InfectionEventSiteLabel.A,
                1 => InfectionEventSiteLabel.B,
                _ => throw new InvalidOperationException("爆破点抽签超界。"),
            } : null;
            Start(round, new(kind, site));
        });
    }

    private void Start(InfectionRoundId round, InfectionEventCue cue)
    {
        var effect = new Active(cue, cue.Kind == InfectionEventKind.C4 ? C4Seconds : 10);
        _needsCleanup = true; // Track partial side effects even when Start throws.
        _reportedCleanup = false;
        _active = effect;
        effects.Start(effect.Cue, () => IsCurrent(round, effect));
        effect.Started = clock.GetTimestamp();
    }

    private bool IsCurrent(InfectionRoundId round, Active active) =>
        ReferenceEquals(round, _round) && ReferenceEquals(active, _active);

    private void Run(Action operation)
    {
        _busy = true;
        try { operation(); }
        catch (Exception ex) { _active = null; report(ex); }
        finally
        {
            _busy = false;
            if (_active is null) RetryCleanup();
        }
    }

    internal void RejectC4()
    {
        if (_busy || _active?.Cue.Kind != InfectionEventKind.C4) return;
        Run(() => throw new InvalidOperationException("天降 C4 已取消：原生判胜、发包或 1 倍速安全门已失效。"));
    }

    internal void RetryCleanup()
    {
        if (_busy) return;
        try { RequireClean(); }
        catch (Exception ex)
        {
            if (_reportedCleanup) return;
            _reportedCleanup = true;
            report(ex);
        }
    }

    internal void RequireClean()
    {
        if (_busy) throw new InvalidOperationException("回合事件仍在处理原生回调。");
        if (!_needsCleanup || _active is not null) return;
        _busy = true;
        try
        {
            effects.Clean();
            _needsCleanup = false;
        }
        finally { _busy = false; }
    }
}

internal sealed record InfectionEventScaleAccess(Func<float> Read, Action<float> Write);

// Only restore a still-owned value. Record the lease before entering native SetValue, since it
// can throw either before or after the write. A successful-but-throwing restore is not repeated.
internal sealed class InfectionEventScale(Func<InfectionEventScaleAccess> bind)
{
    internal const float Applied = 1.75f;
    private InfectionEventScaleAccess? _access;
    private float _before;
    private bool _wrote;

    internal void Begin()
    {
        if (_access is not null) throw new InvalidOperationException("已有时间加速租约。");
        var access = bind();
        _before = access.Read();
        if (!float.IsFinite(_before)) throw new InvalidOperationException("host_timescale 原值无效。");
        _access = access;
        _wrote = _before != Applied;
        if (!_wrote) return;
        access.Write(Applied);
        if (access.Read() != Applied) throw new InvalidOperationException("host_timescale 写入未生效。");
    }

    internal bool Observe()
    {
        if (_access is not { } access) return false;
        if (access.Read() == Applied) return true;
        _access = null; // An observed external change permanently supersedes this lease.
        return false;
    }

    internal void Restore()
    {
        if (_access is not { } access) return;
        if (_wrote && access.Read() == Applied)
        {
            access.Write(_before);
            if (access.Read() != _before) throw new InvalidOperationException("host_timescale 恢复未生效。");
        }
        _access = null;
    }
}

internal readonly record struct InfectionEventPlayer(uint Id, uint Pawn, InfectionSide Side)
{
    internal static InfectionEventPlayer? Admit(uint id, uint? livingPawn, InfectionSide roster, InfectionSide team) =>
        livingPawn is uint pawn && roster is (InfectionSide.Guard or InfectionSide.Infected) && roster == team
            ? new(id, pawn, roster) : null;

    internal static bool CanSee(InfectionEventPlayer? viewer, InfectionEventPlayer? target) =>
        viewer is { } v && target is { } t && v.Id != t.Id && v.Pawn != t.Pawn;
}
