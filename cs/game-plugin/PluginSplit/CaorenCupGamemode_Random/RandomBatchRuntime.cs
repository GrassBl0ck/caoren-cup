using System.Runtime.InteropServices;
using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API.Modules.Memory.DynamicFunctions;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;

namespace CaorenCup.Gamemodes.Random;

public enum RandomDamageSourceKind { Enemy, Environment, Teammate, Self }

public static class RandomBatchCombatRules
{
    public static RandomDamageSourceKind ClassifyDamageSource(int? attackerTeam, int victimTeam, bool samePlayer,
        bool environmentalCause)
    {
        if (environmentalCause || attackerTeam is not (2 or 3)) return RandomDamageSourceKind.Environment;
        if (samePlayer) return RandomDamageSourceKind.Self;
        return attackerTeam == victimTeam ? RandomDamageSourceKind.Teammate : RandomDamageSourceKind.Enemy;
    }

    public static bool CountsAsOutgoing(RandomDamageSourceKind source) => source == RandomDamageSourceKind.Enemy;

    public static bool CountsAsIncoming(RandomDamageSourceKind source) =>
        source is RandomDamageSourceKind.Enemy or RandomDamageSourceKind.Environment;

    public static bool IsSniper(string? weapon) => weapon is
        "awp" or "ssg08" or "g3sg1" or "scar20" or "weapon_awp" or "weapon_ssg08" or "weapon_g3sg1" or "weapon_scar20";

    public static bool IsManualHighExplosive(string weapon, bool generated) => !generated &&
        weapon is "hegrenade_projectile" or "hegrenade" or "weapon_hegrenade";

    internal static bool ReceivesHeBuffs(string weapon, bool generated, string? source) =>
        IsManualHighExplosive(weapon, generated && source != ReferenceBuffs.GrenadeSplit);

    internal static bool ReceivesNuke(string weapon, bool generated, string? sourceCard) =>
        ReceivesHeBuffs(weapon, generated && sourceCard != "kill_he", sourceCard);

    public static bool CanRoot(string weapon, bool generated, int actualHealthLost, string? source = null) =>
        actualHealthLost > 40 && ReceivesHeBuffs(weapon, generated, source);

    public static float Damage(float baseline, float percentage) =>
        Math.Max(0, RandomAttributes.ApplyBaseModifiers(baseline, 0, percentage));

    public static int ResolveHealthLoss(int nativeLoss, int nativeBefore, int before, int after, bool suppressed)
    {
        if (suppressed) return 0;
        if (nativeLoss > 0 && nativeBefore > 0) return Math.Min(nativeBefore, nativeLoss);
        return Math.Max(0, before - Math.Max(0, after));
    }

    public static bool ConfirmDeathSave(int before, int after, float effectiveDamage, bool suppressed) =>
        !suppressed && before > 0 && after == 1 && float.IsFinite(effectiveDamage) && effectiveDamage >= before;
}

public sealed partial class CaorenCupRandomPlugin
{
    private static bool IsSniper(string? weapon) => RandomBatchCombatRules.IsSniper(weapon);

    // Native factory ABI, as in the existing HE and smoke factory integration.
    // Reference: ed0ard/CS2-Bot-NadeSystem, CMolotovProjectile::Create.
    private static readonly Lazy<MemoryFunctionWithReturn<nint, nint, nint, nint, nint, int, CMolotovProjectile>> MolotovFactory = new(() => new(
        RuntimeInformation.IsOSPlatform(OSPlatform.Linux)
            ? "55 48 8D 05 ? ? ? ? 48 89 E5 41 57 41 56 41 55 41 54 49 89 FC 53 48 81 EC ? ? ? ? 4C 8D 35"
            : "48 8B C4 48 89 58 ? 48 89 70 ? 48 89 78 ? 4C 89 40 ? 55 41 54 41 55 41 56 41 57 48 8D 6C 24"));

    private sealed record RootedPawn(CHandle<CCSPlayerPawn> Pawn, MoveType_t MoveType, MoveType_t ActualMoveType, double Until);
    private static readonly IReadOnlyDictionary<ushort, string> GrenadeDefinitions = new Dictionary<ushort, string>
    {
        [43] = "weapon_flashbang",
        [44] = "weapon_hegrenade",
        [45] = "weapon_smokegrenade",
        [46] = "weapon_molotov",
        [47] = "weapon_decoy",
        [48] = "weapon_incgrenade"
    };
    private readonly Dictionary<uint, RootedPawn> _rootedPawns = new();
    private bool _grenadeAcquireHooked;

    private void RegisterGrenadeCapacity()
    {
        try
        {
            VirtualFunctions.CCSPlayer_ItemServices_CanAcquireFunc.Hook(OnRandomGrenadeAcquire, HookMode.Post);
            _grenadeAcquireHooked = true;
        }
        catch (Exception error)
        {
            Logger.LogError(error, "随机乱斗投掷物容量接口未加载");
        }
    }

    private void UnregisterGrenadeCapacity()
    {
        if (!_grenadeAcquireHooked) return;
        VirtualFunctions.CCSPlayer_ItemServices_CanAcquireFunc.Unhook(OnRandomGrenadeAcquire, HookMode.Post);
        _grenadeAcquireHooked = false;
    }

    private HookResult OnRandomGrenadeAcquire(DynamicHook hook)
    {
        var liveRound = IsRunning && _match.RoundOpen;
        if (!liveRound && CaorenCupCoreAccess.TryGet()?.GameModes.State is not
            { ModeId: "random", Lifecycle: GameModeLifecycleState.Warmup or GameModeLifecycleState.Live })
            return HookResult.Continue;
        var native = hook.GetReturn<AcquireResult>();
        if (!RandomGrenadeCapacity.IsStockLimitOrAllowed(native)) return HookResult.Continue;
        var item = hook.GetParam<CEconItemView>(1);
        if (item.Handle == 0 || !GrenadeDefinitions.TryGetValue(item.ItemDefinitionIndex, out var weapon))
            return HookResult.Continue;
        var services = hook.GetParam<CCSPlayer_ItemServices>(0);
        if (services.Pawn.Value?.As<CCSPlayerPawn>() is not { IsValid: true } pawn ||
            Controller(pawn) is not { } player || !Participant(player) || !player.PawnIsAlive)
            return HookResult.Continue;

        var capacity = liveRound ? AcquisitionLimits(player, weapon) : RandomGrenadeCapacity.Get(weapon, 0, 0);
        var current = CaorenCupGrenadeSupply.CarryCounts(pawn, weapon);
        var allowed = RandomGrenadeCapacity.ResolveAcquisition(native, current, capacity,
            liveRound ? hook.GetParam<AcquireMethod>(2) : null);
        if (allowed == native) return HookResult.Continue;
        hook.SetReturn(allowed);
        return HookResult.Handled;
    }

    private void SpawnFireFeast(CCSPlayerController owner, string weapon)
    {
        if (owner.PlayerPawn.Value is not { IsValid: true } pawn) return;
        var round = _match.RoundId;
        var id = Id(owner);
        if (!_match.TryReserve(id, RandomCatalog.FireFeast, 2, 12, Server.CurrentTime, out var use)) return;
        _match.Complete(use, () =>
        {
            var targets = Utilities.GetPlayers().Where(p => Participant(p) && p.PawnIsAlive && Enemy(owner, p))
                .Select(p => p.PlayerPawn.Value?.AbsOrigin).OfType<Vector>()
                .Select(feet => new Vector(feet.X, feet.Y, feet.Z + 8)).ToArray();
            if (targets.Length == 0) return false;
            var source = new CHandle<CCSPlayerPawn>(pawn.EntityHandle.Raw);
            var generation = _match.Usage(id, RandomCatalog.FireFeast).Generation;
            foreach (var center in targets) WarnArea(center, 50, 1, System.Drawing.Color.Orange);
            AddTimer(1, () =>
            {
                if (_match.RoundId != round || !Participant(owner) || owner.PlayerPawn.Raw != source.Raw ||
                    source.Value is not { IsValid: true } thrower ||
                    !_match.StillOwnsRefund(id, RandomCatalog.FireFeast, generation)) return;
                foreach (var center in targets)
                    CreateReferenceFork(owner, thrower, center, new(0, 0, -250), weapon, 0, RandomCatalog.FireFeast);
            }, CounterStrikeSharp.API.Modules.Timers.TimerFlags.STOP_ON_MAPCHANGE);
            return true;
        }, Server.CurrentTime);
    }

    private readonly Dictionary<uint, float> _nextRoot = [];

    private void RootEnemy(CCSPlayerPawn pawn)
    {
        var raw = pawn.EntityHandle.Raw;
        if (pawn.MoveType == MoveType_t.MOVETYPE_NONE || _rootedPawns.ContainsKey(raw) ||
            !RandomOrdnance.TryRoot(_nextRoot, raw, Server.CurrentTime)) return;
        var until = Server.CurrentTime + 0.5;
        _rootedPawns.Add(raw, new(new(raw), pawn.MoveType, pawn.ActualMoveType, until));
        pawn.Teleport(null, null, new Vector(0, 0, 0));
        SetMoveType(pawn, MoveType_t.MOVETYPE_NONE, MoveType_t.MOVETYPE_NONE);
        if (Controller(pawn) is { } player)
        {
            if (Capturing && PlayingHuman(player) && _battleHits.TryGetValue(raw, out var hit) && hit.Tick == Server.TickCount)
            {
                _match.Combat(Id(player), "forcedRoot");
                _match.Combat(hit.Owner, "controls", card: RandomCatalog.RootBomb);
            }
            Status(VisualPlayer.From(player), RandomCatalog.RootBomb, "root", until, critical: true, world: true);
        }
    }

    private static void SetMoveType(CCSPlayerPawn pawn, MoveType_t move, MoveType_t actual)
    {
        pawn.MoveType = move;
        pawn.ActualMoveType = actual;
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_MoveType");
    }

    private void ReleaseRoots(bool all = false)
    {
        if (all) _nextRoot.Clear();
        if (_rootedPawns.Count == 0) return;
        var now = Server.CurrentTime;
        foreach (var (raw, root) in _rootedPawns.Where(pair => all || pair.Value.Until <= now).ToArray())
        {
            _rootedPawns.Remove(raw);
            _visuals.End(raw, RandomCatalog.RootBomb);
            if (root.Pawn.Value is { IsValid: true, MoveType: MoveType_t.MOVETYPE_NONE } pawn && pawn.Health > 0)
                SetMoveType(pawn, root.MoveType, root.ActualMoveType);
        }
    }
}
