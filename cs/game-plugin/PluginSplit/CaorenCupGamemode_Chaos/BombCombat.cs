using System.Drawing;
using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Vec = System.Numerics.Vector3;

namespace CaorenCup.Gamemodes.Chaos;

internal sealed partial class BombRound
{

    private readonly BombRules.Marks _marks = new();
    private readonly Dictionary<(uint Pawn, nint Info), (int Health, bool Own)> _guarded = [];
    private readonly Dictionary<uint, uint> _executions = [];
    private readonly Dictionary<uint, Resurrection> _respawns = [];
    private readonly HashSet<ulong> _revived = [];
    private readonly HashSet<uint> _dead = [];
    private readonly Dictionary<uint, string[]> _armed = [];
    private double _settlement = 10;
    private sealed record Resurrection(byte Team, uint Target, double At, string[] Guns)
    {
        public bool Requested { get; set; }
    }

    internal override void Damage(CCSPlayerPawn pawn, CTakeDamageInfo info)
    {
        if (!_started || _closed || !context.Playing || info.Damage <= 0 ||
            Owner(pawn) is not { IsValid: true, TeamNum: 2 or 3 } victim) return;
        uint key = Key(victim);
        if (_executions.ContainsKey(key)) return;
        var attacker = Owner(info.Attacker.Value);
        string? source = info.Inflictor.Value?.DesignerName;
        var s = Issue(victim);

        if (game == 20 && (source is "inferno" or "molotov_projectile" or "incgrenade_projectile" ||
            (info.BitsDamageType & DamageTypes_t.DMG_BURN) != 0) ||
            game == 34 && source == "hegrenade_projectile" ||
            game == 29 && Now < s.Protected)
        {
            info.Damage = 0;
            return;
        }
        if (game == 37 && s.Turret.Active) info.Damage *= .4f;
        if (game == 35) _armed[key] = Guns(pawn);
        if (game == 21)
        {
            if (attacker is { IsValid: true } && Key(attacker) != key && attacker.TeamNum == victim.TeamNum &&
                (info.BitsDamageType & DamageTypes_t.DMG_BULLET) != 0 && !context.Scripted)
            {
                int requested = Math.Min((int)MathF.Round(info.Damage * .5f), Math.Max(0, pawn.MaxHealth - pawn.Health));
                info.Damage = 0;
                int amount = s.GunHealing.Spend(requested, Now);
                if (amount > 0) Heal(victim, amount, attacker);
                return;
            }
            if (s.Damage.Remaining(Now) == 0)
            {
                info.Damage = 0;
                return;
            }
        }
        if (game == 22 && (_marks.Protected(key, Now) ||
            !context.Scripted && attacker != null && _marks.Get(Key(attacker)) != null) ||
            game == 38 && _marks.Get(key) != null)
        {
            info.Damage = 0;
            return;
        }
        if (game is not (21 or 22 or 38)) return;
        if (game == 22 && _marks.Get(key) != null) return;

        // Armor and hit-group multipliers are applied after Pre. Do not guess lethality.
        bool own = (info.DamageFlags & TakeDamageFlags_t.DFLAG_PREVENT_DEATH) == 0;
        _guarded[(pawn.EntityHandle.Raw, info.Handle)] = (pawn.Health, own);
        info.DamageFlags |= TakeDamageFlags_t.DFLAG_PREVENT_DEATH;
    }

    internal override void Damaged(CCSPlayerPawn pawn, CTakeDamageInfo info, CTakeDamageResult? result)
    {
        if (!_guarded.Remove((pawn.EntityHandle.Raw, info.Handle), out var hit)) return;
        if (hit.Own) info.DamageFlags &= ~TakeDamageFlags_t.DFLAG_PREVENT_DEATH;
        if (_closed || !context.Playing || Owner(pawn) is not { IsValid: true, PawnIsAlive: true } p ||
            pawn.Health <= 0 || result is { Handle: not 0, WasDamageSuppressed: true }) return;
        var native = result is { Handle: not 0 } ? result : null;
        int before = native is { HealthBefore: > 0 } ? native.HealthBefore : hit.Health;
        float damage = Math.Max(native?.DamageDealt ?? 0, info.Damage);
        bool lethal = CarnivalRules.LethalIceHit(before, pawn.Health, damage, false);
        uint victim = Key(p);
        var attacker = Owner(info.Attacker.Value);
        uint source = attacker is { IsValid: true, TeamNum: 2 or 3 } && attacker.TeamNum != p.TeamNum ? Key(attacker) : 0;
        if (game == 21)
        {
            var s = _lives[victim];
            int applied = Math.Max(0, before - pawn.Health);
            int allowed = s.Damage.Spend(lethal ? before : applied, Now);
            if (lethal && allowed == before && hit.Own) Execute(p, source);
            else if (applied > allowed)
            {
                SetHealth(pawn, before - allowed);
                if (native != null) native.HealthLost = allowed;
            }
            return;
        }
        if (!lethal || !_marks.TryMark(victim, source, Now, game == 38, out bool saved)) return;
        SetHealth(pawn, 1);
        Message(p, game == 22 ? "进入自爆，首秒无敌，冲向敌人！" : "已挂死亡印记，结算前给未标记敌人施印即可自救。");
        if (source == 0) return;
        context.Evidence.Add(attacker, "marks");
        if (game == 22 && context.Origin.Kind == "fireworks" &&
            context.Evidence.Row(attacker) is { } trigger && context.Evidence.Row(p) is { } chained)
            context.Evidence.Chain(trigger, chained);
        context.Bonus(attacker!, game == 22 ? 100 : 60, game == 22 ? "首次打入自爆" : "施加死亡印记");
        if (saved && attacker!.PlayerPawn.Value is { IsValid: true, Health: > 0 } survivor)
        {
            SetHealth(survivor, 50);
            if (context.Evidence.Row(attacker) is { } rescued)
                context.Evidence.Save(rescued, _settlement - Now);
            context.Bonus(attacker, 30, "施印自救");
            Message(attacker, "施印成功，已自救并恢复至 50 生命。");
        }
    }

    private void Execute(CCSPlayerController victim, uint source)
    {
        if (!Alive(victim) || !_executions.TryAdd(Key(victim), source)) return;
        try
        {
            if (Player(source) is { } attacker && victim.PlayerPawn.Value is { } pawn)
                context.Hit(attacker, pawn, 100000);
            if (Alive(victim)) victim.CommitSuicide(false, true);
        }
        finally { _executions.Remove(Key(victim)); }
    }

    private void SettleMarks()
    {
        if (game == 38)
        {
            if (Now < _settlement) return;
            do { _settlement += 10; } while (_settlement <= Now);
        }
        foreach (var id in _marks.Due(Now, game == 38))
        {
            if (_closed || !context.Playing) return;
            if (_marks.Get(id) is not { } mark) continue;
            if (Player(id) is { } victim && Alive(victim)) Execute(victim, game == 38 ? mark.Source : 0);
            else _marks.Release(id);
        }
    }

    private void LockActions(CCSPlayerController p, CCSPlayerPawn pawn, Life life, BombRules.Marks.Mark fuse)
    {
        Speed(pawn, life, 1.9f);
        if (pawn.WeaponServices?.As<CCSPlayer_WeaponServices>() is { } weapons)
        {
            if (weapons.NextAttack < Server.CurrentTime + .12f)
            {
                weapons.NextAttack = Server.CurrentTime + .15f;
                Utilities.SetStateChanged(pawn, "CBasePlayerPawn", "m_pWeaponServices");
            }
            if (weapons.ActiveWeapon.Value is { DesignerName: "weapon_c4" } c4)
                c4.As<CC4>().StartedArming = false;
        }
        if (pawn.IsDefusing) pawn.IsDefusing = false;
        if (Now >= life.NextAlert)
        {
            life.NextAlert = Now + Math.Max(.12, (fuse.At + 3 - Now) / 5);
            pawn.EmitSound("C4.Beep");
        }
    }

    private void Death(CCSPlayerController victim, EventPlayerDeath death)
    {
        uint key = Key(victim);
        if (!_dead.Add(key)) return;
        var killer = death.Attacker;
        bool enemy = killer is { IsValid: true, TeamNum: 2 or 3 } && killer.TeamNum != victim.TeamNum;
        if (_marks.Release(key))
        {
            if (game == 38 && _executions.TryGetValue(key, out var author) && Player(author) is { } source)
            {
                death.Attacker = source;
                context.Bonus(source, 40, "死亡印记结算");
            }
            if (game == 22)
            {
                if (!_executions.ContainsKey(key) && enemy) context.Bonus(killer!, 40, "补枪引爆");
                Explode(victim);
            }
        }
        if (game == 24 && enemy && Alive(killer) && killer!.PlayerPawn.Value is { } winner)
        {
            var s = Issue(killer);
            s.NewMax = BombRules.MaxAfterKill(winner.MaxHealth);
            SetHealth(winner, s.NewMax, s.NewMax);
        }
        if (game == 40)
        {
            if (enemy) CreditScans(key, killer!);
            _scanned.Remove(key);
            _exposed.Remove(key);
        }
        if (game != 35) return;
        foreach (var (owner, life) in _lives)
        {
            if (life.Revenge != key) continue;
            life.Revenge = 0;
            if (!enemy || Key(killer!) != owner || !Alive(killer)) continue;
            var pawn = killer!.PlayerPawn.Value!;
            SetHealth(pawn, pawn.MaxHealth);
            SetArmor(pawn, 100, true);
            if (context.Evidence.Row(killer) is { } avenger && context.Evidence.Row(victim) is { } target)
                context.Evidence.Revenge(avenger, target);
            Message(killer, "复仇成功，生命和护甲已回满。");
        }
        if (_lives.TryGetValue(key, out var lost)) lost.Revenge = 0;
        if (!enemy || !_revived.Add(Identity(victim))) return;
        var guns = _armed.GetValueOrDefault(key) ?? Guns(victim.PlayerPawn.Value);
        _respawns[key] = new(victim.TeamNum, Key(killer!), Now + 3, guns);
        Message(victim, "3 秒后复活，可追踪你的击杀者。");
    }

    private void Explode(CCSPlayerController victim)
    {
        if (victim.PlayerPawn.Value is not { AbsOrigin: { } origin } pawn) return;
        var center = Point(origin) + Vec.UnitZ * 32;
        pawn.EmitSound("BaseGrenade.Explode");
        var burst = center + Vec.UnitZ * 52;
        context.Projectiles.Stroke(center, burst, Color.Orange, 4, .12);
        for (int i = 0; i < 8; i++)
        {
            float angle = MathF.Tau * i / 8;
            var ray = new Vec(MathF.Cos(angle), MathF.Sin(angle), i % 2 == 0 ? .4f : -.3f);
            context.Projectiles.Stroke(burst, burst + ray * 58, i % 2 == 0 ? Color.Gold : Color.Coral, 2, .23);
        }
        foreach (var other in Utilities.GetPlayers().Where(Alive))
        {
            if (_closed || !context.Playing) return;
            if (other.TeamNum == victim.TeamNum ||
                other.PlayerPawn.Value is not { AbsOrigin: { } at } target) continue;
            var point = Point(at) + Vec.UnitZ * 32;
            int damage = BombRules.ExplosionDamage(Vec.Distance(center, point));
            if (damage == 0) continue;
            var ray = Trace.TraceEndShape(Native(center), Native(point), pawn);
            if (ray.IsAllSolid || ray.Fraction < .99f && ray.HitEntity()?.EntityHandle.Raw != target.EntityHandle.Raw) continue;
            context.Hit(victim, target, damage, origin: new("fireworks"));
        }
    }

    private static string[] Guns(CCSPlayerPawn? pawn) =>
        pawn?.WeaponServices?.MyWeapons.Select(h => h.Value).OfType<CBasePlayerWeapon>()
            .Where(w => w.IsValid && w.OwnerEntity.Raw == pawn.EntityHandle.Raw && CaorenCupDamageSources.IsGun(w.DesignerName))
            .Select(GunName).Distinct().ToArray() ?? [];

    private static string GunName(CBasePlayerWeapon weapon) =>
        weapon.As<CEconEntity>().AttributeManager.Item.ItemDefinitionIndex switch
        {
            23 => "weapon_mp5sd",
            60 => "weapon_m4a1_silencer",
            61 => "weapon_usp_silencer",
            63 => "weapon_cz75a",
            64 => "weapon_revolver",
            _ => weapon.DesignerName
        };

    private void TickRevenge()
    {
        foreach (var (key, revival) in _respawns.ToArray())
        {
            if (revival.Requested || Now < revival.At) continue;
            if (Player(key) is not { } player ||
                !BombRules.ReviveDue(Now, revival.At, revival.Requested, player.PawnIsAlive, player.TeamNum, revival.Team))
            {
                _respawns.Remove(key);
                continue;
            }
            revival.Requested = true;
            player.Respawn();
        }
    }

    private void RestoreWeapons(CCSPlayerController p, Life life)
    {
        if (!_respawns.Remove(Key(p), out var respawn) || !respawn.Requested || respawn.Team != p.TeamNum) return;
        var pawn = p.PlayerPawn.Value!;
        if (pawn.WeaponServices is { } services)
            foreach (var h in services.MyWeapons.ToArray())
                if (h.Value is { IsValid: true } weapon && CaorenCupDamageSources.IsGun(weapon.DesignerName) &&
                    !respawn.Guns.Contains(GunName(weapon)))
                    context.Inventory.RetireWeapon(h.Raw, pawn.EntityHandle.Raw);
        foreach (var gun in respawn.Guns.Except(Guns(pawn)))
        {
            nint ptr = p.GiveNamedItem(gun);
            if (ptr != 0) _loans[new CBasePlayerWeapon(ptr).EntityHandle.Raw] = 0;
        }
        if (Player(respawn.Target) is not { } target || !Alive(target) || target.TeamNum == p.TeamNum) return;
        life.Revenge = respawn.Target;
        Message(target, $"{p.PlayerName} 正在向你复仇！");
    }

    private void Bleed(CCSPlayerController[] players)
    {
        if (!_warned && Now >= _nextPulse - 1)
        {
            _warned = true;
            foreach (var player in players) player.EmitSound("Player.Heartbeat");
        }
        if (Now < _nextPulse) return;
        _nextPulse += 5;
        _warned = false;
        foreach (var p in players)
            if (p.PlayerPawn.Value is { Health: > 1 } pawn) SetHealth(pawn, pawn.Health - 10);
    }

    private void UseNeedle(CCSPlayerController p, CCSPlayerPawn pawn)
    {
        if (pawn.WeaponServices?.ActiveWeapon.Value is not { IsValid: true } item ||
            (p.Buttons & PlayerButtons.Attack) == 0 || !_needles.Remove(item.EntityHandle.Raw)) return;
        _loans.Remove(item.EntityHandle.Raw);
        SetHealth(pawn, pawn.MaxHealth);
        context.Inventory.RetireWeapon(item.EntityHandle.Raw, pawn.EntityHandle.Raw);
        Message(p, "已使用满血针。");
    }

    private void TickTurret(CCSPlayerController p, CCSPlayerPawn pawn, Life s, double elapsed)
    {
        bool stationary = (pawn.Flags & (uint)PlayerFlags.FL_ONGROUND) != 0 && pawn.AbsVelocity.Length2D() < 1 &&
            (p.Buttons & (PlayerButtons.Jump | PlayerButtons.Forward | PlayerButtons.Back |
                PlayerButtons.Moveleft | PlayerButtons.Moveright)) == 0;
        bool firing = (p.Buttons & PlayerButtons.Attack) != 0 &&
            pawn.WeaponServices?.ActiveWeapon.Value is { } w && CaorenCupDamageSources.IsGun(w.DesignerName);
        var previousLock = s.Turret.LockedUntil;
        s.Turret.Update(Now, elapsed, stationary, firing);
        if (s.Turret.LockedUntil > previousLock) context.Evidence.Add(p, "overheat");
        if (s.Turret.Active && pawn.WeaponServices?.ActiveWeapon.Value is { IsValid: true } gun &&
            CaorenCupDamageSources.IsGun(gun.DesignerName))
        {
            gun.As<CCSWeaponBase>().AccuracyPenalty = 0;
            gun.As<CCSWeaponBase>().FlRecoilIndex = 0;
        }
    }

    private static void TurretFired(CCSPlayerController p, Life life)
    {
        if (!life.Turret.Active || p.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value is not { IsValid: true } gun) return;
        if (gun.As<CCSWeaponBase>().VData is not { MaxClip1: > 0 } data) return;
        gun.Clip1 = data.MaxClip1;
        Utilities.SetStateChanged(gun, "CBasePlayerWeapon", "m_iClip1");
    }
}
