using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CounterStrikeSharp.API.Modules.Memory;
using System.Runtime.InteropServices;
using Vec = System.Numerics.Vector3;

namespace CaorenCup.Gamemodes.Chaos;

public sealed partial class ChaosPlugin
{
    private sealed partial class Festival
    {
        private bool scripted;
        private (uint Attacker, uint Victim) impact;
        public bool DirectRam(CCSPlayerController? attacker, CCSPlayerController victim) =>
            id == 8 && scripted && attacker is { IsValid: true } &&
            impact == (attacker.EntityHandle.Raw, victim.EntityHandle.Raw);

        private void Hit(CCSPlayerController attacker, CCSPlayerPawn victim, int amount)
        {
            int size = Schema.GetClassSize("CTakeDamageInfo");
            int length = Schema.GetClassSize("CTakeDamageResult");
            var data = Marshal.AllocHGlobal(size);
            var output = Marshal.AllocHGlobal(length);
            try
            {
                Marshal.Copy(new byte[size], 0, data, size);
                Marshal.Copy(new byte[length], 0, output, length);
                var info = new CTakeDamageInfo(data);
                info.Attacker.Raw = info.Inflictor.Raw = attacker.PlayerPawn.Raw;
                info.Damage = amount;
                info.BitsDamageType = DamageTypes_t.DMG_GENERIC;
                Schema.SetSchemaValue(output, "CTakeDamageResult", "m_pOriginatingInfo", data);
                var result = new CTakeDamageResult(output);
                result.HealthBefore = victim.Health;
                result.HealthLost = result.TotalledHealthLost = amount;
                result.DamageDealt = result.PreModifiedDamage = result.TotalledDamageDealt = amount;
                if (id == 8) impact = (attacker.EntityHandle.Raw, victim.Controller.Raw);
                scripted = true;
                VirtualFunctions.CBaseEntity_TakeDamageOld(victim, info, result);
            }
            finally
            {
                scripted = false;
                impact = default;
                Marshal.FreeHGlobal(output);
                Marshal.FreeHGlobal(data);
            }
        }
        private static void Health(CCSPlayerPawn pawn, int hp)
        {
            pawn.Health = hp;
            Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
        }
        private readonly Dictionary<uint, (nint Info, int Health, bool OwnFlag)> iceHits = [];

        public void FinishIceHit(CCSPlayerPawn pawn, CTakeDamageInfo info, CTakeDamageResult? result)
        {
            if (!iceHits.Remove(pawn.EntityHandle.Raw, out var hit) || hit.Info != info.Handle) return;
            if (hit.OwnFlag) info.DamageFlags &= ~TakeDamageFlags_t.DFLAG_PREVENT_DEATH;
            if (finished || pawn.Controller.Value?.As<CCSPlayerController>() is not { PawnIsAlive: true } p) return;
            var native = result is { Handle: not 0 } ? result : null;
            int before = native is { HealthBefore: > 0 } ? native.HealthBefore : hit.Health;
            // Prevent-death can clip DamageDealt to health - 1 even for a lethal bullet.
            // The post-hook info still carries the damage after armor, before that cap.
            float damage = Math.Max(native?.DamageDealt ?? 0, info.Damage);
            if (!CarnivalRules.LethalIceHit(before, pawn.Health, damage, native is { WasDamageSuppressed: true })) return;
            var state = State(p);
            if (state.Frozen) return;
            state.Frozen = true;
            if (info.Attacker.Value is { IsValid: true, DesignerName: "player" } source &&
                source.As<CCSPlayerPawn>().Controller.Value?.As<CCSPlayerController>() is { IsValid: true } enemy &&
                enemy.TeamNum != p.TeamNum)
            {
                Credits.Honor.Freeze(enemy, p, Now, false);
                if (Credits.Evidence.Row(enemy) is { } attackerRow && Credits.Evidence.Row(p) is { } frozen)
                    Credits.Evidence.Ice(attackerRow, frozen, false, false);
            }
            Lock(pawn, true);
            pawn.TakesDamage = true; // Teammate shots must reach the rescue hook.
            FreezeBody(p, pawn);
            Notice(p, "已冰封 · 队友射中你即可解救");
            Console.WriteLine($"[草台杯] 冰封标本：槽位 {p.Slot} 冰封，受击前 {before} HP，结算伤害 {damage:F1}。");
        }

        public void Damage(CCSPlayerPawn pawn, CTakeDamageInfo info)
        {
            if (!timer.IsRunning || finished) return;
            if (recall) { info.Damage = 0; return; }
            var p = pawn.Controller.Value?.As<CCSPlayerController>();
            if (p == null || info.Damage <= 0 || p.TeamNum is not (2 or 3)) return;
            var m = State(p);
            var source = info.Attacker.Value;
            var attacker = source?.DesignerName == "player" ? source.As<CCSPlayerPawn>().Controller.Value?.As<CCSPlayerController>() : null;
            if (attacker != null)
            {
                var a = State(attacker);
                if (a.Casting || a.Frozen || a.Punished || a.Controlled || (id == 3 && light == 2 && source?.EntityHandle.Raw == info.Inflictor.Raw)) { info.Damage = 0; return; }
                if (id == 12 && !scripted) info.Damage = a.Diving ? 0 : ((ulong)attacker.Buttons & 2048) != 0 ? 20 : 10;
            }
            if (id == 5 && Tiny(p) && (info.BitsDamageType & DamageTypes_t.DMG_FALL) != 0) info.Damage = 0;
            if (m.Controlled || (lives.TryGetValue(p.EntityHandle.Raw, out var life) && Now < life.Protect)) { info.Damage = 0; return; }
            if (id == 3) m.ImpulseUntil = Now + .25;
            if (id == 16) Reveal(p, m);
            if (id != 7) return;
            if (m.Frozen)
            {
                info.Damage = 0;
                if (attacker is { PawnIsAlive: true } && attacker.TeamNum == p.TeamNum && attacker.Slot != p.Slot &&
                    info.Inflictor.Value?.DesignerName is not ("inferno" or "hegrenade_projectile" or "molotov_projectile" or "incgrenade_projectile"))
                {
                    if (Credits.Evidence.Row(attacker) is { } helperRow && Credits.Evidence.Row(p) is { } thawed)
                    {
                        bool last = !Players().Any(other => other.PawnIsAlive && other.TeamNum == attacker.TeamNum &&
                            other.Slot != attacker.Slot && !State(other).Frozen);
                        Credits.Evidence.Ice(helperRow, thawed, true, last);
                    }
                    m.Frozen = false;
                    RemoveIce(p.EntityHandle.Raw);
                    Shatter(Position(p));
                    Lock(pawn, false);
                    Health(pawn, 100);
                    pawn.ArmorValue = 50;
                    Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_ArmorValue");
                    if (lives.TryGetValue(p.EntityHandle.Raw, out var rescued)) rescued.Protect = Now + 2;
                    pawn.TakesDamage = false;
                    var helper = attacker.PlayerPawn.Value!;
                    Health(helper, Math.Min(100, helper.Health + 20));
                    State(attacker).Rescues++;
                    Credits.Honor.Freeze(attacker, p, Now, true);
                    Notice(p, "已解冻 · 2 秒保护，攻击解除");
                    Notice(attacker, "救援成功 · 回复生命");
                    Console.WriteLine($"[草台杯] 冰封标本：槽位 {attacker.Slot} 解救 {p.Slot}。");
                }
            }
            else if (attacker?.TeamNum == p.TeamNum) info.Damage = 0;
            else
            {
                // Headshot multipliers and armor are resolved *after* Pre. Protect
                // every hit first, then confirm lethality using the engine result.
                bool own = (info.DamageFlags & TakeDamageFlags_t.DFLAG_PREVENT_DEATH) == 0;
                iceHits[pawn.EntityHandle.Raw] = (info.Handle, pawn.Health, own);
                info.DamageFlags |= TakeDamageFlags_t.DFLAG_PREVENT_DEATH;
            }
        }
        private static bool Clear(Vec from, Vec to, CCSPlayerPawn? ignore, CCSPlayerPawn target)
        {
            var ray = Trace.TraceEndShape(Native(from), Native(to), ignore, new TraceOptions { InteractsWith = Masks.Shot });
            return ray.Fraction >= .999 || ray.HitEntity()?.EntityHandle.Raw == target.EntityHandle.Raw;
        }
        public void Blast(Vec point, float radius, CCSPlayerController? owner = null)
        {
            if (recall || !timer.IsRunning || finished) return;
            foreach (var p in Players().Where(p => p.PawnIsAlive && p != owner))
            {
                var pawn = p.PlayerPawn.Value!;
                var center = Position(p) + Vec.UnitZ * 32;
                var dir = center - point;
                float force = 1 - dir.Length() / radius;
                if (force <= 0 || !Clear(point, center, owner?.PlayerPawn.Value, pawn)) continue;
                dir.Z = 0;
                if (dir.Length() > 0) dir = Vec.Normalize(dir);
                var velocity = pawn.AbsVelocity;
                Vec push = new Vec(velocity.X, velocity.Y, 0) + dir * (450 * force);
                if (push.Length() > 900) push = Vec.Normalize(push) * 900;
                push.Z = Math.Min(500, velocity.Z + 320 * force);
                pawn.Teleport(null, null, push);
                if (owner != null && owner.TeamNum != p.TeamNum) Credits.Evidence.Add(p, "controlled");
                State(p).Until = Now + .5;
            }
        }
        private static Vec Facing(CCSPlayerPawn pawn)
        {
            float yaw = pawn.EyeAngles.Y * MathF.PI / 180;
            return new(MathF.Cos(yaw), MathF.Sin(yaw), 0);
        }
        private void Drive(CCSPlayerController p, Motion m, Vec velocity, bool ground, bool moving, double dt, double now)
        {
            if (ground) m.GroundAt = now;
            if (now < m.Until || (p.Buttons & PlayerButtons.Jump) != 0 ||
                p.PlayerPawn.Value!.MoveType != MoveType_t.MOVETYPE_WALK)
            {
                m.Speed = 0;
                return;
            }
            if (!ground)
            {
                if (now - m.GroundAt > .15) m.Speed = 0;
                return;
            }
            var pawn = p.PlayerPawn.Value!;
            velocity.Z = 0;
            var speed = velocity.Length();
            var buttons = (ulong)p.Buttons;
            var forward = Facing(pawn);
            var right = new Vec(forward.Y, -forward.X, 0);
            var keys = new Vec((buttons & 8) != 0 ? 1 : (buttons & 16) != 0 ? -1 : 0,
                (buttons & 1024) != 0 ? 1 : (buttons & 512) != 0 ? -1 : 0, 0);
            var input = forward * keys.X + right * keys.Y;
            if (!moving || input.Length() == 0 || pawn.IsWalking || (p.Buttons & PlayerButtons.Duck) != 0)
            {
                m.Speed = 0;
                return;
            }
            input = Vec.Normalize(input);
            bool reversed = Vec.Dot(Vec.Normalize(keys), m.PreviousKeys) < -.7;
            bool blocked = false;
            if (!reversed && m.Speed >= 350 && speed < m.Speed * .65)
            {
                // Ignore seams and steps below knee height. A slowdown alone is not a collision.
                var probe = Position(p) + Vec.UnitZ * 22;
                var hit = Trace.TraceHullShape(Native(probe), Native(probe + m.Direction * 12),
                    new Vector(-15, -15, 0), new Vector(15, 15, 24), pawn,
                    new TraceOptions { InteractsWith = Masks.PlayerSolid });
                blocked = hit.IsAllSolid || hit.Fraction < 1;
            }
            if (CarnivalRules.Crash(m.Speed, reversed, blocked, speed))
            {
                var pos = Position(p);
                var target = Players().Where(q => q.PawnIsAlive && q.TeamNum != p.TeamNum)
                    .FirstOrDefault(q => Vec.Distance(Position(q), pos + m.Direction * 32) < 36 && Clear(pos + Vec.UnitZ * 32, Position(q) + Vec.UnitZ * 32, pawn, q.PlayerPawn.Value!));
                if (target != null)
                {
                    Hit(p, target.PlayerPawn.Value!, CarnivalRules.Collision(m.Speed));
                }
                Ring(pos + Vec.UnitZ * 4, 60, System.Drawing.Color.Orange, .24);
                Blast(pos + Vec.UnitZ * 32, (float)m.Speed - 150, p);
                Credits.Evidence.Add(p, "ramImpacts");
                pawn.Teleport(null, null, Vec.Zero);
                m.Speed = 0;
                m.Until = now + .5;
                return;
            }
            var weapon = pawn.WeaponServices?.ActiveWeapon.Value?.As<CCSWeaponBase>();
            float cap = weapon?.VData?.MaxSpeed.Values[Math.Clamp((int)weapon.WeaponMode, 0, 1)] ?? 250;
            if (cap <= 0) cap = 250;
            if (m.Speed == 0 && speed < cap * .9f) return;
            m.Speed = Math.Min(750, Math.Max(m.Speed, cap) + 125 * dt);
            m.PreviousKeys = Vec.Normalize(keys);
            m.Direction = input;
            var boosted = input * (float)m.Speed;
            boosted.Z = pawn.AbsVelocity.Z;
            pawn.Teleport(null, null, boosted);
        }
        private void Dive(CCSPlayerController p, Motion m, Vec velocity, bool ground, ulong buttons, double now)
        {
            var pawn = p.PlayerPawn.Value!;
            if (pawn.VelocityModifier != 1.2f) CaorenCup.Contracts.CaorenCupPlayerMovement.SetMultiplier(pawn, 1.2f);
            if (ground)
            {
                m.AirHits.Clear();
                if (m.Diving)
                {
                    Ring(Position(p) + Vec.UnitZ * 3, 36, m.Heavy ? System.Drawing.Color.OrangeRed : System.Drawing.Color.SkyBlue, .18);
                    m.Diving = false;
                    m.Until = now + (m.Heavy ? .5 : .15);
                    if (m.Heavy) pawn.Teleport(null, null, Vec.Zero);
                }
                return;
            }
            if (!m.Diving && velocity.Z < 0 && (buttons & 2049) != 0 && now >= m.Until)
            {
                m.Heavy = (buttons & 2048) != 0;
                m.Diving = true;
                m.LastAttack = now + (m.Heavy ? .2 : 0);
            }
            if (!m.Diving) return;
            if (now < m.LastAttack) { pawn.Teleport(null, null, Vec.Zero); return; }
            var from = Position(p) + Vec.UnitZ * 32;
            var dash = CarnivalRules.DiveVelocity(m.Heavy, Aim(pawn), Facing(pawn));
            var hit = Trace.TraceHullShape(Native(from), Native(from + dash * .035f), new Vector(-15, -15, -30), new Vector(15, 15, 30), pawn, new TraceOptions { InteractsWith = Masks.PlayerSolid }).HitEntity();
            if (hit?.DesignerName == "player" && hit.As<CCSPlayerPawn>().TeamNum != p.TeamNum &&
                hit.As<CCSPlayerPawn>().Controller.Value?.As<CCSPlayerController>() is { } victim)
            {
                m.Diving = false;
                var target = victim.EntityHandle.Raw;
                var canHit = CarnivalRules.CanDiveHit(m.AirHits.Contains(target),
                    State(victim).AirHits.Contains(p.EntityHandle.Raw));
                if (!canHit)
                {
                    m.Until = now + .2;
                    pawn.Teleport(null, null, -Vec.UnitZ * 160);
                    Notice(p, "落地后才能再次互劈", .8);
                    return;
                }
                m.AirHits.Add(target);
                Hit(p, hit.As<CCSPlayerPawn>(), m.Heavy ? 67 : 34);
                m.Until = now + .1;
                pawn.Teleport(null, null, Vec.UnitZ * 420);
                Notice(p, "命中 · 可连劈其他目标", .8);
            }
            else pawn.Teleport(null, null, dash);
        }
    }
}
