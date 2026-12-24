using System.Drawing;
using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Events;
using CounterStrikeSharp.API.Modules.Utils;
using Vec = System.Numerics.Vector3;

namespace CaorenCup.Gamemodes.Chaos;

internal sealed partial class BombRound
{

    private sealed class Cloud(uint owner, double since, double duration)
    {
        internal readonly uint Owner = owner;
        internal readonly double Expires = since + duration;
        internal double Next = since + 1;
        // Only cells that really contained smoke before the HE can become safe gaps.
        internal readonly Dictionary<(int X, int Y, int Z), double> Occupied = [];
    }

    private sealed record Supply(uint Player, string Weapon, double Due, double Deadline);
    private readonly List<Supply> _supplies = [];
    private readonly Dictionary<uint, Cloud> _smokes = [];
    private readonly Dictionary<uint, double> _fires = [];
    private readonly List<(Vec At, double Time)> _bursts = [];
    private readonly List<CHandle<CHEGrenadeProjectile>> _grenades = [];
    private readonly HashSet<(int X, int Y, int Z)> _samples = [];

    internal override void Created(CEntityInstance entity)
    {
        if (!_closed && game == 34 && entity.DesignerName == "hegrenade_projectile")
            _grenades.Add(new(entity.EntityHandle.Raw));
    }

    private static (int X, int Y, int Z) Cell(Vec point) =>
        ((int)MathF.Floor(point.X / 12), (int)MathF.Floor(point.Y / 12), (int)MathF.Floor(point.Z / 12));

    private void BeforeBurst(CCSPlayerController[] players)
    {
        for (int i = _grenades.Count - 1; i >= 0; i--)
        {
            if (_grenades[i].Value is not { IsValid: true } he)
            {
                _grenades.RemoveAt(i);
                continue;
            }
            // Use the projectile clock instead of assuming the fuse has its stock value.
            if (he.DetonateTime <= 0 || he.DetonateTime - Server.CurrentTime > .15 || he.AbsOrigin == null) continue;
            _grenades.RemoveAt(i);
            if (_smokes.Count == 0) continue;
            var center = Point(he.AbsOrigin);
            _samples.Clear();
            foreach (var p in players)
            {
                if (p.PlayerPawn.Value?.AbsOrigin is not { } at) continue;
                var eye = Point(at) + Vec.UnitZ * 36;
                if (Vec.DistanceSquared(eye, center) > 480 * 480) continue;
                var cell = Cell(eye);
                for (int x = -4; x <= 4; x++)
                for (int y = -4; y <= 4; y++)
                    _samples.Add((cell.X + x, cell.Y + y, cell.Z));
            }
            foreach (var (raw, cloud) in _smokes)
            {
                if (new CHandle<CSmokeGrenadeProjectile>(raw).Value is not { IsValid: true, DidSmokeEffect: true } smoke)
                    continue;
                var source = Point(smoke.SmokeDetonationPos);
                foreach (var cell in _samples)
                {
                    var point = new Vec(cell.X * 12 + 6, cell.Y * 12 + 6, cell.Z * 12 + 6);
                    if (Vec.DistanceSquared(source, point) < 250 * 250 &&
                        CaorenCupNativeEngine.SmokeContains(smoke, Native(point)))
                        cloud.Occupied[cell] = Now;
                }
            }
        }
    }
    private readonly HashSet<(ulong, string)> _reissued = [];
    private double _sampleAt;
    private double _oxygenTick = 5;
    private double _restock = 5;
    private double _fireTick = 1;

    private void IssueGrenades(CCSPlayerController p)
    {
        Grant(p, "weapon_smokegrenade", game == 34 ? 2 : 1);
        if (game == 34) Grant(p, "weapon_hegrenade", 1);
        if (game == 20) Grant(p, p.TeamNum == 2 ? "weapon_molotov" : "weapon_incgrenade", 1);
    }

    private bool Grant(CCSPlayerController p, string weapon, int target)
    {
        if (p.PlayerPawn.Value is not { WeaponServices: { } inventory } pawn) return false;
        _issuing = true;
        try
        {
            int count = CaorenCupGrenadeSupply.CarryCounts(pawn, weapon).PerType;
            for (; count < target; count++)
            {
                if (!CaorenCupGrenadeSupply.TryGive(p, weapon, 8, 3)) return false;
                foreach (var h in inventory.MyWeapons)
                    if (h.Value is { IsValid: true } item && item.DesignerName == weapon)
                    {
                        _loans[h.Raw] = _loans.GetValueOrDefault(h.Raw) + 1;
                        break;
                    }
            }
            return true;
        }
        finally { _issuing = false; }
    }

    private void Thrown(CCSPlayerController p, string weapon)
    {
        if (!weapon.StartsWith("weapon_", StringComparison.Ordinal)) weapon = "weapon_" + weapon;
        if (p.PlayerPawn.Value?.WeaponServices is { } inventory)
            foreach (var handle in inventory.MyWeapons)
            {
                if (handle.Value?.DesignerName != weapon || !_loans.TryGetValue(handle.Raw, out int units)) continue;
                if (units <= 1) _loans.Remove(handle.Raw);
                else _loans[handle.Raw] = units - 1;
                break;
            }
        var id = (Identity(p), weapon);
        if (!BombRules.GrantRefill(game, weapon, _reissued.Contains(id))) return;
        if (game == 20) _reissued.Add(id);
        double due = Now + (game == 20 ? 25 : 0);
        _supplies.Add(new(Key(p), weapon, due, due + 1));
    }

    private void GrenadeEvent(GameEvent ev)
    {
        switch (ev)
        {
            case EventGrenadeThrown { Userid: { IsValid: true } p } thrown:
                Thrown(p, thrown.Weapon);
                break;
            case EventSmokegrenadeDetonate det when det.Entityid > 0:
                var smoke = Utilities.GetEntityFromIndex<CSmokeGrenadeProjectile>(det.Entityid);
                if (smoke is not { IsValid: true, DesignerName: "smokegrenade_projectile" }) return;
                uint id = smoke.EntityHandle.Raw;
                if (!_smokes.TryAdd(id, new(det.Userid is { IsValid: true } user ? Key(user) : 0, Now, game == 21 ? 6 : 12)))
                    return;
                if (game is 20 or 21)
                {
                    smoke.SmokeColor.X = game == 20 ? 170 : 30;
                    smoke.SmokeColor.Y = game == 20 ? 40 : 225;
                    smoke.SmokeColor.Z = game == 20 ? 255 : 90;
                    Utilities.SetStateChanged(smoke, "CSmokeGrenadeProjectile", "m_vSmokeColor");
                }
                break;
            case EventInfernoStartburn burn when game == 20 && burn.Entityid > 0:
                if (Utilities.GetEntityFromIndex<CInferno>(burn.Entityid) is { IsValid: true, DesignerName: "inferno" } fire)
                {
                    _fires[fire.EntityHandle.Raw] = Now + 10;
                    fire.Render = Color.LimeGreen;
                    Utilities.SetStateChanged(fire, "CBaseModelEntity", "m_clrRender");
                    FireRing(new(burn.X, burn.Y, burn.Z + 4));
                }
                break;
            case EventHegrenadeDetonate he when game == 34:
                _bursts.Add((new(he.X, he.Y, he.Z), Now));
                break;
        }
    }

    private bool InOxygen(CCSPlayerController p)
    {
        if (!Alive(p) || p.PlayerPawn.Value?.AbsOrigin is not { } origin) return false;
        var sample = Native(Point(origin) + Vec.UnitZ * 36);
        foreach (var (raw, cloud) in _smokes)
            if (Now < cloud.Expires && new CHandle<CSmokeGrenadeProjectile>(raw).Value is
                    { IsValid: true, DidSmokeEffect: true } smoke &&
                CaorenCupNativeEngine.SmokeContains(smoke, sample)) return true;
        return false;
    }

    private void TickClouds(CCSPlayerController[] players)
    {
        for (int i = _supplies.Count - 1; i >= 0; i--)
        {
            var supply = _supplies[i];
            if (Now < supply.Due) continue;
            if (Now >= supply.Deadline || Player(supply.Player) is not { } target || !Alive(target) ||
                Grant(target, supply.Weapon, 1)) _supplies.RemoveAt(i);
        }
        if (game == 34 && Now >= _restock)
        {
            _restock += 5;
            foreach (var p in players)
            {
                int held = CaorenCupGrenadeSupply.CarryCounts(p.PlayerPawn.Value!, "weapon_smokegrenade").PerType;
                if (held < 3) Grant(p, "weapon_smokegrenade", held + 1);
            }
        }
        if (_grenades.Count != 0) BeforeBurst(players);
        if (Now < _sampleAt) return;
        _sampleAt = Now + .1;
        if (game == 20 && Now >= _fireTick)
        {
            _fireTick += 1;
            foreach (var p in players)
                if (p.PlayerPawn.Value?.AbsOrigin is { } at && InFire(Point(at))) Heal(p, 25);
        }
        _bursts.RemoveAll(b => Now - b.Time > 2);
        bool oxygen = game == 34 && Now >= _oxygenTick;
        if (oxygen) _oxygenTick++;
        foreach (var p in players)
        {
            if (p.PlayerPawn.Value is not { Health: > 0, AbsOrigin: { } origin } pawn) continue;
            var at = Point(origin) + Vec.UnitZ * 36;
            var cell = Cell(at);
            int inside = 0;
            bool gap = false;
            foreach (var (raw, cloud) in _smokes)
            {
                if (Now > cloud.Expires + .1 ||
                    new CHandle<CSmokeGrenadeProjectile>(raw).Value is not { IsValid: true, DidSmokeEffect: true } smoke)
                    continue;
                if (CaorenCupNativeEngine.SmokeContains(smoke, Native(at)))
                {
                    inside++;
                    if (game == 34) cloud.Occupied[cell] = Now;
                    if (game == 21 && Now >= cloud.Next)
                        Heal(p, 15, Player(cloud.Owner));
                    if (game == 20 && Now >= cloud.Next)
                    {
                        Environmental(p, 20, Player(cloud.Owner));
                        break; // overlapping poison never stacks
                    }
                }
                else if (game == 34 && cloud.Occupied.TryGetValue(cell, out var occupied) &&
                         _bursts.Any(b => BombRules.Blasted(occupied, b.Time, Now, Vec.Distance(at, b.At))))
                    gap = true;
            }
            int delta = BombRules.OxygenDelta(inside, gap);
            if (game == 34 && _lives.TryGetValue(Key(p), out var state)) state.Oxygen = delta;
            if (!oxygen || !Alive(p)) continue;
            if (delta > 0) Heal(p, delta);
            else if (delta < 0) Environmental(p, -delta, null);
        }
        foreach (var (raw, cloud) in _smokes)
        {
            if (Now >= cloud.Next) cloud.Next++;
            if (Now < cloud.Expires) continue;
            if (new CHandle<CSmokeGrenadeProjectile>(raw).Value is { IsValid: true } smoke) smoke.Remove();
            _smokes.Remove(raw);
        }
        foreach (var (raw, end) in _fires)
        {
            var fire = new CHandle<CInferno>(raw).Value;
            if (Now < end && fire is { IsValid: true, InPostEffectTime: false }) continue;
            if (Now >= end && fire is { IsValid: true }) fire.Remove();
            _fires.Remove(raw);
        }
    }

    private bool InFire(Vec at)
    {
        foreach (var raw in _fires.Keys)
        {
            if (new CHandle<CInferno>(raw).Value is not { IsValid: true, InPostEffectTime: false } fire) continue;
            for (int i = 0; i < Math.Min(fire.FireCount, fire.FireIsBurning.Length); i++)
            {
                if (!fire.FireIsBurning[i]) continue;
                var delta = Point(fire.FirePositions[i]) - at;
                if (Math.Abs(delta.Z) < 48 && delta.X * delta.X + delta.Y * delta.Y <= 45 * 45) return true;
            }
        }
        return false;
    }

    private void Environmental(CCSPlayerController p, int amount, CCSPlayerController? owner)
    {
        if (!Alive(p)) return;
        var pawn = p.PlayerPawn.Value!;
        if (owner != null && owner.TeamNum != p.TeamNum) context.Hit(owner, pawn, amount);
        else if (pawn.Health <= amount) p.CommitSuicide(false, true);
        else SetHealth(pawn, pawn.Health - amount);
    }

    private void Heal(CCSPlayerController p, int amount, CCSPlayerController? healer = null)
    {
        if (p.PlayerPawn.Value is not { Health: > 0 } pawn || pawn.Health >= pawn.MaxHealth) return;
        int before = pawn.Health;
        SetHealth(pawn, before + amount);
        if (game != 21) return;
        if (_lives.TryGetValue(Key(p), out var s)) s.Flash = Now + .25;
        if (healer is { IsValid: true } && healer.TeamNum == p.TeamNum && healer.Slot != p.Slot)
            context.HealCredit(healer, p, before, pawn.Health);
    }

    private void ClearClouds()
    {
        foreach (var raw in _smokes.Keys)
            if (new CHandle<CSmokeGrenadeProjectile>(raw).Value is { IsValid: true } smoke) smoke.Remove();
        foreach (var raw in _fires.Keys)
            if (new CHandle<CInferno>(raw).Value is { IsValid: true } fire) fire.Remove();
        _smokes.Clear();
        _fires.Clear();
        _grenades.Clear();
        _samples.Clear();
    }
}
