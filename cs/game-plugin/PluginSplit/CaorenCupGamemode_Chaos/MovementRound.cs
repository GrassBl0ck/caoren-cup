using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Events;
using CounterStrikeSharp.API.Modules.Utils;
using Vec = System.Numerics.Vector3;
using static CaorenCup.Gamemodes.Chaos.BladeScene;

namespace CaorenCup.Gamemodes.Chaos;

internal sealed class NinjaCharge
{
    private double? _ground;
    private double _nextBounce, _nextSlash;
    public int Level { get; private set; }
    public void Ground(double now, bool grounded)
    {
        if (!grounded) { _ground = null; return; }
        _ground ??= now;
        if (now - _ground > 3) Level = 0;
    }

    public Vec? Bounce(Vec incoming, Vec normal, double now)
    {
        if (now < _nextBounce || Math.Abs(normal.Z) > .25f || normal.LengthSquared() < .5f ||
            Vec.Dot(incoming, normal) >= -1) return null;
        _nextBounce = now + .15;
        Level = Math.Min(3, Level + 1);
        var reflected = Vec.Reflect(incoming, Vec.Normalize(normal));
        return Vec.Normalize(reflected) * Math.Min(800, reflected.Length() * 1.2f);
    }

    public (int Charge, int Damage)? Release(double now)
    {
        if (now < _nextSlash) return null;
        var charge = Level;
        Level = 0;
        _nextSlash = now + .8;
        return (charge, charge switch { 0 => 25, 1 => 45, 2 => 70, _ => 100 });
    }
}

internal sealed partial class MovementRound(int game, ChaosContext context) : ChaosRoundModule
{
    private sealed class Life(CCSPlayerPawn pawn)
    {
        internal readonly uint Raw = pawn.EntityHandle.Raw;
        internal readonly int Health = pawn.MaxHealth;
        internal readonly int Armor = pawn.ArmorValue;
        internal readonly bool Helmet = pawn.ItemServices?.As<CCSPlayer_ItemServices>().HasHelmet == true;
        internal readonly float Speed = pawn.VelocityModifier;
        internal readonly float Size = pawn.CBodyComponent!.SceneNode!.GetSkeletonInstance().Scale;
        internal readonly float Eye = pawn.ViewOffset.Z;
        internal readonly NinjaCharge Charge = new();
        internal float? Scale;
        internal double? DuckStarted;
        internal double JumpReady, PullReady;
        internal bool FreeFall;
        internal int ContactTick = -1;
        internal int Shape = -1;
        internal float AppliedSpeed;
    }
    private readonly Dictionary<uint, Life> _lives = [];
    private readonly List<(uint Raw, int Tick, bool Heavy)> _swings = [];
    private readonly HashSet<uint> _equipped = [];
    private readonly List<uint> _pistols = [];
    private Action? _head;
    private int _initialShape = Random.Shared.Next(2);
    private int _heartbeat = -1;
    private bool _disposed;

    internal override void Prepare()
    {
        if (game == 18) _head = context.Feature("head", new Dictionary<string, decimal> { ["scale"] = 2 });
        if (game == 32) context.Set("sv_autobunnyhopping", 1);
        if (game is 32 or 39) context.Set("sv_falldamage_scale", 0);
        if (game == 26)
        {
            context.Set("mp_friendlyfire", 1);
            context.Set("ff_damage_reduction_bullets", 1);
        }
    }

    private static bool Alive(CCSPlayerController p) =>
        p is { IsValid: true, PawnIsAlive: true, TeamNum: 2 or 3 } && p.PlayerPawn.Value is { IsValid: true, Health: > 0 };
    private static bool Knife(string? name) => name != null &&
        (name.Contains("knife", StringComparison.Ordinal) || name.Contains("bayonet", StringComparison.Ordinal));

    private Life State(CCSPlayerPawn pawn)
    {
        var raw = pawn.EntityHandle.Raw;
        if (!_lives.TryGetValue(raw, out var state)) _lives[raw] = state = new(pawn);
        return state;
    }

    internal override bool Ban(CCSPlayerController player, ushort def) => game switch
    {
        18 => def is 44 or 46 or 48,
        26 => def is not (36 or 42 or 49 or 59) && def < 500,
        _ => false
    };

    internal override CaorenCupPlayerEffects? Effects(CCSPlayerController player) => game switch
    {
        26 => new("", 0, SwitchSpeedPercent: 200),
        39 => new("", 0, ExtraJumps: 1),
        _ => null
    };

    private static void Health(CCSPlayerPawn pawn, int max, int current)
    {
        pawn.MaxHealth = max;
        pawn.Health = Math.Clamp(current, 1, max);
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iMaxHealth");
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
    }

    private void Equip(CCSPlayerController player, CCSPlayerPawn pawn)
    {
        if (!_equipped.Add(pawn.EntityHandle.Raw)) return;
        if (game is 18 or 26 or 39) Health(pawn, 100, 100);
        if (game is 26 or 39)
        {
            pawn.ArmorValue = game == 26 ? 0 : 100;
            if (pawn.ItemServices?.As<CCSPlayer_ItemServices>() is { } items) items.HasHelmet = game == 39;
            Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_ArmorValue");
            Utilities.SetStateChanged(pawn, "CBasePlayerPawn", "m_pItemServices");
        }
        if (game == 18 && pawn.WeaponServices is { } inventory)
        {
            foreach (var handle in inventory.MyWeapons.ToArray())
                if (handle.Value is { IsValid: true, DesignerName: "weapon_hegrenade" or "weapon_molotov" or "weapon_incgrenade" } weapon)
                    context.Inventory.RetireWeapon(weapon.EntityHandle.Raw, pawn.EntityHandle.Raw);
        }
        if (game != 26) return;
        // Preserve the native bomb and defuse equipment.
        bool knife = false, pistol = false;
        if (pawn.WeaponServices is { } weapons)
            foreach (var handle in weapons.MyWeapons.ToArray())
            {
                if (handle.Value is not { IsValid: true } gun || gun.DesignerName == "weapon_c4") continue;
                if (Knife(gun.DesignerName)) knife = true;
                else if (gun.DesignerName == "weapon_p250") pistol = true;
                else context.Inventory.RetireWeapon(gun.EntityHandle.Raw, pawn.EntityHandle.Raw);
            }
        if (!knife) player.GiveNamedItem("weapon_knife");
        if (!pistol && player.GiveNamedItem<CCSWeaponBase>("weapon_p250") is { IsValid: true } loan)
            _pistols.Add(loan.EntityHandle.Raw);
    }

    internal override void Event(GameEvent ev)
    {
        if (ev is EventRoundStart)
        {
            foreach (var player in Utilities.GetPlayers().Where(Alive))
            {
                var pawn = player.PlayerPawn.Value!;
                State(pawn);
                Equip(player, pawn);
            }
        }
        if (ev is EventPlayerDeath { Userid: { IsValid: true } dead })
        {
            Restore(dead.PlayerPawn.Raw);
            return;
        }
        if (!context.Playing) return;
        if (game == 30 && ev is EventPlayerFootstep { Userid: { } walker } &&
            _lives.GetValueOrDefault(walker.PlayerPawn.Raw)?.Shape == 1)
            walker.EmitSound("Heavy.Step");
        if (game is 26 or 32 && ev is EventWeaponFire fire && Knife(fire.Weapon) &&
            fire.Userid is { } owner && Alive(owner))
        {
            _swings.Add((owner.PlayerPawn.Raw, Server.TickCount, (owner.Buttons & PlayerButtons.Attack2) != 0));
        }
        if (game == 18 && ev is EventPlayerJump jump && jump.Userid is { } p && Alive(p))
        {
            var pawn = p.PlayerPawn.Value!;
            var life = State(pawn);
            if (life.DuckStarted is not { } start || context.Time - start < .8 || context.Time < life.JumpReady ||
                (p.Buttons & PlayerButtons.Duck) == 0) return;
            life.JumpReady = context.Time + 4;
            life.DuckStarted = null;
            life.FreeFall = true;
            pawn.AbsVelocity.Z = 480;
        }
    }

    internal override void Damage(CCSPlayerPawn pawn, CTakeDamageInfo info)
    {
        if (!context.Playing || context.Scripted) return;
        if (game == 18 && (info.BitsDamageType & DamageTypes_t.DMG_FALL) != 0 && State(pawn).FreeFall)
        {
            info.Damage = 0;
            return;
        }
        if (info.Attacker.Value is not { IsValid: true, DesignerName: "player" } source ||
            source.As<CCSPlayerPawn>().Controller.Value?.As<CCSPlayerController>() is not { IsValid: true } attacker ||
            pawn.Controller.Value?.As<CCSPlayerController>() is not { IsValid: true } victim || attacker.Slot == victim.Slot) return;
        var weapon = source.As<CCSPlayerPawn>().WeaponServices?.ActiveWeapon.Value?.DesignerName;
        bool bullet = (info.BitsDamageType & DamageTypes_t.DMG_BULLET) != 0;
        if (game == 18 && (bullet || (info.BitsDamageType & (DamageTypes_t.DMG_SLASH | DamageTypes_t.DMG_CLUB)) != 0))
        {
            int group = info.HitGroupId > 0 ? (int)info.HitGroupId : (int)info.GetHitGroup();
            info.Damage = group is 6 or 7 ? info.Damage * 1.5f : 0;
        }
        if (game == 30 && bullet)
            info.Damage *= State(source.As<CCSPlayerPawn>()).Shape == 1 ? 1.5f : .7f;
        if (game is not (26 or 32)) return;
        if (Knife(weapon) && (info.BitsDamageType & (DamageTypes_t.DMG_SLASH | DamageTypes_t.DMG_CLUB)) != 0)
            State(source.As<CCSPlayerPawn>()).ContactTick = Server.TickCount;
        if (game != 26) return;
        if (bullet && weapon == "weapon_p250")
        {
            info.Damage = attacker.TeamNum == victim.TeamNum ? 0 : 5;
            info.DamageFlags |= TakeDamageFlags_t.DFLAG_IGNORE_ARMOR;
            Pull(source.As<CCSPlayerPawn>(), pawn, State(pawn));
        }
        else if (attacker.TeamNum == victim.TeamNum) info.Damage = 0;
    }

    private void Pull(CCSPlayerPawn source, CCSPlayerPawn target, Life state)
    {
        if (context.Time < state.PullReady || source.AbsOrigin == null || target.AbsOrigin == null) return;
        var at = Point(target.AbsOrigin);
        var delta = Point(source.AbsOrigin) - at;
        var length = delta.Length();
        if (length <= 36) return;
        var end = at + Vec.Normalize(delta) * Math.Min(600, length - 36);
        var trace = Trace.TraceHullShape(Native(at + Vec.UnitZ), Native(end + Vec.UnitZ),
            target.Collision.Mins, target.Collision.Maxs, target);
        if (trace.IsAllSolid || trace.Fraction < .01f) return;
        var destination = Vec.Lerp(at, end, Math.Max(0, trace.Fraction - .01f));
        context.Projectiles.Stroke(at + Vec.UnitZ * 32, destination + Vec.UnitZ * 32,
            System.Drawing.Color.Cyan, 2, .16);
        target.Teleport(Native(destination), null, new Vector());
        state.PullReady = context.Time + 1.5;
        if (Vec.DistanceSquared(destination, at) > 0 &&
            context.Evidence.Row(source.Controller.Value?.As<CCSPlayerController>()) is { } puller &&
            context.Evidence.Row(target.Controller.Value?.As<CCSPlayerController>()) is { } pulled)
            context.Evidence.Pulled(puller, pulled);
    }

    internal override void Tick()
    {
        if (_disposed || !context.Playing) return;
        var players = Utilities.GetPlayers().Where(Alive).ToArray();
        double now = context.Time;
        if (game == 31) { Hunt(players, now); return; }
        if (game == 39) Lava(players, now);
        foreach (var player in players)
        {
            if (!Alive(player) || player.PlayerPawn.Value is not { AbsOrigin: { } feet } pawn) continue;
            var life = State(pawn);
            Equip(player, pawn);
            bool ground = (pawn.Flags & (uint)PlayerFlags.FL_ONGROUND) != 0;
            if (game == 18)
            {
                if (ground && (player.Buttons & PlayerButtons.Duck) != 0) life.DuckStarted ??= now;
                else if ((player.Buttons & PlayerButtons.Jump) == 0 || (player.Buttons & PlayerButtons.Duck) == 0)
                    life.DuckStarted = null;
                if (ground && now > life.JumpReady - 3.7) life.FreeFall = false;
            }
            if (game == 30) Resize(player, pawn, life, players, now);
            if (game is 32 or 26)
            {
                bool knife = Knife(pawn.WeaponServices?.ActiveWeapon.Value?.DesignerName);
                Speed(pawn, life, game == 32 || knife ? 1.4f : 1);
                if (game == 32) Rebound(pawn, life, ground, Point(feet), now);
            }
        }
        for (int i = _swings.Count - 1; i >= 0; i--)
        {
            var swing = _swings[i];
            if (swing.Tick >= Server.TickCount) continue;
            _swings.RemoveAt(i);
            var p = players.FirstOrDefault(p => p.PlayerPawn.Raw == swing.Raw);
            if (p == null || !_lives.TryGetValue(swing.Raw, out var state) || state.ContactTick >= swing.Tick) continue;
            if (game == 26) context.Blade(p, swing.Heavy ? 50 : 25, 300);
            else if (state.Charge.Release(now) is { } shot)
                context.Projectiles.Cast(p, shot.Damage, 800, shot.Charge);
        }
    }

    private static void Speed(CCSPlayerPawn pawn, Life life, float value)
    {
        if (Math.Abs(pawn.VelocityModifier - value) > .01f)
            CaorenCupPlayerMovement.SetMultiplier(pawn, value);
        life.AppliedSpeed = value;
    }

    private static void Rebound(CCSPlayerPawn pawn, Life life, bool grounded, Vec feet, double now)
    {
        life.Charge.Ground(now, grounded);
        if (grounded || pawn.MoveType != MoveType_t.MOVETYPE_WALK) return;
        var velocity = Point(pawn.AbsVelocity);
        var horizontal = new Vec(velocity.X, velocity.Y, 0);
        if (horizontal.LengthSquared() < 35 * 35) return;
        var start = feet + Vec.UnitZ * 3;
        var hit = Trace.TraceHullShape(Native(start), Native(start + horizontal * .025f),
            pawn.Collision.Mins, pawn.Collision.Maxs, pawn, new TraceOptions { InteractsWith = Masks.PlayerSolidBrushOnly });
        if (!hit.IsAllSolid && hit.Fraction < 1 && life.Charge.Bounce(velocity, Point(hit.Normal), now) is { } reflected)
            pawn.Teleport(null, null, Native(reflected));
    }

    internal static int ConvertHealth(int hp, int oldMax, int maximum) =>
        Math.Clamp((int)Math.Round((double)hp * maximum / Math.Max(1, oldMax)), 1, maximum);

    private void Resize(CCSPlayerController player, CCSPlayerPawn pawn, Life life, CCSPlayerController[] players, double now)
    {
        int cycle = (int)(now / 8);
        int target = (_initialShape + cycle) % 2;
        if (now % 8 >= 6 && _heartbeat != cycle)
        {
            _heartbeat = cycle;
            foreach (var p in players) p.EmitSound("Player.Heartbeat");
        }
        if (life.Shape != target)
        {
            float scale = target == 1 ? 1.3f : .5f;
            var at = Point(pawn.AbsOrigin!);
            if (target == 1)
            {
                var trace = Trace.TraceHullShape(Native(at + Vec.UnitZ), Native(at + Vec.UnitZ * 2),
                    new(-21, -21, 0), new(21, 21, 94), pawn, new TraceOptions { InteractsWith = Masks.PlayerSolid });
                if (trace.IsAllSolid || trace.Fraction < 1) return;
            }
            if (!CaorenCupBodyScale.TryApplyTemporary(pawn, this, scale)) return;
            int maximum = target == 1 ? 300 : 75;
            Health(pawn, maximum, ConvertHealth(pawn.Health, pawn.MaxHealth, maximum));
            life.Scale = scale;
            if (life.Shape == 0 && target == 1)
                foreach (var other in players.Where(p => p.TeamNum != player.TeamNum))
                    if (other.PlayerPawn.Value is { IsValid: true, AbsOrigin: { } pos } enemy && Vec.Distance(at, Point(pos)) <= 150)
                        if (CaorenCupPlayerMovement.Knockback(enemy, pawn, 280, 125))
                            context.Evidence.Add(other, "controlled");
            life.Shape = target;
        }
        Speed(pawn, life, life.Shape == 1 ? .7f : 1.6f);
        float desired = ((pawn.Flags & 2) != 0 ? 46 : 64) * life.Scale!.Value;
        if (Math.Abs(pawn.ViewOffset.Z - desired) > .1f)
        {
            pawn.ViewOffset.Z = desired;
            NotifyEye(pawn);
        }
    }

    private static void NotifyEye(CCSPlayerPawn pawn) =>
        Utilities.SetStateChanged(pawn, "CBaseModelEntity", "m_vecViewOffset",
            CounterStrikeSharp.API.Modules.Memory.Schema.GetSchemaOffset("CNetworkViewOffsetVector", "m_vecZ"));

    internal override string Hud(CCSPlayerController player)
    {
        if (!_lives.TryGetValue(player.PlayerPawn.Raw, out var life)) return "";
        return game switch
        {
            18 => life.JumpReady > context.Time ? $"蓄力跳 {life.JumpReady - context.Time:F1} 秒" :
                life.DuckStarted is { } start && context.Time - start >= .8 ? "蓄力完成 · 按跳起飞" : "蹲满 0.8 秒蓄力跳",
            30 => (life.Shape == 1 ? "巨人" : "侏儒") + $" · {Math.Ceiling(8 - context.Time % 8)} 秒后变身",
            31 => (_hunting ? "猎杀 · 绝对隐身" : "侦察 · 1200 内可见") + $" · {Math.Ceiling(6 - context.Time % 6)} 秒",
            32 => $"剑气蓄力 {life.Charge.Level}/3 · {new[] { 25, 45, 70, 100 }[life.Charge.Level]} 伤害",
            39 => LavaHint(context.Time),
            _ => ""
        };
    }

    internal override void Leave(CCSPlayerController player) => Restore(player.PlayerPawn.Raw);
    private void Restore(uint raw)
    {
        if (!_lives.Remove(raw, out var life)) return;
        _equipped.Remove(raw);
        if (life.Scale.HasValue) CaorenCupBodyScale.ReleaseTemporary(raw, this, life.Size, life.Scale.Value);
        if (new CHandle<CCSPlayerPawn>(raw).Value is not { IsValid: true } pawn) return;
        if (life.AppliedSpeed > 0 && Math.Abs(pawn.VelocityModifier - life.AppliedSpeed) < .01f)
            CaorenCupPlayerMovement.SetMultiplier(pawn, life.Speed);
        if (life.Scale.HasValue)
        {
            pawn.ViewOffset.Z = life.Eye;
            NotifyEye(pawn);
        }
        if (pawn.Health <= 0) return;
        if (game is 18 or 26 or 30 or 39)
            Health(pawn, life.Health, ConvertHealth(pawn.Health, pawn.MaxHealth, life.Health));
        if (game is 26 or 39)
        {
            pawn.ArmorValue = life.Armor;
            if (pawn.ItemServices?.As<CCSPlayer_ItemServices>() is { } items) items.HasHelmet = life.Helmet;
            Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_ArmorValue");
            Utilities.SetStateChanged(pawn, "CBasePlayerPawn", "m_pItemServices");
        }
    }

    public override void Dispose()
    {
        _disposed = true;
        _head?.Invoke();
        foreach (var weapon in _pistols) context.Inventory.Loans.Return(weapon, 0);
        _pistols.Clear();
        foreach (var key in _lives.Keys.ToArray()) Restore(key);
        ClearMarkers();
        _swings.Clear();
    }
}
