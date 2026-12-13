using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Features;

internal enum ClassicShotKind { Heal, Regen, Immune, Resist }

internal sealed class ClassicHealthShots
{
    internal CaorenCupPlugin? Owner { get; set; }

    private sealed class Item(ClassicShotKind kind, CBasePlayerWeapon gun, bool temporary)
    {
        public readonly ClassicShotKind Kind = kind;
        public readonly bool Temporary = temporary;
        public readonly int OriginalAttackTick = gun.NextPrimaryAttackTick;
        public uint Holder;
        public bool Released;
    }
    private sealed class Dose(ClassicShotKind kind, float at, bool temporary)
    {
        public readonly ClassicShotKind Kind = kind;
        public readonly bool Temporary = temporary;
        public readonly float Start = at;
        public int Delivered;
        public float End => Start + Duration(Kind);
    }
    private readonly Dictionary<uint, Item> _items = [];
    private readonly Dictionary<uint, List<Dose>> _doses = [];
    public bool Active => _items.Count != 0 || _doses.Count != 0;

    public static bool TryKind(string arg, out ClassicShotKind kind)
    {
        kind = arg.ToLowerInvariant() switch
        {
            "heal" => ClassicShotKind.Heal, "reg" => ClassicShotKind.Regen,
            "imm" => ClassicShotKind.Immune, "res" => ClassicShotKind.Resist, _ => (ClassicShotKind)(-1)
        };
        return Enum.IsDefined(kind);
    }
    public static string Label(ClassicShotKind k) => k switch
    {
        ClassicShotKind.Heal => "治疗针", ClassicShotKind.Regen => "持续回血针",
        ClassicShotKind.Immune => "无敌针", _ => "减伤针"
    };
    internal static float Duration(ClassicShotKind k) => k switch
    {
        ClassicShotKind.Regen => 45, ClassicShotKind.Immune => 2.59f, ClassicShotKind.Resist => 20, _ => 0
    };
    internal static int RegenTotal(float elapsed) => Math.Clamp((int)MathF.Floor(elapsed * 3), 0, 135);

    public bool Give(CCSPlayerController p, ClassicShotKind kind, bool temporary = false)
    {
        if (p.PlayerPawn.Value?.WeaponServices is not { } inventory ||
            inventory.MyWeapons.Any(w => w.Value?.DesignerName == "weapon_healthshot")) return false;
        nint ptr = p.GiveNamedItem("weapon_healthshot");
        if (ptr == 0) return false;
        var gun = new CBasePlayerWeapon(ptr);
        if (!gun.IsValid || gun.DesignerName != "weapon_healthshot" || !inventory.MyWeapons.Any(w => w.Raw == gun.EntityHandle.Raw)) return false;
        var item = new Item(kind, gun, temporary);
        _items.Add(gun.EntityHandle.Raw, item);
        BlockNativeUse(gun);
        return true;
    }

    // Tagged syringes use the normal inventory and attack button, but not the engine's
    // global healthshot effects. Untagged/legacy syringes are never touched.
    private static void BlockNativeUse(CBasePlayerWeapon gun)
    {
        if (gun.NextPrimaryAttackTick == int.MaxValue) return;
        gun.NextPrimaryAttackTick = int.MaxValue;
        Utilities.SetStateChanged(gun, "CBasePlayerWeapon", "m_nNextPrimaryAttackTick");
    }

    public void Update(CCSPlayerController p, CCSPlayerPawn pawn, float now)
    {
        uint life = pawn.EntityHandle.Raw;
        if (_doses.TryGetValue(life, out var list))
        {
            foreach (var dose in list)
            {
                if (dose.Kind != ClassicShotKind.Regen) continue;
                int due = RegenTotal(now - dose.Start);
                if (due > dose.Delivered) Heal(pawn, due - dose.Delivered);
                dose.Delivered = due;
            }
            list.RemoveAll(d => now >= d.End);
            if (list.Count == 0) _doses.Remove(life);
        }
        Use(p, pawn, now, (p.Buttons & PlayerButtons.Attack) != 0, false);
    }

    internal void Use(CCSPlayerController p, CCSPlayerPawn pawn, float now, bool pressed, bool freshPress)
    {
        uint life = pawn.EntityHandle.Raw;
        if (pawn.WeaponServices?.ActiveWeapon.Value is not { IsValid: true } gun ||
            !_items.TryGetValue(gun.EntityHandle.Raw, out var item)) return;
        BlockNativeUse(gun);
        if (item.Holder != life)
        {
            item.Holder = life;
            item.Released = !pressed;
        }
        if (!pressed) { item.Released = true; return; }
        if (!item.Released && !freshPress) return;
        _items.Remove(gun.EntityHandle.Raw);
        pawn.RemovePlayerItem(gun);
        if (gun.IsValid) gun.Remove();
        if (item.Kind is ClassicShotKind.Heal or ClassicShotKind.Resist)
            Heal(pawn, item.Kind == ClassicShotKind.Heal ? 100 : 25);
        if (Duration(item.Kind) > 0)
        {
            if (!_doses.TryGetValue(life, out var effects)) _doses[life] = effects = [];
            var dose = new Dose(item.Kind, now, item.Temporary);
            effects.Add(dose);
            if (item.Temporary && Owner?.Visuals is { } visuals)
            {
                var state = item.Kind switch
                {
                    ClassicShotKind.Immune => "shield",
                    ClassicShotKind.Resist => "resist",
                    _ => "regen"
                };
                visuals.Start("shot", p, state, dose.End, world: item.Kind == ClassicShotKind.Immune);
            }
            if (item.Temporary && item.Kind == ClassicShotKind.Immune && !p.IsBot)
                CaorenCup.Contracts.CaorenCupChat.Reply(p, $"无敌针已生效：{Duration(item.Kind):0.00} 秒，不回血。");
        }
    }

    private static void Heal(CCSPlayerPawn p, int amount)
    {
        if (amount <= 0 || p.Health <= 0 || p.Health >= p.MaxHealth) return;
        p.Health += Math.Min(amount, p.MaxHealth - p.Health);
        Utilities.SetStateChanged(p, "CBaseEntity", "m_iHealth");
    }

    public float Protection(uint life, float now, bool temporaryOnly = false)
    {
        if (!_doses.TryGetValue(life, out var doses)) return 1;
        float scale = 1;
        foreach (var d in doses)
        {
            if (now >= d.End || temporaryOnly && !d.Temporary) continue;
            if (d.Kind == ClassicShotKind.Immune) return 0;
            if (d.Kind == ClassicShotKind.Resist) scale *= .8f;
        }
        return scale;
    }

    public void Prune(float now)
    {
        foreach (uint id in _items.Keys.ToArray())
            if (new CHandle<CBasePlayerWeapon>(id).Value is not { IsValid: true }) _items.Remove(id);
        foreach (uint id in _doses.Keys.ToArray())
            if (new CHandle<CCSPlayerPawn>(id).Value is not { IsValid: true, Health: > 0 }) _doses.Remove(id);
    }
    public void EndLife(uint life) => _doses.Remove(life);

    // Only marked items issued by this runtime are removed, including ones now on the ground.
    public void Reclaim()
    {
        foreach (var (id, item) in _items.ToArray())
        {
            if (!item.Temporary) continue;
            _items.Remove(id);
            if (new CHandle<CBasePlayerWeapon>(id).Value is not { IsValid: true } gun) continue;
            if (gun.OwnerEntity.Value is { IsValid: true, DesignerName: "player" } owner)
                owner.As<CCSPlayerPawn>().RemovePlayerItem(gun);
            if (gun.IsValid) gun.Remove();
        }
        ClearDoses(temporary: true);
    }

    public void Clear()
    {
        foreach (var (id, item) in _items.ToArray())
        {
            if (item.Temporary) continue;
            _items.Remove(id);
            if (new CHandle<CBasePlayerWeapon>(id).Value is { IsValid: true } gun && gun.NextPrimaryAttackTick == int.MaxValue)
            {
                gun.NextPrimaryAttackTick = item.OriginalAttackTick;
                Utilities.SetStateChanged(gun, "CBasePlayerWeapon", "m_nNextPrimaryAttackTick");
            }
        }
        ClearDoses(temporary: false);
    }

    private void ClearDoses(bool temporary)
    {
        foreach (var (life, doses) in _doses.ToArray())
        {
            doses.RemoveAll(dose => dose.Temporary == temporary);
            if (doses.Count == 0) _doses.Remove(life);
        }
    }
}
