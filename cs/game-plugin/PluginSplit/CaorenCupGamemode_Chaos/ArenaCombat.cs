using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Vec = System.Numerics.Vector3;

namespace CaorenCup.Gamemodes.Chaos;

internal sealed class ArsenalDeck(System.Random random)
{
    private static readonly string[] Guns = [
        "ak47", "aug", "awp", "bizon", "cz75a", "deagle", "elite", "famas", "fiveseven", "g3sg1",
        "galilar", "glock", "hkp2000", "m249", "m4a1", "m4a1_silencer", "mac10", "mag7", "mp5sd",
        "mp7", "mp9", "negev", "nova", "p250", "p90", "revolver", "sawedoff", "scar20", "sg556",
        "ssg08", "tec9", "ump45", "usp_silencer", "xm1014"
    ];
    private static readonly string[] SpecialGuns = ["deagle", "awp", "negev", "taser", "sawedoff"];
    private readonly Queue<string> recent = [];
    private int changes;
    private double changed = -1, specialEnd;
    public string Current { get; private set; } = "";
    public double Next { get; private set; }
    public bool Special(double now) => specialEnd > now;
    public int FireRate(double now) => !Special(now) ? 100 : Current switch
    {
        "weapon_sawedoff" => 300, "weapon_awp" => 200, _ => 100
    };

    public bool Rotate(double now, bool kill)
    {
        if (Current != "" && (Special(now) || (kill ? now < changed + 1 : now < Next))) return false;
        bool special = Current != "" && ++changes % 10 == 0;
        var pool = special ? SpecialGuns : Guns;
        var choices = pool.Except(recent).ToArray();
        string next = choices.Length == 0 ? pool[random.Next(pool.Length)] : choices[random.Next(choices.Length)];
        recent.Enqueue(next);
        if (recent.Count > 5) recent.Dequeue();
        Current = "weapon_" + next;
        changed = now;
        Next = now + 8;
        specialEnd = special ? Next : 0;
        return true;
    }
}

internal sealed partial class ArenaRound
{
    private readonly ArsenalDeck deck = new(System.Random.Shared);
    private bool changedWeapon;

    private void QueueRotation()
    {
        if (deck.Rotate(Now, true)) changedWeapon = true;
    }

    private void RotationTick(CCSPlayerController[] roster)
    {
        if (!changedWeapon && !deck.Rotate(Now, false)) return;
        changedWeapon = false;
        foreach (var player in roster)
            if (lives.TryGetValue(Key(player), out var life)) EquipRestricted(player, life);
        if (deck.Special(Now)) ChaosChat.Global($"特殊军火供应：{deck.Current[7..]}，锁定 8 秒。");
    }

    private string Hint(CCSPlayerController p, Life life) => game switch
    {
        17 => "空对空击杀 2 分",
        19 => "向后开枪前进，撞墙扣血",
        23 => $"反弹击杀 2 分 · 再投 {6 - life.Throws % 6} 次扇射",
        27 => $"重力 {gravity} · 跳悬停，蹲俯冲",
        28 => life.ZeusReady > Now ? $"充能 {Math.Ceiling(life.ZeusReady - Now)} 秒" : "宙斯就绪 · 可连锁两次",
        32 => "撞墙蓄力，挥刀释放剑气",
        33 => deck.Special(Now) ? $"特殊军火 · {Math.Ceiling(deck.Next - Now)} 秒" : "击杀触发全场换枪",
        36 => "挥刀拍雷 · 末半秒极限拍击",
        41 => rulers[p.TeamNum] == Key(p) ? "你是国王 · 亲手弑君 3 分" : "保护国王，弑君得分",
        42 => life.BuffUntil > Now ? $"枪神 {Math.Ceiling(life.BuffUntil - Now)} 秒" : $"连续爆头 {life.Streak}/3",
        _ => ""
    };

    private void Fired(CCSPlayerController p, string weapon)
    {
        if (!lives.TryGetValue(Key(p), out var life)) return;
        var pawn = p.PlayerPawn.Value!;
        if (weapon.StartsWith("weapon_", StringComparison.Ordinal)) weapon = weapon[7..];
        switch (game)
        {
            case 19 when CaorenCupDamageSources.IsGun(weapon):
                var forward = Aim(pawn);
                forward.Z = 0;
                life.Momentum = ArenaPhysics.Limit(life.Momentum - forward * ArenaPhysics.Recoil(weapon), 850);
                break;
            case 28 when weapon == "taser":
                if (Now < life.ZeusReady) return;
                life.ZeusReady = Now + 4;
                var eye = Pos(pawn) + Vec.UnitZ * pawn.ViewOffset.Z;
                var trace = Trace.TraceEndShape(Native(eye), Native(eye + Aim(pawn) * 250), pawn,
                    new TraceOptions { InteractsWith = Masks.Shot });
                if (!trace.IsAllSolid && trace.HitEntity() is { IsValid: true, DesignerName: "player" } hit &&
                    Owner(hit.As<CCSPlayerPawn>()) is { } victim && Alive(victim) && victim.TeamNum != p.TeamNum)
                    Lightning(p, victim);
                break;
            case 36 when Knife(weapon):
                Volley(p, life);
                break;
            case 42 when weapon == "deagle":
                if (life.ShotTick >= 0 && life.ShotTick != Server.TickCount) CompleteShot(p, life);
                if (!Alive(p)) return;
                life.ShotTick = Server.TickCount;
                life.HitHead = life.HitTick == Server.TickCount;
                break;
        }
    }

    private void Lightning(CCSPlayerController shooter, CCSPlayerController first)
    {
        var used = new HashSet<uint>();
        var previous = Pos(shooter.PlayerPawn.Value!) + Vec.UnitZ * 42;
        CCSPlayerController? target = first;
        for (int jump = 0; jump < 3 && target != null && Alive(shooter) && Alive(target); jump++)
        {
            used.Add(Key(target));
            var pawn = target.PlayerPawn.Value!;
            var start = Pos(pawn) + Vec.UnitZ * 32;
            var middle = Vec.Lerp(previous, start, .5f) + Vec.UnitZ * (jump % 2 == 0 ? 8 : -8);
            context.Projectiles.Stroke(previous, middle, System.Drawing.Color.LightCyan, 2, .13);
            context.Projectiles.Stroke(middle, start, System.Drawing.Color.DeepSkyBlue, 2, .13);
            previous = start;
            context.Hit(shooter, pawn, 1000, origin: new(jump == 0 ? "zeus" : "lightning"));
            if (jump == 2) break;
            target = Utilities.GetPlayers().Where(p => Alive(p) && p.TeamNum != shooter.TeamNum && !used.Contains(Key(p)))
                .Select(p => (Player: p, At: Pos(p.PlayerPawn.Value!) + Vec.UnitZ * 32))
                .Where(item => Vec.DistanceSquared(start, item.At) <= 150 * 150)
                .OrderBy(item => Vec.DistanceSquared(start, item.At))
                .FirstOrDefault(item => Clear(start, item.At, pawn, item.Player.PlayerPawn.Raw)).Player;
        }
    }

    private static bool Clear(Vec start, Vec end, CBaseEntity ignore, uint target)
    {
        var ray = Trace.TraceEndShape(Native(start), Native(end), ignore);
        return !ray.IsAllSolid && (ray.Fraction >= .99f || ray.HitEntity()?.EntityHandle.Raw == target);
    }

    private void ChargeZeus(CCSPlayerController p, Life life)
    {
        if (Now < life.ZeusReady || p.PlayerPawn.Value?.WeaponServices is not { } services) return;
        foreach (var handle in services.MyWeapons)
        {
            if (handle.Value is not { IsValid: true, DesignerName: "weapon_taser" } item) continue;
            if (item.Clip1 < 1)
            {
                item.Clip1 = 1;
                item.NextPrimaryAttackTick = Server.TickCount;
                Utilities.SetStateChanged(item, "CBasePlayerWeapon", "m_iClip1");
                Utilities.SetStateChanged(item, "CBasePlayerWeapon", "m_nNextPrimaryAttackTick");
            }
            return;
        }
        if (Now >= life.ZeusRetryAt)
        {
            life.ZeusRetryAt = Now + .25;
            Grant(p, "weapon_taser");
        }
    }

    internal static (int HealthChange, int Streak, double BuffUntil) Headshot(
        bool head, int streak, double buffUntil, double now)
    {
        if (!head) return (buffUntil > now ? 0 : -20, 0, buffUntil);
        return streak == 2 ? (40, 0, now + 8) : (40, streak + 1, buffUntil);
    }

    private void CompleteShot(CCSPlayerController p, Life state)
    {
        state.ShotTick = -1;
        if (!Alive(p)) return;
        var pawn = p.PlayerPawn.Value!;
        if (!state.HitHead) context.Evidence.Add(p, "misses");
        var outcome = Headshot(state.HitHead, state.Streak, state.BuffUntil, Now);
        state.Streak = outcome.Streak;
        state.BuffUntil = outcome.BuffUntil;
        if (outcome.HealthChange > 0) Health(pawn, Math.Min(100, pawn.Health + outcome.HealthChange));
        else if (outcome.HealthChange < 0) context.Hit(p, pawn, -outcome.HealthChange);
    }

    internal override void Damage(CCSPlayerPawn pawn, CTakeDamageInfo info)
    {
        if (disposed || Owner(pawn) is not { } victim || !Participant(victim)) return;
        if (!Active)
        {
            info.Damage = 0;
            return;
        }
        var attacker = Attacker(info);
        bool enemy = Participant(attacker) && attacker!.TeamNum != victim.TeamNum;
        switch (game)
        {
            case 23:
                if (!context.Scripted || lives.TryGetValue(Key(victim), out var life) && life.ShieldUntil > Now)
                    info.Damage = 0;
                break;
            case 28:
                if (!context.Scripted && (info.Ability.Value?.DesignerName == "weapon_taser" ||
                    enemy && attacker!.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value?.DesignerName == "weapon_taser"))
                    info.Damage = 0;
                break;
            case 36:
                extremeKills.Remove(Key(victim));
                _returns.Remove(Key(victim));
                if (info.Inflictor.Value is { DesignerName: "hegrenade_projectile" } he)
                {
                    if (volleys.TryGetValue(he.EntityHandle.Raw, out var volley) && volley.LastStriker != 0)
                    {
                        if (new CHandle<CCSPlayerController>(volley.LastStriker).Value is { IsValid: true } striker)
                            info.Attacker.Raw = striker.PlayerPawn.Value is { IsValid: true } ? striker.PlayerPawn.Raw : volley.LastStriker;
                        if (volley.Extreme) extremeKills.Add(Key(victim));
                        _returns[Key(victim)] = (volley.LastStriker, volley.Original, volley.LastExtreme, Server.TickCount);
                    }
                }
                else if (!context.Scripted && (info.Ability.Value is { } item && Knife(item.DesignerName) ||
                    (info.BitsDamageType & (DamageTypes_t.DMG_SLASH | DamageTypes_t.DMG_CLUB)) != 0))
                    info.Damage = 0;
                break;
            case 41:
                if (enemy && rulers[attacker!.TeamNum] == Key(attacker) && !context.Scripted) info.Damage *= 1.25f;
                break;
            case 42:
                if (context.Scripted) return;
                int group = (int)info.HitGroupId > 0 ? (int)info.HitGroupId : (int)info.GetHitGroup();
                if (!enemy || group != 1 || !lives.TryGetValue(Key(attacker!), out var shooter))
                {
                    info.Damage = 0;
                    return;
                }
                shooter.HitTick = Server.TickCount;
                shooter.HitHead = true;
                info.Damage = Math.Max(1000, pawn.Health + 1);
                info.DamageFlags |= TakeDamageFlags_t.DFLAG_IGNORE_ARMOR;
                break;
        }
    }
}
