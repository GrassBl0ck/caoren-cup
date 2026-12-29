using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CounterStrikeSharp.API.Modules.UserMessages;
using Vec = System.Numerics.Vector3;

namespace CaorenCup.Gamemodes.Chaos;

public sealed partial class ChaosPlugin
{
    private sealed partial class Festival
    {
        private readonly HashSet<uint> supplied = [];
        private int nextSupply;
        private double nextChange, last, glitchUntil;
        private int gear = 2, light;
        private bool black, warned;
        private readonly Dictionary<uint, Motion> motion = [];
        private readonly List<Print> prints = [];
        private record Print(uint Owner, byte Team, Vec Point, double Born)
        {
            public Vec Center, Direction;
            public CHandle<CBeam>? Mark, Opposing;
            public void Remove()
            {
                Mark?.Value?.Remove();
                Opposing?.Value?.Remove();
            }
        }
        private sealed class Motion
        {
            public List<Line> TicketLines = [];
            public Queue<(double Time, Vec Pos, Vec Velocity)> History = [];
            public double Bounce, Until, LastAttack, Speed;
            public double GroundAt = double.NegativeInfinity, JumpAt = double.NegativeInfinity;
            public double Focus, ImpulseUntil;
            public readonly HashSet<uint> AirHits = [];
            public Vec PreviewPoint, PreviewForward;
            public string SiteFailure = "";
            public readonly List<Line> PreviewLines = [];
            public Vec? Previous;
            public float Distance;
            public bool Punished, Frozen, Diving, Heavy, Controlled;
            public Vec Direction, PreviousKeys;
            public int Rescues, Jumps;

            public bool Left, Jumping, Shield, Casting, Preview, Half, SiteValid;
            public uint Controller, Target;
            public double Activate, Expires, Immune;
            public Vec PendingPoint, Point;
        }
        private Motion State(CCSPlayerController p)
        {
            if (!motion.TryGetValue(p.EntityHandle.Raw, out var m)) motion[p.EntityHandle.Raw] = m = new();
            return m;
        }
        private static void RestoreGrenades(CCSPlayerController p, Life state)
        {
            var services = p.PlayerPawn.Value!.WeaponServices!;
            foreach (var (type, count) in state.Grenades)
            {
                if (count <= 0) continue;
                if (!services.MyWeapons.Any(h => h.Value?.DesignerName == type))
                    p.GiveNamedItem(type);
                var item = services.MyWeapons.FirstOrDefault(h => h.Value?.DesignerName == type)?.Value;
                if (item?.As<CCSWeaponBase>().VData?.PrimaryAmmoType is { } slot && slot < services.Ammo.Length)
                    services.Ammo[slot] = (ushort)count;
            }
            if (state.Grenades.Count > 0) Utilities.SetStateChanged(p.PlayerPawn.Value!, "CBasePlayerPawn", "m_pWeaponServices");
        }
        private void Supply(CCSPlayerController p)
        {
            if (id is not (2 or 14)) return;
            var key = p.EntityHandle.Raw;
            if (allowances.ContainsKey(key)) return;
            var inventory = CaorenCupGrenadeSupply.Inventory(p.PlayerPawn.Value!);
            int[] amounts = id == 14 ? [0, 0, 0, 0, 0, 3] : [8, 4, 4, p.TeamNum == 2 ? 4 : 0, p.TeamNum == 3 ? 4 : 0, 0];
            for (int index = 0; index < amounts.Length; index++)
            {
                var type = CaorenCupGrenadeSupply.Types[index];
                for (int n = inventory.GetValueOrDefault(type); n < amounts[index]; n++)
                    if (!CaorenCupGrenadeSupply.TryGive(p, type)) break;
            }
            var current = CaorenCupGrenadeSupply.Inventory(p.PlayerPawn.Value!);
            allowances[key] = current.ToDictionary(pair => pair.Key, pair => Math.Max(0, pair.Value - inventory.GetValueOrDefault(pair.Key)));
            ResetAllowance(p);
        }
        private void Buy()
        {
            if (id is not (2 or 14) || Server.TickCount < nextSupply) return;
            var p = Players().FirstOrDefault(p => p.PawnIsAlive && !supplied.Contains(p.PlayerPawn.Raw));
            if (p == null) return;
            Supply(p);
            if (id == 2)
            {
                var pawn = p.PlayerPawn.Value!;
                RememberArmor(p);
                Health(pawn, 150);
                pawn.ArmorValue = 100;
                pawn.ItemServices!.As<CCSPlayer_ItemServices>().HasHelmet = true;
            }
            supplied.Add(p.PlayerPawn.Raw);
            nextSupply = Server.TickCount + 4;
        }
        private readonly HashSet<uint> blindViewers = [];
        private void SyncBlindness()
        {
            var joining = Utilities.GetPlayers().Where(p => p.IsValid && !p.IsHLTV && blindViewers.Add(p.PlayerPawn.Raw)).ToArray();
            if (joining.Length > 0) Fade(true, joining);
        }
        private void Fade(bool dark, CCSPlayerController[]? recipients = null)
        {
            using var msg = UserMessage.FromPartialName("CUserMessageFade");
            msg.SetUInt("duration", dark ? 51u : 77u);
            msg.SetUInt("hold_time", 0);
            msg.SetUInt("flags", dark ? 10u : 17u);
            msg.SetUInt("color", 0xff000000);
            msg.Send(new RecipientFilter(recipients ?? Utilities.GetPlayers().ToArray()));
            if (!dark) blindViewers.Clear();
        }
        private static Vector Native(Vec v) => new(v.X, v.Y, v.Z);
        private static bool Free(CCSPlayerPawn pawn, Vec pos)
        {
            var trace = Trace.TraceHullShape(Native(pos + Vec.UnitZ), Native(pos + 2 * Vec.UnitZ), new Vector(-16, -16, 0), new Vector(16, 16, 71), pawn, new TraceOptions { InteractsWith = Masks.PlayerSolid });
            return !trace.IsAllSolid && trace.Fraction >= 1;
        }
        private static Vec? RewindPoint(CCSPlayerPawn pawn, Vec position)
        {
            if (Free(pawn, position)) return position;
            var options = new TraceOptions { InteractsWith = Masks.PlayerSolid, InteractsExclude = Contents.Player | Contents.Npc };
            for (int i = 0; i < 8; i++)
            {
                float angle = MathF.Tau * i / 8;
                var offset = new Vec(MathF.Cos(angle), MathF.Sin(angle), 0) * 38;
                var point = position + offset;
                if (!Free(pawn, point)) continue;
                var ray = Trace.TraceHullShape(Native(position + Vec.UnitZ), Native(point + Vec.UnitZ),
                    new Vector(-12, -12, 0), new Vector(12, 12, 64), pawn, options);
                if (!ray.IsAllSolid && ray.Fraction >= 1) return point;
            }
            return null;
        }
        private static bool Supported(CCSPlayerPawn pawn, Vec position)
        {
            var floor = Trace.TraceHullShape(Native(position + Vec.UnitZ), Native(position - Vec.UnitZ * 4),
                new Vector(-12, -12, 0), new Vector(12, 12, 1), pawn, new TraceOptions { InteractsWith = Masks.PlayerSolid });
            return !floor.IsAllSolid && floor.Fraction < 1 && floor.HitEntity()?.DesignerName != "player";
        }

        private static bool ClearHull(CCSPlayerPawn pawn, Vec from, Vec to)
        {
            var trace = Trace.TraceHullShape(Native(from + Vec.UnitZ), Native(to + Vec.UnitZ),
                new Vector(-15, -15, 0), new Vector(15, 15, 70), pawn, new TraceOptions { InteractsWith = Masks.PlayerSolid });
            return !trace.IsAllSolid && trace.Fraction >= .999f;
        }

        private static string SkillKey(CCSPlayerController p, int slot, string fallback)
        {
            var keys = RandomSkillKeyDirectory.Read(p.SteamID);
            string? key = slot switch { 1 => keys.First, 2 => keys.Second, _ => keys.Third };
            return string.IsNullOrEmpty(key) ? fallback : key;
        }
        private void Mechanics(CCSPlayerController[] players, double now)
        {
            if (id == 16) RestoreTransfers();
            if (id == 15) UpdateBoards();
            if (Server.TickCount % 8 == 0) signals.Clear();
            double dt = Math.Clamp(now - last, 0, .1);
            last = now;
            if (nextChange == 0)
                nextChange = now + (id switch
                {
                    9 => CarnivalRules.RewindInterval(Random.Shared.NextDouble()),
                    3 => CarnivalRules.LightDuration(0, Random.Shared.NextDouble()),
                    _ => 5
                });
            bool change = now >= nextChange;
            double rewind = change && id == 9 ? CarnivalRules.RewindAge(Random.Shared.NextDouble()) : 0;
            decimal[] rates = [.5m, .75m, 1, 1.5m, 2, 2.5m];
            if (!warned && now >= nextChange - .5 && (id == 10 || id == 6 && !black))
            {
                warned = true;
                CaorenCupAudioAccess.Play("menu.click");
            }
            if (change)
            {
                warned = false;
                if (id == 10)
                {
                    gear = CarnivalRules.NextGear(gear, Random.Shared);
                    Set("host_timescale", rates[gear]);
                    nextChange = now + 5 + 5 * Random.Shared.NextDouble();
                }
                if (id == 9) { nextChange = now + CarnivalRules.RewindInterval(Random.Shared.NextDouble()); glitchUntil = now + .24; }
                if (id == 6)
                {
                    black = !black;
                    if (!black) Fade(false);
                    nextChange = now + (black ? 1.5 : 4) * (1 + Random.Shared.NextDouble());
                }
                if (id == 3)
                {
                    light = (light + 1) % 3;
                    if (light == 0)
                    {
                        ReleaseRedLocks();
                        if (live)
                            foreach (var alive in players.Where(x => x.PawnIsAlive))
                                Credits.Evidence.Add(alive, "lights");
                    }
                    foreach (var viewer in players.Where(v => !v.IsBot && v.PawnIsAlive))
                        viewer.PrintToCenter(light switch { 0 => "绿灯 · 解冻通行", 1 => "黄灯 · 2 秒后停步停火", _ => "红灯 · 停步停火" });
                    CaorenCupAudioAccess.Play("menu.click");
                    nextChange = now + CarnivalRules.LightDuration(light, Random.Shared.NextDouble());
                    redAt = now;
                }
            }
            if (black) SyncBlindness();
            prints.RemoveAll(f => now - f.Born > 5.6);
            if (id == 13) UpdatePrints(now);
            BoardExclusions? previewBatch = null;
            foreach (var p in players.Where(p => p.PawnIsAlive))
            {
                var pawn = p.PlayerPawn.Value!;
                var m = State(p);
                var pos = Position(p);
                var v = pawn.AbsVelocity;
                Vec speed = new(v.X, v.Y, v.Z);
                ulong buttons = (ulong)p.Buttons;
                bool ground = (pawn.Flags & 1) != 0;
                if (!ground && id is 8 or 13 && Math.Abs(speed.Z) < 2 && pawn.MoveType == MoveType_t.MOVETYPE_WALK)
                {
                    var floor = Trace.TraceHullShape(Native(pos + Vec.UnitZ), Native(pos - Vec.UnitZ * 2),
                        new Vector(-12, -12, 0), new Vector(12, 12, 1), pawn, new TraceOptions { InteractsWith = Masks.PlayerSolid });
                    ground = !floor.IsAllSolid && floor.Fraction < 1;
                }
                bool moving = (buttons & 1560) != 0;
                bool attack = RedAttack(pawn, p.Buttons);
                if (id == 11) Gaze(p, m, buttons, now, dt, players);
                if (id == 15 && m.Preview && Server.TickCount % 8 == 0)
                    Preview(p, m, previewBatch ??= new BoardExclusions(ReadBoardExclusions));
                if (id == 14) Travel(p, m, now);
                if (id == 16)
                {
                    Cloak(p, m, now, moving, buttons);
                    if (outfits.TryGetValue(p.EntityHandle.Raw, out var outfit) && outfit.Active)
                        Credits.Evidence.Add(p, "cloakTime", dt);
                }
                if (id == 5 && Tiny(p))
                {
                    AdjustEye(pawn);
                    if (pawn.VelocityModifier != 1.6f) CaorenCupPlayerMovement.SetMultiplier(pawn, 1.6f);
                }
                if (id == 8) Drive(p, m, speed, ground, moving, dt, now);
                if (id == 12) Dive(p, m, speed, ground, buttons, now);
                if (id == 9)
                {
                    if (!ground || pawn.MoveType != MoveType_t.MOVETYPE_WALK)
                        m.History.Clear();
                    else
                    {
                        m.History.Enqueue((now, pos, speed));
                        while (m.History.TryPeek(out var sample) && now - sample.Time > (change ? rewind : 1.2))
                            m.History.Dequeue();
                        if (change && m.History.TryPeek(out var past) && now - past.Time >= rewind - .04 &&
                            now >= lives[p.EntityHandle.Raw].RespawnRequested + 2 &&
                            RewindPoint(pawn, past.Pos) is { } landing && Supported(pawn, landing) &&
                            ClearHull(pawn, pos, landing))
                        {
                            Stroke(pos + Vec.UnitZ * 6, pos + Vec.UnitZ * 62, System.Drawing.Color.SkyBlue, 12, now + .2);
                            pawn.Teleport(landing, null, new Vec(past.Velocity.X, past.Velocity.Y, 0));
                            m.History.Clear();
                            Credits.Evidence.Add(p, "rewinds");
                        }
                    }
                }
                if (id == 13)
                {
                    if (ground && moving && !pawn.IsWalking && (buttons & 4) == 0 && pawn.MoveType != MoveType_t.MOVETYPE_LADDER && m.Previous is { } from)
                    {
                        m.Distance += Math.Min(12, Vec.Distance(from, pos));
                        if (m.Distance >= 80)
                        {
                            m.Distance -= 80;
                            if (prints.Count(f => f.Owner == p.EntityHandle.Raw) >= 16)
                            {
                                int oldest = prints.FindIndex(f => f.Owner == p.EntityHandle.Raw);
                                prints[oldest].Remove();
                                prints.RemoveAt(oldest);
                            }
                            Footprint(p, m, pos, pos - from, now);
                        }
                    }
                    m.Previous = pos;
                    if (ground) m.GroundAt = now;
                    bool jump = (buttons & 2) != 0;
                    if (jump && !m.Jumping) m.JumpAt = now;
                    m.Jumping = jump;
                    // Accept a fresh jump just before takeoff or in its first two ticks.
                    // A held key is not a new request to chain launches.
                    bool requested = now - m.JumpAt < .12;
                    bool takeoff = requested && now - m.GroundAt <= .04 && speed.Z > 0;
                    if (prints.FirstOrDefault(f => CarnivalRules.CanBounce(now - f.Born, m.Bounce - now,
                        p.TeamNum != f.Team, requested, ground || takeoff && p.TeamNum == f.Team) &&
                        Vec.Distance(f.Point, pos) <= 30) is { } hit)
                    {
                        speed.Z = 550;
                        pawn.Teleport(null, null, speed);
                        hit.Remove();
                        prints.Remove(hit);
                        m.Bounce = now + .5;
                        m.JumpAt = double.NegativeInfinity;
                        if (hit.Team == p.TeamNum) Credits.Evidence.Add(p, "boost");
                        else
                        {
                            Credits.Evidence.Add(p, "controlled");
                            Credits.Evidence.Add(p, "trapped");
                            if (new CHandle<CCSPlayerController>(hit.Owner).Value is { IsValid: true } owner &&
                                owner.TeamNum == hit.Team)
                                Credits.Evidence.Add(owner, "trap");
                        }
                        Notice(p, hit.Team == p.TeamNum ? "借力成功 ↑" : "踩中敌方脚印 ↑", .7);
                        Ring(hit.Point + Vec.UnitZ * 2, 14, System.Drawing.Color.Cyan, .16);
                    }
                }
                if (id == 3)
                {
                    if (light == 0 && m.Punished)
                    {
                        Lock(pawn, false);
                        m.Punished = false;
                    }
                    if (light != 2 || !m.Previous.HasValue) m.Previous = pos;
                    if (light == 2) RedLock(pawn);
                    var deliberate = moving && ground && now - redAt > .25 && now >= m.ImpulseUntil &&
                        m.Previous.HasValue && Vec.Distance(pos, m.Previous.Value) > 4 && speed.Length() > 20;
                    if (light == 2 && !m.Punished && ((attack && pawn.WeaponServices?.ActiveWeapon.Value?.DesignerName != "weapon_c4") || (buttons & 2) != 0 || deliberate))
                    {
                        Punish(pawn, m);
                    }
                }
                if (m.Frozen) pawn.WeaponServices!.As<CCSPlayer_WeaponServices>().NextAttack = Server.CurrentTime + .1f;
                if (!p.IsBot && Server.TickCount % 8 == 0)
                {
                    string signal = id switch
                    {
                        3 when m.Punished => $"红灯 · 违规冻结 · {nextChange - now:F1} 秒后绿灯解冻",
                        5 => Tiny(p) ? "小人 · 50 HP · 仅刀" : "正常体型 · 留意脚下",
                        6 when !black && nextChange - now <= .5 => "即将断电",
                        8 => $"车速 {speed.Length():F0} / 750 · 350 起可冲撞",
                        9 when now < glitchUntil => "▥  连接波动",
                        12 => m.Diving ? (m.Heavy ? "▼ 垂直重劈" : "↘ 定向轻劈") : "下落中 · 左键斜劈 / 右键直劈",
                        7 => m.Frozen ? "已冰封 · 等待队友射击解救" : "命中冰封队友即可解救",
                        11 when m.Controlled => $"连按跳跃挣脱 {m.Jumps}/6 · {Math.Ceiling(m.Until - now)}s",
                        11 when m.Shield => $"保护 {Math.Ceiling(lives[p.EntityHandle.Raw].Protect - now)}s",
                        11 when m.Target != 0 => $"注视 {Math.Min(100, (int)(m.Focus * 100 / CarnivalRules.GazeSeconds))}% · 头部 ×4",
                        11 when m.Until > now => $"冷却 {m.Until - now:F1}s",
                        11 => "持刀注视身体 0.4 秒 · 头部 0.1 秒",
                        13 => "青色按跳借力 · 橙色自动弹起",
                        14 when m.Casting => "传送中",
                        14 when m.Activate > 0 => "正在建立落点",
                        14 when m.Expires > now => $"[{SkillKey(p, 1, "/ticket")}] 门票 {m.Expires - now:F1}s",
                        14 => $"先投掷诱饵 · 生效后用 {SkillKey(p, 1, "/ticket")}",
                        15 when !m.Preview && BoardStatus(p) is { } status => status,
                        15 when m.Preview => (m.Half ? "半身 350" : "完整 500") + (m.SiteValid ?
                            $" · {SkillKey(p, 1, "/build 1")} 确认 · {SkillKey(p, 2, "/build 2")} 切换 · {SkillKey(p, 3, "/build 3")} 取消" :
                            " · " + m.SiteFailure),
                        15 when now < m.Until => $"施工冷却 {m.Until - now:F1}s",
                        15 => $"{(m.Half ? "半身 350" : "完整 500")} · {SkillKey(p, 1, "/build 1")} 预览 · {SkillKey(p, 2, "/build 2")} 切换",
                        16 when outfits.TryGetValue(p.EntityHandle.Raw, out var w) && w.Active =>
                            $"{(now - w.Started < .5 ? "渐隐中" : "已隐身")} · {8 - now + w.Started:F1}s · {(live ? $"租金 {w.Paid * 50}" : "免费")}",
                        16 when m.Until > now => $"隐身冷却 {m.Until - now:F1}s",
                        16 when live && p.InGameMoneyServices!.Account < 500 => "余额不足 500",
                        16 when outfits.TryGetValue(p.EntityHandle.Raw, out var outfit) && outfit.Walking > 0 => $"静步蓄能 {Math.Min(100, (int)((now - outfit.Walking) * 50))}%",
                        16 => "静步移动 2 秒隐身 · " + (live ? "每秒 $500" : "狂欢免费"),
                        3 => (light switch { 0 => "绿灯 · 通行", 1 => "黄灯 · 准备停下", _ => "红灯 · 停步停火" }) + $" {nextChange - now:F1}s",
                        4 => "×1.75 · 无限备弹，仍需换弹",
                        10 => $"×{rates[gear]} · 无限备弹，仍需换弹",
                        _ => ""
                    };
                    signals[p.EntityHandle.Raw] = id == 7 ? $"未冻 T {kills[2]} : CT {kills[3]} · {signal}" :
                        Timed(id) ? $"击杀 T {kills[2]} : CT {kills[3]} · {signal}" : signal;
                }
            }
        }
        private double redAt;
        private static bool RedAttack(CCSPlayerPawn pawn, PlayerButtons buttons)
        {
            string name = pawn.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? "";
            if (name == "weapon_c4") return false;
            return (buttons & PlayerButtons.Attack) != 0 || (buttons & PlayerButtons.Attack2) != 0 &&
                (name.StartsWith("weapon_knife") || CaorenCupGrenadeSupply.Types.Contains(name));
        }
        public void Pressed(CCSPlayerController p, PlayerButtons buttons)
        {
            if (!timer.IsRunning || recall || finished || !p.PawnIsAlive || !lives.TryGetValue(p.EntityHandle.Raw, out var life)) return;
            var pawn = p.PlayerPawn.Value!;
            var state = State(p);
            if (id == 13 && (buttons & PlayerButtons.Jump) != 0) state.JumpAt = Now;
            if (state.Controlled)
            {
                if (!state.Jumping && (buttons & PlayerButtons.Jump) != 0)
                {
                    state.Jumping = true;
                    state.Jumps++;
                }
                return;
            }
            bool attack = RedAttack(pawn, buttons);
            if (attack && life.Protect > 0)
            {
                life.Protect = 0;
                pawn.TakesDamage = true;
            }
            if (id == 16 && (attack || (buttons & PlayerButtons.Jump) != 0 && !QuietWalk(p, pawn) ||
                (buttons & PlayerButtons.Attack) != 0 && pawn.WeaponServices?.ActiveWeapon.Value?.DesignerName == "weapon_c4"))
                Reveal(p, state);
            if (id == 3 && light == 2 && (attack || (buttons & PlayerButtons.Jump) != 0)) Punish(pawn, state);
        }
        private readonly Dictionary<uint, (int Primary, int Secondary, int Deadline)> redLocks = [];
        private void ReleaseRedLocks()
        {
            foreach (var (raw, previous) in redLocks)
            {
                if (new CHandle<CBasePlayerWeapon>(raw).Value is not { IsValid: true } weapon) continue;
                if (weapon.NextPrimaryAttackTick == previous.Deadline)
                {
                    weapon.NextPrimaryAttackTick = previous.Primary;
                    Utilities.SetStateChanged(weapon, "CBasePlayerWeapon", "m_nNextPrimaryAttackTick");
                }
                if (weapon.NextSecondaryAttackTick == previous.Deadline)
                {
                    weapon.NextSecondaryAttackTick = previous.Secondary;
                    Utilities.SetStateChanged(weapon, "CBasePlayerWeapon", "m_nNextSecondaryAttackTick");
                }
            }
            redLocks.Clear();
        }
        private void RedLock(CCSPlayerPawn pawn)
        {
            if (pawn.WeaponServices?.ActiveWeapon.Value is not { } weapon || weapon.DesignerName == "weapon_c4") return;
            // Send one real deadline rather than moving the lock two ticks every frame.
            var until = Server.TickCount + (int)Math.Ceiling((nextChange - Now) / Server.TickInterval);
            uint raw = weapon.EntityHandle.Raw;
            if (!redLocks.TryGetValue(raw, out var saved))
                saved = (weapon.NextPrimaryAttackTick, weapon.NextSecondaryAttackTick, until);
            else if (until > saved.Deadline + 1) saved.Deadline = until;
            redLocks[raw] = saved;
            until = saved.Deadline;
            if (weapon.NextPrimaryAttackTick < until)
            {
                weapon.NextPrimaryAttackTick = until;
                Utilities.SetStateChanged(weapon, "CBasePlayerWeapon", "m_nNextPrimaryAttackTick");
            }
            if (weapon.NextSecondaryAttackTick < until &&
                (weapon.DesignerName.StartsWith("weapon_knife") || CaorenCupGrenadeSupply.Types.Contains(weapon.DesignerName)))
            {
                weapon.NextSecondaryAttackTick = until;
                Utilities.SetStateChanged(weapon, "CBasePlayerWeapon", "m_nNextSecondaryAttackTick");
            }
        }
        private void Punish(CCSPlayerPawn pawn, Motion state)
        {
            if (state.Punished) return;
            Health(pawn, Math.Max(1, pawn.Health * 4 / 5));
            Lock(pawn, true);
            pawn.TakesDamage = true;
            state.Punished = true;
            Credits.Evidence.Add(pawn.Controller.Value?.As<CCSPlayerController>(), "red");
            if (pawn.Controller.Value?.As<CCSPlayerController>() is { IsValid: true } player)
                Notice(player, "红灯违规 · 已扣血，绿灯自动解冻", Math.Min(1, nextChange - Now));
        }
    }
}
