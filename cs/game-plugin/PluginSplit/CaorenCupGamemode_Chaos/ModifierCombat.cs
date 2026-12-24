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
        public HealingWindow? Healing;
        public ShieldWindow? Shield;
        public bool Saved, Escaped, ProtectedSpawn;
        public double ShieldVisible, CupUntil;
    }
    private readonly record struct Before(int Hp, bool Prevented, bool Weapon, uint Source);
    private readonly Dictionary<(uint Pawn, nint Info), Before> _before = [];
    private readonly HashSet<uint> _dead = [];
    private int _blastDepth;

    private static CCSPlayerController? Attacker(CTakeDamageInfo info)
    {
        var entity = info.Attacker.Value;
        if (entity is not { IsValid: true }) return null;
        if (entity.DesignerName == "player") return entity.As<CCSPlayerPawn>().Controller.Value?.As<CCSPlayerController>();
        return entity.DesignerName == "cs_player_controller" ? entity.As<CCSPlayerController>() : null;
    }

    internal override void Damage(CCSPlayerPawn pawn, CTakeDamageInfo info)
    {
        if (!_started || _closed || !context.Playing || enabled.Count == 0 || info.Damage <= 0 ||
            pawn.Controller.Value?.As<CCSPlayerController>() is not { IsValid: true } p || !Alive(p)) return;
        var life = State(p);
        var attacker = Attacker(info);
        var enemy = attacker is { IsValid: true, TeamNum: 2 or 3 } && attacker.TeamNum != p.TeamNum;
        var ability = info.Ability.Value?.DesignerName ?? "";
        bool bullet = !context.Scripted && (info.BitsDamageType & DamageTypes_t.DMG_BULLET) != 0;
        bool melee = !context.Scripted && (Knife(ability) ||
            (info.BitsDamageType & (DamageTypes_t.DMG_SLASH | DamageTypes_t.DMG_CLUB)) != 0);
        if (melee && Alive(attacker)) State(attacker!).LastKnifeContact = Server.TickCount;
        if (life.ProtectedSpawn && (p.Buttons & (PlayerButtons.Attack | PlayerButtons.Attack2)) != 0)
        {
            life.ProtectedSpawn = false;
            life.Immune = 0;
        }
        if (life.Immune > Now || (info.BitsDamageType & DamageTypes_t.DMG_FALL) != 0 &&
            (life.SafeLanding || Has("M07") || Has("M19") || Has("M21")))
        {
            info.Damage = 0;
            return;
        }
        if (info.Inflictor.Value?.DesignerName is "inferno" or "incgrenade_projectile" or "molotov_projectile")
        {
            life.LastBurn = Now;
            if (Has("G12")) EnterFire(life);
            if (Has("G05") || life.FireProtection > Now)
            {
                info.Damage = 0;
                return;
            }
        }
        if (Has("H11") && !context.Scripted && attacker is { IsValid: true } && attacker.Slot != p.Slot && attacker.TeamNum == p.TeamNum)
        {
            if (bullet)
            {
                float coefficient = info.FriendlyFireDamageReductionRatio;
                if (!float.IsFinite(coefficient) || coefficient is <= 0 or >= 1) coefficient = .33f;
                int amount = (int)Math.Round(info.Damage * .4 / coefficient);
                uint doctor = attacker.EntityHandle.Raw;
                _later.Add((Now + .1, () =>
                {
                    if (!Current(life)) return;
                    var target = life.Pawn.Value!;
                    int heal = (life.Healing ??= new(30)).Restore(Now, amount, target.MaxHealth - target.Health);
                    int beforeHeal = target.Health;
                    Heal(target, heal);
                    if (new CHandle<CCSPlayerController>(doctor).Value is { IsValid: true } provider &&
                        target.Controller.Value?.As<CCSPlayerController>() is { IsValid: true } patient)
                        context.Evidence.Heal(provider, patient, target.Health - beforeHeal);
                }));
            }
            info.Damage = 0;
            return;
        }
        if (enemy && (bullet || melee))
        {
            bool head = bullet && ((int)info.HitGroupId > 0 ? (int)info.HitGroupId : (int)info.GetHitGroup()) == 1;
            info.Damage = ModifierRules.ScaleDamage(info.Damage, head, bullet && Has("W05"), bullet && Has("W16"),
                Has("H08") && context.Remaining is > 0 and <= 15);
        }
        if (Has("H10")) info.Damage = (life.Shield ??= new()).Limit(Now, info.Damage);
        if (info.Damage <= 0) return;
        bool prevent = Has("H05") && !life.Saved &&
            (info.DamageFlags & TakeDamageFlags_t.DFLAG_PREVENT_DEATH) == 0;
        if (prevent) info.DamageFlags |= TakeDamageFlags_t.DFLAG_PREVENT_DEATH;
        _before[(pawn.EntityHandle.Raw, info.Handle)] =
            new(pawn.Health, prevent, bullet || melee, enemy ? attacker!.PlayerPawn.Raw : 0);
    }

    internal override void Damaged(CCSPlayerPawn pawn, CTakeDamageInfo info, CTakeDamageResult? result)
    {
        if (!_before.Remove((pawn.EntityHandle.Raw, info.Handle), out var prior)) return;
        if (prior.Prevented) info.DamageFlags &= ~TakeDamageFlags_t.DFLAG_PREVENT_DEATH;
        var native = result is { Handle: not 0 } ? result : null;
        if (_closed || native is { WasDamageSuppressed: true } ||
            pawn.Controller.Value?.As<CCSPlayerController>() is not { IsValid: true } p) return;
        int before = native is { HealthBefore: > 0 } ? native.HealthBefore : prior.Hp;
        int loss = Math.Clamp(before - Math.Max(0, pawn.Health), 0, before);
        var life = State(p);
        if (prior.Prevented && pawn.Health == 1 && Math.Max(native?.DamageDealt ?? 0, info.Damage) >= before)
        {
            life.Saved = true;
            life.Immune = Now + 1;
            if (context.Origin is { Kind: "blade", Gold: true } &&
                context.Evidence.Row(p) is { } saved && context.Evidence.Row(Attacker(info)) is { } foe)
                context.Evidence.LastStand(saved, foe.Id, true, life.Immune);
            ChaosChat.Reply(p, "最后一线已触发 · 1 秒无敌。");
        }
        if (loss <= 0) return;
        life.Temporary = Math.Max(0, life.Temporary - loss);
        if (life.Shield != null && pawn.Health > 0)
        {
            life.Shield.Commit(loss);
            if (life.Shield.Taken >= 65 && life.ShieldVisible < life.Shield.Until)
            {
                life.ShieldVisible = life.Shield.Until;
                Shield(pawn, life.Shield.Until);
            }
        }
        if (prior.Source == 0 || new CHandle<CCSPlayerPawn>(prior.Source).Value is not { IsValid: true } source) return;
        if (Has("H04") && prior.Weapon && source.Health > 0 && source.Controller.Value?.As<CCSPlayerController>() is { IsValid: true } owner)
        {
            var recovery = State(owner).Healing ??= new(25);
            Heal(source, recovery.Restore(Now, (int)Math.Round(.25 * loss), source.MaxHealth - source.Health));
        }
        if (pawn.Health <= 0) return;
        if (Has("H14") && !life.Escaped && pawn.Health <= .25 * pawn.MaxHealth)
        {
            life.Escaped = true;
            life.Sprint = Now + 3;
        }
        if (prior.Weapon) Impulse(pawn, source, life, loss);
    }

    private void Death(EventPlayerDeath e, CCSPlayerController p)
    {
        if (!_dead.Add(p.EntityHandle.Raw)) return;
        if (_lives.TryGetValue(p.EntityHandle.Raw, out var life)) Retire(life);
        var killer = e.Attacker;
        if (killer is { IsValid: true, TeamNum: 2 or 3 } && killer.TeamNum != p.TeamNum)
        {
            if (Has("H01") && Alive(killer))
            {
                var pawn = killer.PlayerPawn.Value!;
                State(killer).CupUntil = Now + .7;
                Heal(pawn, ModifierRules.Percent(pawn.MaxHealth, 30));
            }
            if (Has("H22") && !context.Scripted &&
                (CaorenCupDamageSources.IsGun(e.Weapon) || Knife(e.Weapon) ||
                e.Weapon is "hegrenade" or "inferno" or "taser" or "molotov" or "incgrenade"))
            {
                var selected = Utilities.GetPlayers()
                    .Where(other => Alive(other) && other.TeamNum == killer.TeamNum && other.Slot != killer.Slot)
                    .Select(other => other.PlayerPawn.Value!).Where(other => other.Health < other.MaxHealth)
                    .OrderBy(other => (double)other.Health / other.MaxHealth)
                    .ThenBy(_ => System.Random.Shared.Next()).FirstOrDefault();
                if (selected != null)
                {
                    int before = selected.Health;
                    Heal(selected, ModifierRules.Percent(selected.MaxHealth, 30));
                    if (selected.Controller.Value?.As<CCSPlayerController>() is { IsValid: true } healed)
                        context.Evidence.Heal(killer, healed, selected.Health - before);
                }
            }
        }
        if (Has("H06") && _blastDepth == 0 && p.PlayerPawn.Value is { IsValid: true, AbsOrigin: { } origin })
        {
            var position = VectorOf(origin);
            _blastDepth++;
            try
            {
                foreach (var target in Utilities.GetPlayers())
                    if (Alive(target) && target.TeamNum != p.TeamNum &&
                        Vec.Distance(position, At(target.PlayerPawn.Value!)) <= 200)
                        context.Hit(p, target.PlayerPawn.Value!, 50, origin:
                            new("retaliation", Original: context.Origin.Kind == "zeus"
                                ? context.Evidence.Row(killer)?.Id ?? "" : ""));
            }
            finally { _blastDepth--; }
        }
        if (!Has("H07") || context.Carnival || !TeammateAlive(p) || !_spent.Add((Key(p), "return"))) return;
        var handle = new CHandle<CCSPlayerController>(p.EntityHandle.Raw);
        var team = p.TeamNum;
        _later.Add((Now + 3, () =>
        {
            if (handle.Value is not { IsValid: true, PawnIsAlive: false } dead || dead.TeamNum != team ||
                !TeammateAlive(dead) || !_dead.Contains(handle.Raw)) return;
            dead.Respawn();
            Server.NextFrame(() =>
            {
                if (_closed || !context.Playing || handle.Value is not { IsValid: true } back ||
                    back.TeamNum != team || !Alive(back)) return;
                var pawn = back.PlayerPawn.Value!;
                var restored = State(back);
                restored.ProtectedSpawn = true;
                restored.Immune = Now + 1;
                Health(pawn, 50);
                pawn.ArmorValue = 100;
                if (pawn.ItemServices is { } items) items.As<CCSPlayer_ItemServices>().HasHelmet = true;
                Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_ArmorValue");
                Utilities.SetStateChanged(pawn, "CBasePlayerPawn", "m_pItemServices");
                Grant(back, team == 2 ? "weapon_ak47" : "weapon_m4a1");
                if (!Weapons(pawn).Any(w => w.As<CCSWeaponBase>().VData?.GearSlot == gear_slot_t.GEAR_SLOT_PISTOL))
                    Grant(back, team == 2 ? "weapon_glock" : "weapon_hkp2000");
            });
        }));
    }

    private static bool TeammateAlive(CCSPlayerController p) =>
        Utilities.GetPlayers().Any(other => Alive(other) && other.TeamNum == p.TeamNum && other.Slot != p.Slot);
}
