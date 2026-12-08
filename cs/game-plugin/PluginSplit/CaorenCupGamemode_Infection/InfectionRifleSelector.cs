using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Gamemodes.Infection;

internal sealed class InfectionRifleSelector
{
    internal const string Asset = "maps/scripts/caoren_infection_select_rifle.vjs";
    private const string Input = "CaorenInfectionSelectRifle";
    private uint? _script;
    private bool _creating, _busy;

    internal static bool HasAsset() => File.Exists(Path.Combine(Server.GameDirectory, "csgo", Asset + "_c"));
    internal void ForgetMap() { _script = null; _creating = false; } // Never resolve an old raw here.

    internal bool TrySelect(uint pawn, uint rifle, uint previous, Func<bool> allowed)
    {
        if (_busy || !allowed() || rifle == previous) return false;
        _busy = true;
        try
        {
            if (Receiver(allowed) is not { } receiver || !allowed() ||
                Read(pawn, rifle) is not { } before || before.Active != previous) return false;
            receiver.AcceptInput("RunScriptInput", activator: before.Rifle, caller: before.Pawn, value: Input);
            return allowed() && Read(pawn, rifle) is { } after && after.Active == rifle &&
                before.Items.SequenceEqual(after.Items) && before.Pool.SequenceEqual(after.Pool);
        }
        finally { _busy = false; }
    }

    private CBaseEntity? Receiver(Func<bool> allowed)
    {
        if (_script is uint raw && new CHandle<CBaseEntity>(raw).Value is
            { IsValid: true, DesignerName: "point_script" } entity && entity.EntityHandle.Raw == raw) return entity;
        if (_creating || !HasAsset()) return null;
        _creating = true; // No respawn/retry in this epoch if allocation/spawn failed.
        var script = Utilities.CreateEntityByName<CBaseEntity>("point_script");
        if (script is not { IsValid: true } || !allowed()) return null;
        using var keys = new CEntityKeyValues();
        keys.SetString("cs_script", Asset); // No targetname; not a map I/O name or player command.
        script.DispatchSpawn(keys);
        if (!allowed() || !script.IsValid) return null;
        _script = script.EntityHandle.Raw;
        return script;
    }

    private readonly record struct Item(uint Raw, uint Owner, int Clip1, int Clip2, int Reserve1, int Reserve2);
    private sealed record Frame(CCSPlayerPawn Pawn, CCSWeaponBase Rifle, uint Active, Item[] Items, ushort[] Pool);

    private static Frame? Read(uint pawn, uint rifle)
    {
        if (new CHandle<CCSPlayerPawn>(pawn).Value is not
            { IsValid: true, LifeState: (byte)LifeState_t.LIFE_ALIVE, Health: > 0, TeamNum: (byte)CsTeam.CounterTerrorist } p ||
            p.EntityHandle.Raw != pawn || p.WeaponServices is not { PreventWeaponPickup: false } ws) return null;
        uint active = ws.ActiveWeapon.Raw;
        var items = new List<Item>();
        CCSWeaponBase? target = null;
        int primaries = 0;
        foreach (var h in ws.MyWeapons)
        {
            if (h.Value is not { IsValid: true } e || e.EntityHandle.Raw != h.Raw) return null;
            var w = e.As<CCSWeaponBase>();
            if (w.VData?.GearSlot == gear_slot_t.GEAR_SLOT_RIFLE) primaries++;
            items.Add(new(h.Raw, w.OwnerEntity.Raw, w.Clip1, w.Clip2, w.ReserveAmmo[0], w.ReserveAmmo[1]));
            if (h.Raw == rifle && w.VData?.GearSlot == gear_slot_t.GEAR_SLOT_RIFLE &&
                w.OwnerEntity.Value is { IsValid: true } owner && owner.EntityHandle.Raw == pawn) target = w;
        }
        return primaries == 1 && target is not null && items.Count(i => i.Raw == active && i.Owner == pawn) == 1 &&
            items.Select(i => i.Raw).Distinct().Count() == items.Count
            ? new(p, target, active, items.OrderBy(i => i.Raw).ToArray(), ws.Ammo.ToArray()) : null;
    }
}
