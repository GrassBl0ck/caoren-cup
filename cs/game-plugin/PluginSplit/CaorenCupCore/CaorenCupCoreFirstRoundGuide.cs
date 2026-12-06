using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Core;

public sealed partial class CaorenCupCorePlugin
{
    private readonly FirstRoundGuideClock _firstRoundGuide = new();
    private float _nextGuideCheck;

    FirstRoundGuideView? ICaorenCupFirstRoundGuide.ViewFor(ulong steamId) => _firstRoundGuide.ViewFor(steamId);

    bool ICaorenCupFirstRoundGuide.HoldsRoundPresentation(string modeId) => _firstRoundGuide.HoldsRoundPresentation(modeId);

    bool ICaorenCupFirstRoundGuide.Acknowledge(ulong steamId, long sequence)
    {
        if (!_firstRoundGuide.Acknowledge(steamId, sequence, Server.CurrentTime)) return false;
        UpdateFirstRoundGuide();
        return true;
    }

    private void RegisterFirstRoundGuide()
    {
        RegisterEventHandler<EventRoundStart>((_, _) =>
        {
            UpdateFirstRoundGuide();
            return HookResult.Continue;
        });
        RegisterEventHandler<EventRoundFreezeEnd>((_, _) =>
        {
            _firstRoundGuide.End();
            return HookResult.Continue;
        });
        RegisterListener<Listeners.OnMapEnd>(() => _firstRoundGuide.End());
        RegisterListener<Listeners.OnTick>(() =>
        {
            if (Server.CurrentTime < _nextGuideCheck) return;
            _nextGuideCheck = Server.CurrentTime + .1f;
            UpdateFirstRoundGuide();
        });
        RegisterListener<Listeners.OnMapStart>(_ => _nextGuideCheck = 0);
    }

    private FirstRoundGuideMatch? ReadFirstRoundGuideMatch()
    {
        if (CaorenCupMatchAdministration.Hosted is { } hosted) return hosted.LiveFirstRound;
        return GameModes.State is { Lifecycle: GameModeLifecycleState.Live, MatchId: { } matchId, ModeId: { } modeId }
            && modeId is not ("deathmatch" or "warmup") ? new(matchId, modeId) : null;
    }

    private void UpdateFirstRoundGuide()
    {
        var match = ReadFirstRoundGuideMatch();
        if (match is null || !CaorenCupFirstRoundGuideAccess.SupportsMode(match.ModeId))
        {
            _firstRoundGuide.End();
            return;
        }
        if (!_firstRoundGuide.IsOpen && _firstRoundGuide.HasOpened(match.MatchId)) return;
        var proxy = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules").FirstOrDefault();
        if (proxy?.GameRules is not { WarmupPeriod: false, FreezePeriod: true, TotalRoundsPlayed: 0 } rules)
        {
            _firstRoundGuide.End();
            return;
        }
        if (rules.MatchWaitingForResume || rules.CTTimeOutActive || rules.TerroristTimeOutActive || rules.TechnicalTimeOut) return;

        var now = Server.CurrentTime;
        var begin = _firstRoundGuide.Begin(match, now);
        var participants = Utilities.GetPlayers()
            .Where(player => player.IsValid && !player.IsBot && !player.IsHLTV && player.SteamID != 0
                && player.Connected == PlayerConnectedState.Connected
                && player.Team is CsTeam.CounterTerrorist or CsTeam.Terrorist)
            .Select(player => player.SteamID).ToArray();
        var deadline = begin ?? _firstRoundGuide.Update(now, participants, match.ParticipantRoster);
        if (deadline is not { } value) return;
        // This changes the current freeze only; the mode's configured freeze time stays in force for later rounds.
        rules.RoundStartTime = value;
        Utilities.SetStateChanged(proxy, "CCSGameRulesProxy", "m_pGameRules");
    }
}
