using System.Globalization;
using System.Runtime.InteropServices;
using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API.Modules.Memory.DynamicFunctions;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;

namespace CaorenCup.Gamemodes.Random;

public static class RandomBatchCombatRules
{
    public static bool IsSniper(string? weapon) => weapon is
        "awp" or "ssg08" or "g3sg1" or "scar20" or "weapon_awp" or "weapon_ssg08" or "weapon_g3sg1" or "weapon_scar20";

    public static bool IsManualHighExplosive(string weapon, bool generated) => !generated &&
        weapon is "hegrenade_projectile" or "hegrenade" or "weapon_hegrenade";

    public static bool CanRoot(string weapon, bool generated, int actualHealthLost) =>
        actualHealthLost > 40 && IsManualHighExplosive(weapon, generated);

    public static float Damage(float baseline, float percentage) =>
        Math.Max(0, RandomAttributes.ApplyBaseModifiers(baseline, 0, percentage));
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
        if (!IsRunning || !_match.RoundOpen) return HookResult.Continue;
        var native = hook.GetReturn<AcquireResult>();
        if (native is not (AcquireResult.Allowed or AcquireResult.ReachedGrenadeTypeLimit or AcquireResult.ReachedGrenadeTotalLimit))
            return HookResult.Continue;
        var services = hook.GetParam<CCSPlayer_ItemServices>(0);
        if (services.Pawn.Value?.As<CCSPlayerPawn>() is not { IsValid: true } pawn ||
            Controller(pawn) is not { } player || !Participant(player) || !player.PawnIsAlive)
            return HookResult.Continue;

        if (!GrenadeDefinitions.TryGetValue(hook.GetParam<CEconItemView>(1).ItemDefinitionIndex, out var weapon))
            return HookResult.Continue;
        var id = Id(player);
        if (_match.Level(id, RandomCatalog.GrenadeReserve) == 0 && _match.Level(id, RandomCatalog.Nuke) == 0)
            return HookResult.Continue;
        var capacity = GrenadeCapacity(player, weapon);
        var current = CaorenCupGrenadeSupply.CarryCounts(pawn, weapon);
        var allowed = current.Total >= capacity.Total ? AcquireResult.ReachedGrenadeTotalLimit
            : current.PerType >= capacity.PerType ? AcquireResult.ReachedGrenadeTypeLimit
            : AcquireResult.Allowed;
        if (allowed == native) return HookResult.Continue;
        hook.SetReturn(allowed);
        return HookResult.Handled;
    }

    private HookResult OnBuyExpandedGrenade(CCSPlayerController? player, CommandInfo command)
    {
        if (player is null || command.ArgCount != 2) return HookResult.Continue;
        var argument = command.GetArg(1).ToLowerInvariant();
        var weapon = argument.StartsWith("weapon_", StringComparison.Ordinal) ? argument : "weapon_" + argument;
        return TryBuyExpandedGrenade(player, weapon) ? HookResult.Handled : HookResult.Continue;
    }

    private bool TryBuyExpandedGrenade(CCSPlayerController player, string weapon)
    {
        if (!BuyWindow(player) || player.PlayerPawn.Value is not { IsValid: true } pawn ||
            player.InGameMoneyServices is not { } money || !CaorenCupGrenadeSupply.Types.Contains(weapon)) return false;
        if (weapon == "weapon_molotov" && player.TeamNum != 2 || weapon == "weapon_incgrenade" && player.TeamNum != 3)
            return false;
        var anywhere = ConVar.Find("mp_buy_anywhere")?.GetPrimitiveValue<int>() ?? 0;
        if (!pawn.InBuyZone && anywhere != 1 && !(anywhere == 2 && player.TeamNum == 2) && !(anywhere == 3 && player.TeamNum == 3))
            return false;
        if (ConVar.Find("mp_buy_allow_grenades")?.GetPrimitiveValue<bool>() == false ||
            (ConVar.Find("sv_buy_status_override")?.GetPrimitiveValue<int>() ?? 0) != 0) return false;

        var current = CaorenCupGrenadeSupply.CarryCounts(pawn, weapon);
        var stock = CaorenCupGrenadeSupply.CarryLimits(weapon);
        var capacity = GrenadeCapacity(player, weapon);
        if (current.Total >= capacity.Total || current.PerType >= capacity.PerType ||
            current.Total < stock.Total && current.PerType < stock.PerType) return false;

        // Keep normal purchases native. Only complete a purchase blocked by the stock carry cap.
        var price = GrenadePrice(pawn, weapon);
        if (price <= 0 || money.Account < price || !TryGiveRandomGrenade(player, weapon)) return false;
        money.Account -= price;
        Utilities.SetStateChanged(player, "CCSPlayerController", "m_pInGameMoneyServices");
        return true;
    }

    private static int GrenadePrice(CCSPlayerPawn pawn, string weapon)
    {
        if (pawn.WeaponServices is { } services)
        {
            foreach (var handle in services.MyWeapons)
            {
                if (handle.Value is { IsValid: true } item && item.DesignerName == weapon &&
                    item.As<CCSWeaponBase>().VData is { Handle: not 0, Price: > 0 } data)
                    return data.Price;
            }
        }
        var definition = GrenadeDefinitions.Single(entry => entry.Value == weapon).Key;
        // CS2 looks up an unowned item by its decimal item-definition key in the weapon VData namespace.
        var lookup = VirtualFunctions.GetCSWeaponDataFromKey(1, definition.ToString(CultureInfo.InvariantCulture));
        return lookup is { Handle: not 0 } ? lookup.Price : 0;
    }

    private void SpawnFireFeast(CCSPlayerController owner, string weapon)
    {
        if (owner.PlayerPawn.Value is not { IsValid: true } pawn) return;
        var itemIndex = weapon == "weapon_incgrenade" ? 48 : 46;
        var down = new Vector(0, 0, -250);
        var angles = new QAngle(0, 0, 0);
        var spin = new Vector(0, 0, 0);
        try
        {
            foreach (var enemy in Utilities.GetPlayers().Where(p => Participant(p) && p.PawnIsAlive && Enemy(owner, p)))
            {
                if (enemy.PlayerPawn.Value?.AbsOrigin is not { } feet) continue;
                var start = new Vector(feet.X, feet.Y, feet.Z + 8);
                var fire = MolotovFactory.Value.Invoke(start.Handle, angles.Handle, down.Handle, spin.Handle, pawn.Handle, itemIndex);
                if (fire is { IsValid: true }) MarkProjectile(fire, owner, RandomCatalog.FireFeast);
            }
        }
        catch (Exception error)
        {
            Logger.LogError(error, "火焰盛宴生成投掷物失败");
        }
    }

    private void RootEnemy(CCSPlayerPawn pawn)
    {
        var raw = pawn.EntityHandle.Raw;
        var until = Server.CurrentTime + 0.5;
        if (_rootedPawns.TryGetValue(raw, out var existing))
        {
            _rootedPawns[raw] = existing with { Until = until };
            return;
        }
        if (pawn.MoveType == MoveType_t.MOVETYPE_NONE) return;
        _rootedPawns.Add(raw, new(new(raw), pawn.MoveType, pawn.ActualMoveType, until));
        SetMoveType(pawn, MoveType_t.MOVETYPE_NONE, MoveType_t.MOVETYPE_NONE);
    }

    private static void SetMoveType(CCSPlayerPawn pawn, MoveType_t move, MoveType_t actual)
    {
        pawn.MoveType = move;
        pawn.ActualMoveType = actual;
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_MoveType");
    }

    private void ReleaseRoots(bool all = false)
    {
        if (_rootedPawns.Count == 0) return;
        var now = Server.CurrentTime;
        foreach (var (raw, root) in _rootedPawns.Where(pair => all || pair.Value.Until <= now).ToArray())
        {
            _rootedPawns.Remove(raw);
            if (root.Pawn.Value is { IsValid: true, MoveType: MoveType_t.MOVETYPE_NONE } pawn && pawn.Health > 0)
                SetMoveType(pawn, root.MoveType, root.ActualMoveType);
        }
    }
}
