using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Events;
using CounterStrikeSharp.API.Modules.Utils;
using Vec = System.Numerics.Vector3;

namespace CaorenCup.Gamemodes.Chaos;

internal sealed partial class ModifierRound
{
    private sealed partial class Life
    {
        public uint ActiveWeapon, Holstered;
        public int ActiveSlot = -1, LastFire = -1, LastKnifeContact = -1;
        public double ReloadAt, BladeReady, RevealReady, Revealed, Expires;
        public int Temporary;
        public bool ReadyToInject, Injected;
    }
    private readonly HashSet<uint> _needles = [];

    internal override CaorenCupPlayerEffects? Effects(CCSPlayerController p)
    {
        if (_closed || !Alive(p) || !(Has("W02") || Has("W04") || Has("W14") || Has("W18"))) return null;
        int rate = Has("W02") ? 160 : Has("W18") ? ModifierRules.FireRate(Now) : 100;
        return new(Key(p), game, SwitchSpeedPercent: Has("W14") ? 230 : 100,
            FireSpeedPercent: rate, MovePenaltyMultiplier: Has("W04") ? .1f : 1,
            RecoilMultiplier: Has("W04") ? .6f : rate > 100 ? 100f / rate : 1);
    }

    private void Issue(CCSPlayerController p, CCSPlayerPawn pawn)
    {
        if (Has("W08"))
        {
            var taser = Weapons(pawn).FirstOrDefault(w => w.DesignerName == "weapon_taser") ?? Grant(p, "weapon_taser");
            if (taser != null && taser.Clip1 < 1)
            {
                taser.Clip1 = 1;
                taser.NextPrimaryAttackTick = Server.TickCount;
                Utilities.SetStateChanged(taser, "CBasePlayerWeapon", "m_iClip1");
                Utilities.SetStateChanged(taser, "CBasePlayerWeapon", "m_nNextPrimaryAttackTick");
            }
        }
        if (Has("G13") && _spent.Add((Key(p), "decoy"))) GrantGrenade(p, "weapon_decoy");
        if ((Has("E05") || Has("E07")) && _spent.Add((Key(p), "needle")) &&
            Grant(p, "weapon_healthshot") is { } needle)
        {
            _needles.Add(needle.EntityHandle.Raw);
            BlockNeedle(needle);
        }
    }

    private CBasePlayerWeapon? Grant(CCSPlayerController p, string name)
    {
        if (Weapons(p.PlayerPawn.Value!).Any(w => w.DesignerName == name)) return null;
        var ptr = p.GiveNamedItem(name);
        if (ptr == 0) return null;
        var item = new CBasePlayerWeapon(ptr);
        if (!item.IsValid || item.DesignerName != name) return null;
        _loans[item.EntityHandle.Raw] = 0;
        return item;
    }

    private void GrantGrenade(CCSPlayerController p, string name)
    {
        var pawn = p.PlayerPawn.Value!;
        if (CaorenCupGrenadeSupply.CarryCounts(pawn, name).PerType > 0 ||
            !CaorenCupGrenadeSupply.TryGive(p, name)) return;
        var item = Weapons(pawn).FirstOrDefault(w => w.DesignerName == name);
        if (item != null) _loans[item.EntityHandle.Raw] = 1;
    }

    private static void BlockNeedle(CBasePlayerWeapon gun)
    {
        if (gun.NextPrimaryAttackTick == int.MaxValue) return;
        gun.NextPrimaryAttackTick = int.MaxValue;
        Utilities.SetStateChanged(gun, "CBasePlayerWeapon", "m_nNextPrimaryAttackTick");
    }

    private static void ExpireBonus(Life life)
    {
        if (life.Temporary > 0 && life.Pawn.Value is { IsValid: true, Health: > 0 } pawn)
            Health(pawn, Math.Max(1, pawn.Health - life.Temporary));
        life.Temporary = 0;
    }

    private void Equipment(CCSPlayerController p, CCSPlayerPawn pawn, Life s)
    {
        if (s.Temporary > 0 && Now >= s.Expires) ExpireBonus(s);
        if (!Has("W14") && _needles.Count == 0) return;
        if (pawn.WeaponServices?.ActiveWeapon.Value is not { IsValid: true } gun)
        {
            s.Holstered = s.ActiveWeapon = 0;
            s.ActiveSlot = -1;
            return;
        }
        var raw = gun.EntityHandle.Raw;
        if (_needles.Contains(raw))
        {
            BlockNeedle(gun);
            if ((p.Buttons & PlayerButtons.Attack) == 0) s.ReadyToInject = true;
            else if (s.ReadyToInject && _needles.Remove(raw))
            {
                _loans.Remove(raw);
                context.Inventory.RetireWeapon(raw, pawn.EntityHandle.Raw);
                s.Injected = true;
                s.ReadyToInject = false;
                if (Has("E07")) s.Immune = Math.Max(s.Immune, Now + 2.59);
                else
                {
                    var grant = ModifierRules.Overheal(pawn.Health, pawn.MaxHealth);
                    s.Temporary = grant.Temporary;
                    s.Expires = Now + 10;
                    Health(pawn, grant.Total);
                }
            }
        }
        else s.ReadyToInject = false;
        if (!Has("W14")) return;
        if (s.ActiveWeapon != raw)
        {
            int slot = gun.As<CCSWeaponBase>().VData is { Handle: not 0 } data ? (int)data.GearSlot : -1;
            bool swapping = s.ActiveSlot is 0 or 1 && slot is 0 or 1 && slot != s.ActiveSlot;
            s.Holstered = swapping ? s.ActiveWeapon : 0;
            s.ReloadAt = Now + 2.5;
            s.ActiveSlot = slot;
            s.ActiveWeapon = raw;
        }
        if (s.Holstered == 0 || Now < s.ReloadAt) return;
        var old = new CHandle<CBasePlayerWeapon>(s.Holstered).Value;
        s.Holstered = 0;
        if (old is not { IsValid: true } || old.OwnerEntity.Raw != pawn.EntityHandle.Raw || old.ReserveAmmo.Length == 0) return;
        int added = CaorenCupWeaponAmmo.AddClip(old, old.ReserveAmmo[0]);
        if (added <= 0) return;
        old.ReserveAmmo[0] -= added;
        Utilities.SetStateChanged(old, "CBasePlayerWeapon", "m_pReserveAmmo");
    }

    private static bool Knife(string name) => name.Contains("knife", StringComparison.Ordinal) || name.Contains("bayonet", StringComparison.Ordinal);

    private void Fire(CCSPlayerController p, string weapon)
    {
        var s = State(p);
        s.Silent = 0;
        if (s.ProtectedSpawn) { s.ProtectedSpawn = false; s.Immune = 0; }
        int tick = Server.TickCount;
        if (s.LastFire == tick) return;
        s.LastFire = tick;
        if (_dummies.Count > 0 && Knife(weapon))
        {
            var pawn = p.PlayerPawn.Value!;
            var eye = Eye(pawn);
            float reach = (p.Buttons & PlayerButtons.Attack2) == 0 ? 48 : 32;
            var end = eye + Facing(pawn) * reach;
            var trace = Trace.TraceEndShape(Native(eye), Native(end), pawn);
            if (!trace.IsAllSolid) Impact(p, VectorOf(trace.EndPos));
        }
        if (Has("W07") && Knife(weapon) && Now >= s.BladeReady)
        {
            bool heavy = (p.Buttons & PlayerButtons.Attack2) != 0;
            s.BladeReady = Now + .6;
            Server.NextFrame(() =>
            {
                if (Current(s) && s.LastKnifeContact < tick)
                    context.Blade(s.Controller.Value!, heavy ? 40 : 20, 400);
            });
        }
        if (!CaorenCupDamageSources.IsGun(weapon)) return;
        if (Has("T11") && Now >= s.RevealReady)
        {
            s.RevealReady = Now + 3;
            s.Revealed = Now + .8;
        }
        if (!(Has("W01") || Has("W17") && System.Random.Shared.Next(4) < 3) ||
            p.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value is not { IsValid: true } active) return;
        var handle = new CHandle<CBasePlayerWeapon>(active.EntityHandle.Raw);
        Server.NextFrame(() =>
        {
            if (Current(s) && handle.Value is { IsValid: true } item && item.OwnerEntity.Raw == s.Pawn.Raw)
                CaorenCupWeaponAmmo.AddClip(item, 1);
        });
    }

    internal override void Event(GameEvent ev)
    {
        if (_closed || !_started || !context.Playing || enabled.Count == 0) return;
        switch (ev)
        {
            case EventPlayerSpawn e when e.Userid is { IsValid: true } p:
                _dead.Remove(p.EntityHandle.Raw);
                Leave(p);
                break;
            case EventPlayerDeath e when e.Userid is { IsValid: true } p:
                Death(e, p);
                break;
            case EventWeaponFire e when Alive(e.Userid):
                Fire(e.Userid!, e.Weapon);
                break;
            case EventPlayerJump e when Alive(e.Userid):
                Spring(e.Userid!, State(e.Userid!));
                break;
            case EventGrenadeThrown e when Alive(e.Userid):
                var thrower = e.Userid!;
                var state = State(thrower);
                state.Silent = 0;
                if (state.ProtectedSpawn) { state.ProtectedSpawn = false; state.Immune = 0; }
                var type = e.Weapon.StartsWith("weapon_") ? e.Weapon : "weapon_" + e.Weapon;
                foreach (var item in Weapons(thrower.PlayerPawn.Value!))
                    if (item.DesignerName == type) _loans.Remove(item.EntityHandle.Raw);
                if (Has("G13") && type == "weapon_decoy") _thrown.Add(thrower.PlayerPawn.Raw);
                break;
            case EventDecoyStarted e when Has("G13") && Alive(e.Userid):
                Decoy(e.Userid!, new(e.X, e.Y, e.Z));
                break;
            case EventBulletImpact e when Has("G13") && Alive(e.Userid):
                Impact(e.Userid!, new(e.X, e.Y, e.Z));
                break;
            case EventSmokegrenadeDetonate e when Has("G04") || Has("G09") || Has("G10"):
                Smoke(e);
                break;
        }
    }
}
