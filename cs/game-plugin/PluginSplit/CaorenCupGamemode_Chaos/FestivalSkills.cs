using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Entities;
using CounterStrikeSharp.API.Modules.Utils;
using Vec = System.Numerics.Vector3;

namespace CaorenCup.Gamemodes.Chaos;

// One synchronous pass of the preview loop. Never retain entities or reuse a
// preview snapshot for a build command: the C4 may have moved in the meantime.
internal sealed class BoardExclusions(Func<List<Vec>> read)
{
    private List<Vec>? origins;

    internal bool Blocks(Vec point, Vec side, Vec forward, int width, bool half)
    {
        foreach (var origin in origins ??= read())
        {
            var offset = origin - point;
            if (Math.Abs(Vec.Dot(side, offset)) < width / 2 + 16 && Math.Abs(Vec.Dot(forward, offset)) < 24 &&
                offset.Z >= -24 && offset.Z <= (half ? 42 : 96) + 12) return true;
        }
        return false;
    }
}

public sealed partial class ChaosPlugin
{
    private const string FallbackWall = "models/props/de_dust/hr_dust/dust_crates/dust_crate_style_01_32x32x64.vmdl";
    private const string FullWall = "models/caoren/chaos/barricade_full.vmdl";
    private const string HalfWall = "models/caoren/chaos/barricade_half.vmdl";
    private static bool HasWallModels() => new[] { FullWall, HalfWall }.All(path =>
        File.Exists(Path.Combine(Server.GameDirectory, "csgo", path + "_c")));
    private void RegisterSkills()
    {
        RegisterListener<Listeners.OnServerPrecacheResources>(manifest =>
        {
            if (!HasWallModels()) { manifest.AddResource(FallbackWall); return; }
            manifest.AddResource(FullWall);
            manifest.AddResource(HalfWall);
        });
        AddCommandListener("css_rbcast", (p, cmd) =>
        {
            if (p == null || cmd.ArgCount < 2 || !int.TryParse(cmd.GetArg(1), out var slot) ||
                slot is < 1 or > 3) return HookResult.Continue;
            if (Game == 29 && _context?.Playing == true)
            {
                foreach (var module in _modules) module.Skill(p, slot);
                return HookResult.Handled;
            }
            if (_festival?.Id is not (14 or 15)) return HookResult.Continue;
            _festival.Skill(p, slot);
            return HookResult.Handled;
        });
        RegisterEventHandler<EventBulletImpact>((e, _) =>
        {
            if (_festival is { Id: 15 } festival && e.Userid is { IsValid: true, PawnIsAlive: true } shooter)
                festival.BoardImpact(shooter, new(e.X, e.Y, e.Z));
            return HookResult.Continue;
        });
        AddCommand("css_ticket", "使用诱饵门票", (p, _) => { if (p != null && _festival?.Id == 14) _festival.Skill(p, 1); });
        AddCommand("css_build", "施工：1 预览或确认，2 切换，3 取消", (p, cmd) =>
        {
            if (p == null || _festival?.Id != 15) return;
            if (cmd.ArgCount < 2) _festival.Skill(p, 1);
            else if (int.TryParse(cmd.GetArg(1), out var slot) && slot is >= 1 and <= 3) _festival.Skill(p, slot);
            else ChaosChat.Reply(p, "/build 1 预览或确认，/build 2 切换，/build 3 取消。");
        });
        RegisterEventHandler<EventDecoyStarted>((e, _) =>
        {
            if (_festival?.Id == 14 && e.Userid is { } p) _festival.Ticket(p, new(e.X, e.Y, e.Z));
            return HookResult.Continue;
        });
    }

    private sealed partial class Festival
    {
        private readonly List<Board> boards = [];
        private sealed class Board(uint owner, double expires, Vec point, int hp)
        {
            public uint Owner = owner;
            public double Expires = expires;
            public Vec Point = point;
            public int Health = hp;
            public readonly Dictionary<uint, int> NativeHits = [];
            public int Initial = hp;
            public float Height = hp == 500 ? 96 : 42;
            public bool Custom;
            public int DamageLevel = -1;
            public bool Raised, AxisChecked;
            public double Started = expires - 12;
            public Vec Rotation, Forward;
            public List<CDynamicProp> Parts = [];
            public void Remove()
            {
                foreach (var part in Parts) if (part.IsValid) part.Remove();
                Parts.Clear();
            }
        }
        private static Vec Aim(CCSPlayerPawn pawn)
        {
            float pitch = pawn.EyeAngles.X * MathF.PI / 180;
            return Facing(pawn) * MathF.Cos(pitch) - Vec.UnitZ * MathF.Sin(pitch);
        }
        private static Vec Eye(CCSPlayerController p) => Position(p) + Vec.UnitZ * p.PlayerPawn.Value!.ViewOffset.Z;
        private void Gaze(CCSPlayerController p, Motion m, ulong buttons, double now, double dt, CCSPlayerController[] players)
        {
            var pawn = p.PlayerPawn.Value!;
            if (m.Controlled)
            {
                pawn.WeaponServices!.As<CCSPlayer_WeaponServices>().NextAttack = Server.CurrentTime + .1f;
                bool pressed = (buttons & 2) != 0;
                if (pressed && !m.Jumping) m.Jumps++;
                m.Jumping = pressed;
                if (m.Jumps < 6 && now < m.Until)
                {
                    if (pawn.IsDefusing) pawn.IsDefusing = false;
                    return;
                }
                m.Controlled = false;
                Lock(pawn, false);
                if (lives.TryGetValue(p.EntityHandle.Raw, out var life))
                {
                    var home = life.Home;
                    if (!Free(pawn, home))
                        home = lives.Values.Select(s => s.Home).Where(pos => Vec.Distance(pos, life.Home) < 600 && Free(pawn, pos)).DefaultIfEmpty(home).First();
                    pawn.Teleport(home, null, Vec.Zero);
                    life.Protect = now + 10;
                    pawn.TakesDamage = false;
                    m.Shield = true;
                }
                Notice(p, "已挣脱并归位 · 移动或攻击解除保护");
                m.Immune = now + 5;
                if (motion.TryGetValue(m.Controller, out var owner)) owner.Until = now + 3;
                return;
            }
            if (m.Shield && (now >= lives[p.EntityHandle.Raw].Protect || (buttons & 3609) != 0))
            {
                m.Shield = false;
                lives[p.EntityHandle.Raw].Protect = 0;
                pawn.TakesDamage = true;
            }
            var active = pawn.WeaponServices?.ActiveWeapon.Value?.DesignerName;
            if (now < m.Until || (active?.StartsWith("weapon_knife") != true && active != "weapon_bayonet") ||
                motion.Values.Any(other => other.Controlled && other.Controller == p.EntityHandle.Raw))
            { m.Target = 0; m.Focus = 0; return; }
            var from = Eye(p);
            var direction = Aim(pawn);
            CCSPlayerController? target = null;
            bool headHit = false;
            float nearest = 1200;
            foreach (var enemy in players)
            {
                if (!enemy.PawnIsAlive || enemy.TeamNum == p.TeamNum || State(enemy).Controlled || State(enemy).Immune > now) continue;
                var other = enemy.PlayerPawn.Value!;
                var head = Eye(enemy);
                float along = Vec.Dot(head - from, direction);
                if (along <= 0 || along > nearest) continue;
                var body = Position(enemy) + Vec.UnitZ * 10;
                var radius = Vec.Cross(direction, head - from).Length();
                bool headAligned = radius <= 8;
                // Closest visible point on the vertical body segment, not a sphere through a wall.
                var horizontal = new Vec(direction.X, direction.Y, 0);
                float depth = Vec.Dot(body - from, horizontal) / Math.Max(.0001f, horizontal.LengthSquared());
                body.Z = Math.Clamp(from.Z + direction.Z * depth, body.Z, Math.Max(body.Z, head.Z - 8));
                var point = headAligned ? head : body;
                if (Vec.Cross(direction, point - from).Length() > 14 || !Clear(from, point, pawn, other) ||
                    CaorenCupSmokeCoverage.Obscures(Native(from), Native(point))) continue;
                target = enemy;
                nearest = along;
                headHit = headAligned;
            }
            if (target == null) { m.Target = 0; m.Focus = 0; return; }
            if (m.Target != target.EntityHandle.Raw)
            {
                m.Target = target.EntityHandle.Raw;
                m.Focus = 0;
                return;
            }
            m.Focus = CarnivalRules.Focus(m.Focus, dt, headHit);
            if (m.Focus < CarnivalRules.GazeSeconds) return;
            m.Focus = 0;
            Notice(p, "控制成功 · 可切枪行动");
            Notice(target, "被控制 · 连按 6 次跳跃挣脱并回出生点");
            var victim = target.PlayerPawn.Value!;
            var t = State(target);
            Credits.Evidence.Add(p, "control");
            Credits.Evidence.Add(target, "controlled");
            Credits.Bonus(p, 30, "控制敌人");
            t.Controlled = true;
            t.Controller = p.EntityHandle.Raw;
            t.Jumps = 0;
            t.Jumping = ((ulong)target.Buttons & 2) != 0;
            t.Until = now + 6;
            m.Until = now + 9;
            m.Target = 0;
            foreach (var h in victim.WeaponServices!.MyWeapons.ToArray())
                if (h.Value is { DesignerName: "weapon_c4" } bomb)
                    victim.ItemServices!.As<CCSPlayer_ItemServices>().DropActivePlayerWeapon(bomb);
            Lock(victim, true);
            Stroke(from, Eye(target), System.Drawing.Color.MediumPurple, 3, now + .4);
            MarkGaze(target, from, t.Until);
        }
        public void Ticket(CCSPlayerController p, Vec pos)
        {
            if (recall || !timer.IsRunning || !p.PawnIsAlive) return;
            var m = State(p);
            m.PendingPoint = pos;
            m.Activate = Now + .3;
            Notice(p, "诱饵已生效 · 正在检查落点", .3);
        }
        private bool Walkable(Vec point)
        {
            foreach (var surface in mapData.Navigation)
                if (surface.Contains(point)) return true;
            return false;
        }
        private Vec? Destination(CCSPlayerPawn pawn, Vec point)
        {
            for (int i = 0; i <= 8; i++)
            {
                var probe = point + (i == 0 ? Vec.Zero : new Vec(MathF.Cos(i * MathF.PI / 4), MathF.Sin(i * MathF.PI / 4), 0) * 36) + Vec.UnitZ * 12;
                var trace = Trace.TraceEndShape(Native(probe), Native(probe - Vec.UnitZ * 32), pawn, new TraceOptions { InteractsWith = Masks.PlayerSolid });
                if (trace.IsAllSolid || trace.Fraction >= 1 || trace.HitEntity()?.DesignerName == "player") continue;
                var pos = probe - Vec.UnitZ * (32 * trace.Fraction - 1);
                if (Free(pawn, pos) && Walkable(pos) && Trace.TraceEndShape(Native(point + Vec.UnitZ * 8), Native(pos + Vec.UnitZ * 8), pawn).Fraction >= .99) return pos;
            }
            return null;
        }
        private void ClearTicket(Motion m)
        {
            foreach (var line in m.TicketLines)
            {
                if (lines.Remove(line)) line.Handle.Value?.Remove();
            }
            m.TicketLines.Clear();
        }
        private void Travel(CCSPlayerController p, Motion m, double now)
        {
            var pawn = p.PlayerPawn.Value!;
            if (!m.Casting && m.Activate > 0 && now >= m.Activate)
            {
                m.Activate = 0;
                if (Destination(pawn, m.PendingPoint) is { } valid)
                {
                    m.Point = valid;
                    Notice(p, "门票已建立 · 8 秒内按技能 1 或 /ticket");
                    m.Expires = now + 8;
                    ClearTicket(m);
                    int start = lines.Count;
                    var basePoint = m.Point + Vec.UnitZ * 3;
                    Ring(basePoint, 23, System.Drawing.Color.Gold, 8, reader: p.EntityHandle.Raw);
                    Ring(basePoint, 23, System.Drawing.Color.Cyan, 8, teamOnly: p.TeamNum, except: p.EntityHandle.Raw);
                    Ring(basePoint, 23, System.Drawing.Color.Orchid, 8, teamOnly: 5 - p.TeamNum);
                    Stroke(basePoint + Vec.UnitZ * 22, basePoint + Vec.UnitZ * 34, System.Drawing.Color.Gold, 7, now + 8, p.EntityHandle.Raw);
                    m.TicketLines.AddRange(lines.Skip(start));
                }
                else Notice(p, "诱饵附近无安全落点，未建立新门票");
            }
            if (!m.Casting)
            {
                if (m.Expires > 0 && now >= m.Expires)
                {
                    ClearTicket(m);
                    m.Expires = 0;
                    Notice(p, "门票已过期 · 重新投掷诱饵");
                }
                return;
            }
            pawn.WeaponServices!.As<CCSPlayer_WeaponServices>().NextAttack = Server.CurrentTime + .1f;
            if (now < m.Until) return;
            Lock(pawn, false);
            m.Casting = false;
            if (now < m.Expires && Destination(pawn, m.Point) is { } destination)
            {
                Ring(destination + Vec.UnitZ * 2, 42, System.Drawing.Color.Gold, .25);
                pawn.Teleport(destination, null, Vec.Zero);
                Credits.Evidence.Add(p, "ticket");
                Notice(p, "传送成功 · 门票已使用");
                ClearTicket(m);
                m.Expires = 0;
            }
            else Notice(p, now >= m.Expires ? "门票已经过期。" : "附近没有安全落点，门票保留。");
        }
        private static bool Occupied(Vec point, Vec forward, bool half)
        {
            var side = new Vec(forward.Y, -forward.X, 0);
            float padding = 16 * (Math.Abs(forward.X) + Math.Abs(forward.Y)) + 1;
            foreach (var player in Players())
            {
                if (!player.PawnIsAlive) continue;
                var delta = Position(player) - point;
                if (CarnivalRules.InsideBoard(Vec.Dot(side, delta), Vec.Dot(forward, delta), delta.Z, half, padding))
                    return true;
            }
            return false;
        }

        private static List<Vec> ReadBoardExclusions()
        {
            var origins = new List<Vec>();
            // Same substring matching as CSS FindAllEntitiesByDesignerName, but
            // inspect each identity once rather than walking the map four times.
            for (CEntityIdentity? entry = new(EntitySystem.FirstActiveEntity);
                 entry != null && entry.Handle != IntPtr.Zero; entry = entry.Next)
            {
                var name = entry.DesignerName;
                if (name == null) continue;
                bool fixedPoint = name.Contains("info_player_terrorist") ||
                    name.Contains("info_player_counterterrorist") || name.Contains("planted_c4");
                if (!fixedPoint && !name.Contains("weapon_c4")) continue;
                var entity = entry.EntityInstance.As<CBaseEntity>();
                if (!fixedPoint && entity.OwnerEntity.IsValid) continue;
                if (entity.AbsOrigin is { } o) origins.Add(new(o.X, o.Y, o.Z));
            }
            return origins;
        }

        private static Vec? Site(CCSPlayerController p, bool half, out string failure, Motion? preview = null,
            BoardExclusions? batch = null)
        {
            var pawn = p.PlayerPawn.Value!;
            var eye = Eye(p);
            var aim = Aim(pawn);
            var ray = Trace.TraceEndShape(Native(eye), Native(eye + aim * 500), pawn, new TraceOptions { InteractsWith = Masks.PlayerSolid });
            failure = "超出 500 距离 · 请瞄准近处地面";
            if (ray.Fraction >= 1) return null;
            failure = "被玩家或障碍挡住";
            if (ray.IsAllSolid || ray.HitEntity()?.DesignerName is "player" or "prop_dynamic_override") return null;
            var point = eye + aim * (500 * ray.Fraction) + Vec.UnitZ;
            var forward = Facing(pawn);
            if (preview != null)
            {
                failure = "瞄准已变化 · 请按新预览确认";
                var delta = point - preview.PreviewPoint;
                if (!preview.SiteValid || delta.X * delta.X + delta.Y * delta.Y > 9 ||
                    Vec.Dot(preview.PreviewForward, forward) < .999f ||
                    Vec.Distance(eye, preview.PreviewPoint) > 500) return null;
                // Recheck support, clearance and players at the visualized pose,
                // not a new pose that only happens to be close to the ghost.
                point.X = preview.PreviewPoint.X;
                point.Y = preview.PreviewPoint.Y;
                forward = preview.PreviewForward;
            }
            var side = new Vec(forward.Y, -forward.X, 0);
            int width = half ? 200 : 160;
            // Support a stair or ramp without letting the bottom intersect the higher end.
            failure = "地面支撑不足或高差过大";
            float low = float.MaxValue, high = float.MinValue;
            for (int x = -width / 2 + 4; x < width / 2; x += 8)
            {
                var sample = point + side * x;
                var floor = Trace.TraceEndShape(Native(sample + Vec.UnitZ * 18), Native(sample - Vec.UnitZ * 20), pawn,
                    new TraceOptions { InteractsWith = Masks.PlayerSolid });
                if (floor.IsAllSolid || floor.Fraction >= 1 || floor.HitEntity()?.DesignerName is "player" or "prop_dynamic_override") return null;
                float z = sample.Z + 18 - 38 * floor.Fraction;
                low = Math.Min(low, z);
                high = Math.Max(high, z);
            }
            if (high - low > 18) return null;
            point.Z = high + 1;
            if (preview != null && Math.Abs(preview.PreviewPoint.Z - point.Z) > .1f) return null;
            failure = "挡板范围内有人";
            if (Occupied(point, forward, half)) return null;
            failure = "空间不足 · 请避开墙面或障碍";
            for (int x = -width / 2 + 4; x < width / 2; x += 8)
            {
                var sample = point + side * x;
                var hull = Trace.TraceHullShape(Native(sample), Native(sample + Vec.UnitZ), new Vector(-5, -5, 0), new Vector(5, 5, half ? 42 : 96), null, new TraceOptions { InteractsWith = Masks.PlayerSolid });
                if (hull.IsAllSolid || hull.Fraction < 1) return null;
            }
            failure = "不能覆盖出生点或炸弹";
            var exclusions = batch ?? new BoardExclusions(ReadBoardExclusions);
            if (exclusions.Blocks(point, side, forward, width, half)) return null;
            failure = "";
            return point;
        }
        public void Skill(CCSPlayerController p, int slot)
        {
            if (slot is < 1 or > 3) return;
            if (!timer.IsRunning || recall || finished || !p.PawnIsAlive)
            {
                ChaosChat.Reply(p, !p.PawnIsAlive ? "存活时才能使用技能。" : "准备、暂停、归位或结算期间暂不能使用技能。");
                return;
            }
            var m = State(p);
            var pawn = p.PlayerPawn.Value!;
            if (id == 14)
            {
                if (slot != 1) { Notice(p, "请使用第一技能键或 /ticket"); return; }
                if (m.Casting) { Notice(p, "正在传送", .35); return; }
                if (Now + .35 >= m.Expires)
                {
                    Notice(p, m.Activate > 0 ? "正在检查落点" : m.Expires > 0 ?
                        "剩余时间不足，重新投掷诱饵" : "先投掷诱饵，待生效后再传送");
                    return;
                }
                feedback.Remove(p.EntityHandle.Raw);
                m.Casting = true;
                m.Until = Now + .35;
                Lock(pawn, true);
                pawn.TakesDamage = true;
                return;
            }
            if (id != 15) return;
            if (slot == 3)
            {
                Notice(p, m.Preview ? "预览已取消 · 不消耗冷却" : "当前没有预览");
                m.Preview = false;
                ClearPreview(m);
                return;
            }
            if (slot == 2)
            {
                m.Half = !m.Half;
                Notice(p, m.Half ? "半身挡板 · 350 HP" : "完整挡板 · 500 HP");
                if (m.Preview) Preview(p, m);
                return;
            }
            var old = boards.FirstOrDefault(b => b.Owner == p.EntityHandle.Raw);
            var eye = Eye(p);
            var hit = Trace.TraceEndShape(Native(eye), Native(eye + Aim(pawn) * 500), pawn).HitEntity();
            if (!m.Preview && old != null && old.Parts.Any(part => part.IsValid && part.EntityHandle.Raw == hit?.EntityHandle.Raw))
            {
                old.Remove();
                boards.Remove(old);
                Notice(p, "已拆除 · 原冷却不变");
                return;
            }
            if (Now < m.Until) { Notice(p, $"施工冷却 {m.Until - Now:F1} 秒", .6); return; }
            if (!m.Preview)
            {
                m.Preview = true;
                Preview(p, m);
                return;
            }
            if (Site(p, m.Half, out var reason, m) is not { } point)
            {
                Preview(p, m);
                Notice(p, m.SiteValid ? reason : m.SiteFailure, .8);
                return;
            }
            var board = new Board(p.EntityHandle.Raw, Now + 12, point, m.Half ? 350 : 500);
            var forward = board.Forward = m.PreviewForward;
            var side = new Vec(forward.Y, -forward.X, 0);
            try
            {
                board.Custom = HasWallModels();
                float yaw = MathF.Atan2(forward.Y, forward.X) * 180 / MathF.PI;
                board.Rotation = new(0, yaw, 0);
                int columns = board.Custom ? 1 : m.Half ? 6 : 5;
                for (int i = 0; i < columns; i++)
                    for (int row = 0; row < (board.Custom || m.Half ? 1 : 3); row++)
                    {
                        var part = Utilities.CreateEntityByName<CDynamicProp>("prop_dynamic_override") ?? throw new InvalidOperationException("挡板创建失败");
                        board.Parts.Add(part);
                        using var args = new CEntityKeyValues();
                        args.SetString("model", board.Custom ? (m.Half ? HalfWall : FullWall) : FallbackWall);
                        args.SetInt("solid", 6);
                        part.DispatchSpawn(args);
                        if (board.Custom)
                        {
                            var hull = part.Collision;
                            float widthX = hull.Maxs.X - hull.Mins.X;
                            float widthY = hull.Maxs.Y - hull.Mins.Y;
                            // A square or uninitialized bound cannot tell us which axis is long.
                            // Both current cooked barricades were observed turned by 90 degrees.
                            float placedYaw = Math.Abs(widthX - widthY) < 1 ? yaw + 90 :
                                CarnivalRules.BoardYaw(yaw, widthX, widthY);
                            board.Rotation = new(0, placedYaw, 0);
                        }
                        part.Teleport(point + side * ((i - (columns - 1) / 2f) * 32) + Vec.UnitZ * (board.Custom ? -board.Height : row * 32), board.Rotation, Vec.Zero);
                        part.Health = part.MaxHealth = board.Health;
                        part.TakesDamage = true;
                    }
            }
            catch { board.Remove(); throw; }
            if (old != null) { old.Remove(); boards.Remove(old); }
            Credits.Evidence.Add(p, "boards");
            boards.Add(board);
            ClearPreview(m);
            Notice(p, $"已建造{(m.Half ? "半身" : "完整")}挡板 · {board.Initial} HP");
            m.Preview = false;
            m.Until = Now + (live ? 15 : 5);
        }
        private string? BoardStatus(CCSPlayerController p)
        {
            if (boards.Count == 0) return null;
            var pawn = p.PlayerPawn.Value!;
            var eye = Eye(p);
            var hit = Trace.TraceEndShape(Native(eye), Native(eye + Aim(pawn) * 1800), pawn).HitEntity();
            if (hit == null) return null;
            var board = boards.FirstOrDefault(b => b.Parts.Any(part => part.IsValid && part.Index == hit.Index));
            return board == null ? null : $"挡板 {board.Health} HP · {board.Expires - Now:F1}s";
        }
        // Some prop models produce a bullet impact without TakeDamage. Require
        // an actual surface hit, then let native damage for this shot win.
        public void BoardImpact(CCSPlayerController shooter, Vec impact)
        {
            if (boards.Count == 0 || recall || finished) return;
            var pawn = shooter.PlayerPawn.Value!;
            if (pawn.WeaponServices?.ActiveWeapon.Value is not { IsValid: true } weapon ||
                !RoundInventory.IsFirearm(weapon.As<CEconEntity>().AttributeManager.Item.ItemDefinitionIndex)) return;
            var start = Eye(shooter);
            var delta = impact - start;
            if (delta.LengthSquared() < 1) return;
            var end = impact + Vec.Normalize(delta) * 4;
            var hit = Trace.TraceEndShape(Native(start), Native(end), pawn, new TraceOptions { InteractsWith = Masks.Shot });
            if (hit.HitEntity() is not { IsValid: true } part ||
                (1 - hit.Fraction) * Vec.Distance(start, end) > 9) return;
            var board = boards.FirstOrDefault(b => b.Parts.Any(x => x.IsValid && x.EntityHandle.Raw == part.EntityHandle.Raw));
            if (board == null) return;
            int tick = Server.TickCount;
            uint attacker = pawn.EntityHandle.Raw;
            int damage = weapon.As<CCSWeaponBase>().VData?.Damage ?? 0;
            Server.NextFrame(() =>
            {
                if (!boards.Contains(board) || board.NativeHits.GetValueOrDefault(attacker, -1) == tick) return;
                ApplyBoardHit(board, attacker, damage);
            });
        }
        private void ApplyBoardHit(Board board, uint attacker, float damage)
        {
            var previous = board.Health;
            board.Health = CarnivalRules.HitBoard(previous, damage);
            if (!Credits.Carnival && new CHandle<CCSPlayerController>(board.Owner).Value is { IsValid: true } owner &&
                new CHandle<CBaseEntity>(attacker).Value is { IsValid: true, DesignerName: "player" } source &&
                source.As<CCSPlayerPawn>().Controller.Value?.As<CCSPlayerController>() is { IsValid: true } shooter &&
                shooter.TeamNum != owner.TeamNum)
            {
                Credits.Evidence.Add(owner, "blocks", previous - Math.Max(0, board.Health));
                Credits.Honor.Block(owner, previous - Math.Max(0, board.Health));
            }
        }

        public bool DamageBoard(uint raw, uint attacker, float damage)
        {
            var board = boards.FirstOrDefault(b => b.Parts.Any(part => part.IsValid && part.EntityHandle.Raw == raw));
            if (board == null) return false;
            if (damage <= 0 || !float.IsFinite(damage)) return false;
            board.NativeHits[attacker] = Server.TickCount;
            ApplyBoardHit(board, attacker, damage);
            return true;
        }
        // Some imports expose unrotated local bounds. Once the panel has risen
        // enough, sample its actual collision on the two preview axes.
        private static bool CrossesBoard(CDynamicProp part, Vec center, Vec axis)
        {
            var ray = Trace.TraceEndShape(Native(center - axis * 14), Native(center + axis * 14), null,
                new TraceOptions { InteractsWith = Masks.PlayerSolid });
            return ray.HitEntity()?.EntityHandle.Raw == part.EntityHandle.Raw;
        }
        private static void VerifyAxis(Board board)
        {
            var part = board.Parts[0];
            var normal = board.Forward;
            var side = new Vec(normal.Y, -normal.X, 0);
            var center = board.Point + Vec.UnitZ * 8;
            if (CrossesBoard(part, center + side * 40, normal))
                board.AxisChecked = true;
            else if (CrossesBoard(part, center + normal * 40, side))
            {
                board.Rotation.Y += 90;
                board.AxisChecked = true;
            }
        }
        private void UpdateBoards()
        {
            foreach (var board in boards.ToArray())
            {
                foreach (var part in board.Parts)
                {
                    if (!part.IsValid) { board.Health = 0; break; }
                    board.Health -= part.MaxHealth - part.Health;
                    part.Health = part.MaxHealth;
                }
                if (board.Custom && !board.Raised && Occupied(board.Point, board.Forward, board.Initial == 350))
                {
                    board.Remove();
                    boards.Remove(board);
                    if (new CHandle<CCSPlayerController>(board.Owner).Value is { IsValid: true } owner)
                    {
                        State(owner).Until = 0;
                        Notice(owner, "有人进入施工区 · 已撤销并退还冷却");
                    }
                    continue;
                }
                if (Now < board.Expires && board.Health > 0)
                {
                    double age = Now - board.Started;
                    double left = board.Expires - Now;
                    if (board.Custom && (!board.Raised || left < .3))
                    {
                        if (!board.AxisChecked && age >= .15 && !board.Raised) VerifyAxis(board);
                        float fraction = (float)Math.Clamp(Math.Min(age, left) / .3, 0, 1);
                        board.Parts[0].Teleport(board.Point - Vec.UnitZ * (board.Height * (1 - fraction)), board.Rotation, Vec.Zero);
                        board.Raised = age >= .3;
                    }
                    int level = (int)Math.Clamp(Math.Ceiling(4d * board.Health / board.Initial), 1, 4);
                    if (left < 2 && ((int)(left * 8) & 1) != 0) level = 0;
                    if (level != board.DamageLevel)
                    {
                        board.DamageLevel = level;
                        var color = level switch
                        {
                            0 => System.Drawing.Color.Yellow,
                            1 => System.Drawing.Color.Red,
                            2 => System.Drawing.Color.OrangeRed,
                            3 => System.Drawing.Color.SandyBrown,
                            _ => board.Custom ? System.Drawing.Color.White : System.Drawing.Color.Orange
                        };
                        foreach (var part in board.Parts)
                        {
                            part.Render = color;
                            Utilities.SetStateChanged(part, "CBaseModelEntity", "m_clrRender");
                        }
                    }
                    continue;
                }
                if (board.Health <= 0) Ring(board.Point + Vec.UnitZ * 4, 28, System.Drawing.Color.DarkOrange, .3);
                board.Remove();
                boards.Remove(board);
            }
        }
        private void ClearBoards()
        {
            foreach (var b in boards) b.Remove();
            boards.Clear();
        }
    }
}
