using System.Drawing;
using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;
using Vec = System.Numerics.Vector3;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class CaorenCupRandomPlugin
{
    private sealed class Station(CDynamicProp prop, byte team, int level, float now, string owner)
    {
        public readonly CHandle<CDynamicProp> Handle = new(prop.EntityHandle.Raw);
        public readonly byte Team = team;
        public readonly string Owner = owner;
        public readonly int Radius = RandomOrdnance.Station(level).Radius;
        public readonly int Interval = RandomOrdnance.Station(level).Interval;
        public readonly float End = now + RandomOrdnance.Station(level).Duration;
        public float Next = now;
        public float Health = 200;
    }

    private sealed class Train(CCSPlayerController player, Vector start, long generation, float now)
    {
        public readonly CHandle<CCSPlayerController> Owner = new(player.EntityHandle.Raw);
        public readonly uint Pawn = player.PlayerPawn.Raw;
        public readonly long Generation = generation;
        public readonly float End = now + 4;
        public readonly SmokeTrainPath Path = new();
        public Vec Last = new(start.X, start.Y, start.Z);
        public float Sample = now;
    }

    private readonly List<Station> _stations = [];
    private readonly List<Train> _trains = [];
    private readonly List<(CHandle<CBeam> Handle, float Until)> _warnings = [];

    private bool DeployArsenal(CCSPlayerController player, int level)
    {
        if (player.PlayerPawn.Value is not { IsValid: true, AbsOrigin: { } feet } pawn) return false;
        var floor = Trace.TraceEndShape(new(feet.X, feet.Y, feet.Z + 6), new(feet.X, feet.Y, feet.Z - 12), pawn);
        if (floor.IsAllSolid || floor.Fraction >= 1 || floor.Normal.Z < .65f) return false;
        var prop = Utilities.CreateEntityByName<CDynamicProp>("prop_dynamic_override");
        if (prop is not { IsValid: true }) return false;
        try
        {
            using var keys = new CEntityKeyValues();
            keys.SetString("model", ReferenceWallModel);
            keys.SetInt("solid", 6);
            keys.SetFloat("modelscale", .4f);
            prop.DispatchSpawn(keys);
            prop.Teleport(floor.EndPos, new QAngle(0, pawn.EyeAngles.Y, 0), null);
            // A stationary supply box should be shootable without blocking its deployer.
            prop.Collision.CollisionGroup = (byte)CollisionGroup.COLLISION_GROUP_DEBRIS;
            prop.Health = prop.MaxHealth = 200;
            prop.TakesDamage = true;
            var station = new Station(prop, player.TeamNum, level, Server.CurrentTime, Capturing ? Id(player) : "");
            _stations.Add(station);
            Supply(station, prop);
            return true;
        }
        catch (Exception error)
        {
            _stations.RemoveAll(item => item.Handle.Raw == prop.EntityHandle.Raw);
            if (prop.IsValid) prop.Remove();
            Logger.LogWarning(error, "军火库部署失败");
            return false;
        }
    }

    private bool HitStation(CEntityInstance target, CTakeDamageInfo damage)
    {
        if (_stations.Count == 0) return false;
        foreach (var station in _stations)
        {
            if (station.Handle.Raw != target.EntityHandle.Raw) continue;
            var attacker = DamageAttacker(damage);
            if (Participant(attacker) && attacker!.TeamNum != station.Team && float.IsFinite(damage.Damage))
                station.Health -= Math.Max(0, damage.Damage);
            damage.Damage = 0;
            return true;
        }
        return false;
    }

    private void Supply(Station station, CDynamicProp prop)
    {
        station.Next = Server.CurrentTime + station.Interval;
        if (prop.AbsOrigin is not { } origin) return;
        var start = new Vector(origin.X, origin.Y, origin.Z + 16);
        foreach (var player in Utilities.GetPlayers())
        {
            if (!Participant(player) || !player.PawnIsAlive || player.TeamNum != station.Team ||
                player.PlayerPawn.Value is not { IsValid: true, AbsOrigin: { } feet } pawn ||
                Distance(feet, origin) > station.Radius) continue;
            var trace = Trace.TraceEndShape(start, new(feet.X, feet.Y, feet.Z + 36), prop);
            if (trace.IsAllSolid || trace.Fraction < .99f && trace.HitEntity()?.EntityHandle.Raw != pawn.EntityHandle.Raw) continue;
            var weapon = pawn.WeaponServices?.ActiveWeapon.Value;
            int ammo = weapon?.Clip1 ?? 0;
            FillClip(player);
            if (Capturing && station.Owner.Length > 0 && weapon != null) _match.Combat(station.Owner, "bullets", weapon.Clip1 - ammo, "arsenal");
            int grenades = TryGiveRandomGrenade(player, "weapon_hegrenade") ? 1 : 0;
            var secondary = System.Random.Shared.Next(4) switch
            {
                0 => "weapon_flashbang",
                1 => "weapon_smokegrenade",
                2 => "weapon_decoy",
                _ => station.Team == 2 ? "weapon_molotov" : "weapon_incgrenade"
            };
            if (TryGiveRandomGrenade(player, secondary)) grenades++;
            if (Capturing && station.Owner.Length > 0)
            {
                _match.Combat(station.Owner, "supplied", grenades, "arsenal");
                if (PlayingHuman(player) && Id(player) != station.Owner)
                    _match.Combat(station.Owner, "supplyTeam", grenades);
            }
        }
    }

    private void TickFieldSupport()
    {
        if (!IsRunning || !_match.RoundOpen) return;
        var now = Server.CurrentTime;
        for (int i = _stations.Count - 1; i >= 0; i--)
        {
            var station = _stations[i];
            var prop = station.Handle.Value;
            if (prop is not { IsValid: true } || now >= station.End || station.Health <= 0)
            {
                if (Capturing && station.Health <= 0 && station.Owner.Length > 0)
                    _match.Combat(station.Owner, "destroyed", card: "arsenal");
                _stations.RemoveAt(i);
                if (prop is { IsValid: true }) prop.Remove();
            }
            else if (now >= station.Next) Supply(station, prop);
        }
        for (int i = _trains.Count - 1; i >= 0; i--)
        {
            var train = _trains[i];
            if (now > train.End || train.Path.Done || train.Owner.Value is not { IsValid: true, PawnIsAlive: true } player ||
                player.PlayerPawn.Raw != train.Pawn || player.PlayerPawn.Value is not { AbsOrigin: { } at } pawn ||
                !_match.StillOwnsRefund(Id(player), "smoke_train", train.Generation))
            {
                _trains.RemoveAt(i);
                continue;
            }
            var position = new Vec(at.X, at.Y, at.Z);
            bool walking = pawn.MoveType == MoveType_t.MOVETYPE_WALK && (pawn.Flags & (uint)PlayerFlags.FL_ONGROUND) != 0 &&
                (player.Buttons & (PlayerButtons.Forward | PlayerButtons.Back | PlayerButtons.Moveleft | PlayerButtons.Moveright)) != 0;
            var traveled = Vec.Distance(position, train.Last);
            if (train.Path.Step(traveled, now - train.Sample, walking)) CreateSmoke(player, at, "smoke_train");
            train.Last = position;
            train.Sample = now;
        }
        for (int i = _warnings.Count - 1; i >= 0; i--)
        {
            var warning = _warnings[i];
            if (now < warning.Until) continue;
            _warnings.RemoveAt(i);
            if (warning.Handle.Value is { IsValid: true } beam) beam.Remove();
        }
    }

    private void ClearFieldSupport()
    {
        _trains.Clear();
        foreach (var station in _stations)
            if (station.Handle.Value is { IsValid: true } prop) prop.Remove();
        _stations.Clear();
        foreach (var warning in _warnings)
            if (warning.Handle.Value is { IsValid: true } beam) beam.Remove();
        _warnings.Clear();
    }

    // Danger warnings live at the impact site and never follow a hidden caster.
    private void WarnArea(Vector at, float radius, float duration, Color color, int arrows = 0)
    {
        var center = new Vec(at.X, at.Y, at.Z + 3);
        var expires = Server.CurrentTime + duration;
        void Line(Vec from, Vec to)
        {
            if (_warnings.Count >= 240 || Utilities.CreateEntityByName<CBeam>("beam") is not { IsValid: true } beam) return;
            _warnings.Add((new(beam.EntityHandle.Raw), expires));
            beam.Render = color;
            beam.Width = beam.EndWidth = 2;
            beam.Teleport(new Vector(from.X, from.Y, from.Z));
            beam.EndPos.X = to.X;
            beam.EndPos.Y = to.Y;
            beam.EndPos.Z = to.Z;
            beam.BeamType = BeamType_t.BEAM_POINTS;
            beam.RenderMode = RenderMode_t.kRenderTransAlpha;
            beam.DispatchSpawn();
            beam.Damage = 0;
            beam.TurnedOff = false;
            beam.Collision.SolidType = SolidType_t.SOLID_NONE;
        }
        try
        {
            Vec last = center + Vec.UnitX * radius;
            for (int i = 1; i <= 12; i++)
            {
                var angle = i * MathF.Tau / 12;
                var normal = new Vec(MathF.Cos(angle), MathF.Sin(angle), 0);
                var next = center + normal * radius;
                Line(last, next);
                last = next;
                if (arrows == 0 || i % 3 != 0) continue;
                var tip = center + normal * radius * .65f;
                var stem = tip - normal * arrows * 18;
                var offset = Vec.Cross(normal, Vec.UnitZ) * 12;
                Line(tip, stem + offset);
                Line(tip, stem - offset);
            }
        }
        catch (Exception error) { Logger.LogWarning(error, "随机乱斗范围预警不可用"); }
    }
}
