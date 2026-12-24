using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class CaorenCupRandomPlugin
{
    private readonly Dictionary<nint, BuffReservation> _insurance = new();
    private readonly Dictionary<(uint Pawn, nint Info), (int Health, int Armor, RoundEventId Origin)> _healthBeforeDamage = new();
    private readonly HashSet<nint> _scriptDamage = [];
    private readonly Dictionary<(string Attacker, uint Victim), int> _directDamage = new();
    private readonly Dictionary<string, double> _combatSeconds = new();

    private static CCSPlayerController? Controller(CBaseEntity? entity)
    {
        if (entity is not { IsValid: true }) return null;
        if (entity.DesignerName == "cs_player_controller") return entity.As<CCSPlayerController>();
        return entity.DesignerName == "player" ? entity.As<CCSPlayerPawn>().Controller.Value?.As<CCSPlayerController>() : null;
    }

    private static bool ExcludedDamage(CTakeDamageInfo damage) => damage.Inflictor.Value?.DesignerName is
        "planted_c4" or "trigger_hurt" or "worldspawn";

    private static RandomDamageSourceKind DamageSource(CTakeDamageInfo damage, CCSPlayerController? attacker,
        CCSPlayerController victim) => RandomBatchCombatRules.ClassifyDamageSource(attacker?.TeamNum, victim.TeamNum,
            attacker?.Slot == victim.Slot, ExcludedDamage(damage) || (damage.BitsDamageType & DamageTypes_t.DMG_FALL) != 0);

    private bool Generated(CTakeDamageInfo damage) => _scriptDamage.Contains(damage.Handle) ||
        _generatedProjectiles.ContainsKey(damage.Inflictor.Raw) || GeneratedFire(damage);

    private static CCSPlayerController? DamageAttacker(CTakeDamageInfo damage)
    {
        var inflictor = damage.Inflictor.Value;
        if (inflictor is { IsValid: true, DesignerName: "hegrenade_projectile" or "molotov_projectile" or "incgrenade_projectile" })
        {
            var projectile = inflictor.As<CBaseCSGrenadeProjectile>();
            if (Controller(projectile.Thrower.Value) is { } owner) return owner;
            if (Controller(projectile.OriginalThrower.Value) is { } original) return original;
        }
        return Controller(damage.Attacker.Value);
    }

    private static string DamageWeapon(CTakeDamageInfo damage, CCSPlayerController? attacker)
    {
        var inflictor = damage.Inflictor.Value;
        var weapon = inflictor is { IsValid: true } ? inflictor.DesignerName : "";
        if (weapon is "hegrenade_projectile" or "inferno" or "molotov_projectile" or "incgrenade_projectile" or "planted_c4" or "trigger_hurt")
            return weapon;
        if (damage.Ability.Value is { IsValid: true, DesignerName: var ability } && ability.StartsWith("weapon_", StringComparison.Ordinal))
            return ability;
        const DamageTypes_t weaponContact = DamageTypes_t.DMG_BULLET | DamageTypes_t.DMG_SLASH | DamageTypes_t.DMG_CLUB;
        return (damage.BitsDamageType & weaponContact) != 0
            ? attacker?.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? weapon
            : weapon;
    }

    private bool PrepareCombatDamage(CEntityInstance entity, CTakeDamageInfo damage)
    {
        if (!IsRunning || !_match.RoundOpen || entity.DesignerName != "player") return false;
        var pawn = entity.As<CCSPlayerPawn>();
        var victim = Controller(pawn);
        if (!Participant(victim) || !victim!.PawnIsAlive) return false;
        if (damage.Inflictor.Value?.DesignerName == "inferno") GeneratedFire(damage);
        if (_battleTesting || _manualProjectiles.Contains(damage.Inflictor.Raw) ||
            _scriptCards.TryGetValue(damage.Handle, out var manualKey) &&
            DamageAttacker(damage) is { } initiator && _manualCasts.Contains((Id(initiator), manualKey)))
            _manualHitTick[pawn.EntityHandle.Raw] = Server.TickCount;
        else _manualHitTick.Remove(pawn.EntityHandle.Raw);
        if (_blackHoleExecutions.Contains(pawn.EntityHandle.Raw))
        {
            if (DamageAttacker(damage) is { } executioner)
                NoteAttack(executioner, victim, damage, "", 0, damage.Damage, 0);
            return false;
        }
        if (ReviveProtected(victim))
        {
            damage.Damage = 0;
            return true;
        }
        var id = Id(victim);
        if (_passives.TryGetValue(id, out var passive) && passive.Pawn == pawn.EntityHandle.Raw &&
            passive.Insurance.Blocks(_match.Round, Server.CurrentTime) && _match.Level(id, "death_insurance") > 0)
        {
            damage.Damage = 0;
            return true;
        }
        var attacker = DamageAttacker(damage);
        var weapon = DamageWeapon(damage, attacker);
        if (Participant(attacker) && (CaorenCupDamageSources.IsGun(weapon) || IsKnife(weapon)) && !Generated(damage))
        {
            if (ReviveProtected(attacker!))
            {
                damage.Damage = 0;
                return true;
            }
            TraceAttack(attacker!);
            BreakCloak(attacker!);
        }
        var excluded = ExcludedDamage(damage);
        var generated = Generated(damage);
        var enhancedHe = RandomBatchCombatRules.ReceivesNuke(weapon, generated,
            generated ? _generatedProjectiles.GetValueOrDefault(damage.Inflictor.Raw)?.Card : null);
        if (Participant(attacker) && attacker!.Slot != victim.Slot && !excluded && OldEra(attacker))
        {
            if (generated || !IsKnife(weapon))
            {
                damage.Damage = 0;
                return true;
            }
            if (Enemy(attacker, victim))
            {
                NormalizeMovementForDamage(victim);
                if (_match.Level(id, "legacy_double") > 0)
                    _deathInventory[pawn.EntityHandle.Raw] = CaorenCupGrenadeSupply.Inventory(pawn);
                damage.Damage = RandomThirdRules.OldEraDamage(pawn.MaxHealth, (attacker.Buttons & PlayerButtons.Attack2) != 0);
                damage.DamageFlags |= TakeDamageFlags_t.DFLAG_IGNORE_ARMOR;
                NoteAttack(attacker, victim, damage, weapon, 0, damage.Damage, 0);
                ReserveInsurance(id, damage);
                return false;
            }
        }
        if (Participant(attacker) && IsKnife(weapon) && !Generated(damage) && attacker != victim)
            _knifeContact[attacker!.PlayerPawn.Raw] = Server.TickCount;
        if (Participant(attacker) && !Generated(damage) && (CaorenCupDamageSources.IsGun(weapon) || IsKnife(weapon)) &&
            _blackHoles.ContainsKey(attacker!.PlayerPawn.Raw))
        {
            damage.Damage = 0;
            return true;
        }
        var fire = RandomReferenceRules.IsIncendiary(weapon) ||
                   (damage.BitsDamageType & DamageTypes_t.DMG_BURN) != 0;
        var source = DamageSource(damage, attacker, victim);
        var countsAsIncoming = RandomBatchCombatRules.CountsAsIncoming(source);
        var originalGun = !generated && !excluded && CaorenCupDamageSources.IsGun(weapon);
        var hitGroup = !originalGun ? 0 : (int)damage.HitGroupId > 0 ? (int)damage.HitGroupId : (int)damage.GetHitGroup();
        if (RandomReferenceRules.BlocksNonHead(_match.Level(id, ReferenceBuffs.HeadOnly), source, originalGun, hitGroup))
        {
            var blocked = damage.Damage;
            damage.Damage = 0;
            if (attacker is { PawnIsAlive: true })
                ShowBlockedHit(attacker, victim, pawn, damage, hitGroup, blocked);
            return true;
        }
        if (originalGun && source == RandomDamageSourceKind.Teammate && Participant(attacker) &&
            TryReferenceMedicalHit(attacker!, pawn))
        {
            damage.Damage = 0;
            return true;
        }
        var potion = countsAsIncoming && _match.Level(id, RandomCatalog.FirePotion) > 0;
        if (fire && potion)
        {
            damage.Damage = 0;
            return true;
        }
        // Worldspawn is the normal source of fall damage; lethal map volumes are not.
        var falling = (damage.BitsDamageType & DamageTypes_t.DMG_FALL) != 0 &&
            weapon is not ("trigger_hurt" or "planted_c4");
        var landingLevel = falling ? _match.Level(id, "soft_landing") : 0;
        if (landingLevel > 0)
        {
            ApplyLandingShock(victim, pawn, landingLevel, damage.Damage);
            damage.Damage = 0;
            return true;
        }
        var timeReduction = originalGun && source == RandomDamageSourceKind.Enemy
            ? RandomAttributes.TimeDamageReduction(_match.Level(id, "time_resist"), _combatSeconds.GetValueOrDefault(id)) : 0;
        var reduction = countsAsIncoming ? NearbyArmy(victim) + timeReduction : 0;
        if (countsAsIncoming && fire)
            reduction += _match.Level(id, "fire_resist") switch { 1 => 0.25f, 2 => 0.40f, _ => 0f };
        var changes = countsAsIncoming
            ? GeneralVulnerability(id, potion ? 0.10f : 0f) - Math.Min(0.75f, reduction)
            : 0f;
        if (RandomBatchCombatRules.CountsAsOutgoing(source) && Participant(attacker))
        {
            var attackerId = Id(attacker!);
            if (!excluded && (enhancedHe || !generated && (CaorenCupDamageSources.IsGun(weapon) || IsKnife(weapon) || fire)))
                damage.Damage = RandomAttributes.UpgradedDamage(damage.Damage, _match.BaseLevels(attackerId).Damage);
            changes = GeneralAttackAdjustment(attackerId, changes);
        }
        if (!Enemy(attacker, victim) || excluded || falling)
        {
            damage.Damage = RandomBatchCombatRules.Damage(damage.Damage, changes);
            return CommitIncomingDamage(victim, damage, countsAsIncoming);
        }
        // Only the legacy drop needs the victim's inventory from before the hit.
        if (_match.Level(id, "legacy_double") > 0)
            _deathInventory[pawn.EntityHandle.Raw] = CaorenCupGrenadeSupply.Inventory(pawn);
        var attackId = Id(attacker!);
        var baseline = damage.Damage;
        float nukeBonus = 0;
        if (!generated && CaorenCupDamageSources.IsGun(weapon))
        {
            var growth = _match.Level(attackId, RandomCatalog.Tank) > 0 ? _match.Growth(attackId, RandomCatalog.Tank) : 0;
            if (IsSniper(weapon) && _match.Level(attackId, RandomCatalog.Sniper) > 0 && hitGroup == 1) changes += 3f;
            changes += ReferenceOverdrivePhase(attacker!) switch { 1 => 0.50f, -1 => -0.30f, _ => 0f };
            changes += RandomReferenceRules.LegMultiplier(_match.Level(attackId, ReferenceBuffs.LegHit), hitGroup);
            var bonus = ReferenceScavengeDamage(attacker!, damage);
            damage.Damage = RandomAttributes.GunDamage(damage.Damage, growth, _match.Level(attackId, RandomCatalog.Light) > 0,
                0, changes, bonus);
        }
        else
        {
            if (!generated && (weapon.Contains("knife", StringComparison.Ordinal) || weapon.Contains("bayonet", StringComparison.Ordinal)) &&
                _match.Level(attackId, RandomCatalog.Light) > 0)
                changes += RandomAttributes.LightKnifeDamage(_match.Growth(attackId, RandomCatalog.Light)) - 1f;
            if (enhancedHe)
            {
                nukeBonus = _match.Level(attackId, RandomCatalog.Nuke) switch { 1 => 0.20f, 2 => 0.40f, _ => 0f };
                changes += nukeBonus;
            }
            damage.Damage = RandomBatchCombatRules.Damage(damage.Damage, changes);
        }
        NoteAttack(attacker!, victim, damage, weapon, hitGroup, baseline, nukeBonus);
        if (Capturing && PlayingHuman(victim) && PlayingHuman(attacker) && !IsBattleTestFor(victim))
        {
            var prevented = (int)MathF.Round(Math.Min(.75f, reduction) * baseline);
            var timed = Math.Min(prevented, (int)MathF.Round(timeReduction * baseline));
            _match.Combat(id, "mitigated", prevented);
            _match.Combat(id, "resisted", timed, "time_resist");
            _match.Combat(id, "resisted", prevented - timed, RandomCatalog.ArmyTogether);
        }
        if (CommitIncomingDamage(victim, damage, countsAsIncoming)) return true;
        ReserveInsurance(id, damage);
        return false;
    }

    private bool CommitIncomingDamage(CCSPlayerController victim, CTakeDamageInfo damage, bool eligible)
    {
        // Resolve the reduced amount before touching insurance. Suppress an absorbed hit
        // entirely: it must not fuel any effect based on actual HP damage.
        if (eligible && Shield(Id(victim)) is { } shield)
        {
            int oldShield = shield.Remaining;
            damage.Damage = shield.Absorb(damage.Damage, Server.CurrentTime);
            if (Capturing && !IsBattleTestFor(victim) && PlayingHuman(victim) && shield.Remaining < oldShield &&
                DamageAttacker(damage) is { } attacker && PlayingHuman(attacker) && Enemy(attacker, victim))
            {
                string id = Id(victim);
                int blocked = oldShield - shield.Remaining;
                _match.Combat(id, "shield", blocked);
                _match.Combat(id, "blocked", blocked, ReferenceBuffs.StableArmor);
                if (shield.Remaining == 0)
                {
                    _match.Combat(id, "shieldBreaks");
                    _match.Combat(id, "broken", card: ReferenceBuffs.StableArmor);
                }
                if (_battleHits.TryGetValue(victim.PlayerPawn.Raw, out var impacted) && impacted.Gun &&
                    impacted.Tick == Server.TickCount && impacted.Owner == Id(attacker))
                    CountShotHit(impacted.Owner, id, impacted);
            }
            if (damage.Damage <= 0)
            {
                BreakCloak(victim);
                return true;
            }
        }
        NormalizeMovementForDamage(victim);
        return false;
    }

    private void ReserveInsurance(string id, CTakeDamageInfo damage)
    {
        if (damage.Damage > 0 && (damage.DamageFlags & TakeDamageFlags_t.DFLAG_PREVENT_DEATH) == 0 &&
            _match.TryReserve(id, "death_insurance", 1, 0, Server.CurrentTime, out var reservation))
        {
            damage.DamageFlags |= TakeDamageFlags_t.DFLAG_PREVENT_DEATH;
            _insurance[damage.Handle] = reservation;
            var handle = damage.Handle;
            // A later pre-hook can stop this hit, in which case there is no post-hook.
            Server.NextWorldUpdate(() =>
            {
                if (_insurance.TryGetValue(handle, out var current) && current == reservation)
                {
                    _insurance.Remove(handle);
                    _match.Cancel(reservation);
                }
            });
        }
    }

    private void FinishCombatDamage(CBaseEntity entity, CTakeDamageInfo damage, CTakeDamageResult? result)
    {
        if (!IsRunning || !_match.RoundOpen || entity.DesignerName != "player") return;
        var pawn = entity.As<CCSPlayerPawn>();
        _healthBeforeDamage.Remove((pawn.EntityHandle.Raw, damage.Handle), out var measured);
        var victim = Controller(pawn);
        if (!Participant(victim)) return;
        if (_blackHoleExecutions.Contains(pawn.EntityHandle.Raw))
        {
            if (measured.Origin != default && DamageAttacker(damage) is { } source && Enemy(source, victim!))
            {
                var lost = Math.Max(0, measured.Health - Math.Max(0, pawn.Health));
                if (lost > 0)
                {
                    OnHurt(source, victim!, measured.Origin, lost);
                    ConfirmHit(source, victim!, lost, lost);
                }
            }
            return;
        }
        if (victim!.PawnIsAlive) FinishMovementDamage(victim);
        var before = measured.Health;
        var hasInsurance = _insurance.Remove(damage.Handle, out var reservation);
        var native = result is { Handle: not 0 } ? result : null;
        var attacker = DamageAttacker(damage);
        var saved = false;
        if (hasInsurance)
        {
            // Do not leave this hit's prevent-death flag on a reused engine damage record.
            damage.DamageFlags &= ~TakeDamageFlags_t.DFLAG_PREVENT_DEATH;
            // 引擎在 Post 中的 Damage 已过护甲，HealthLost 则已经夹到免死后的值。
            // 不能用 HealthLost==HealthBefore-1 判断，否则普通的99点伤害也会耗掉保险。
            var startHealth = native is { HealthBefore: > 0 } ? native.HealthBefore : before;
            var effectiveDamage = Math.Max(native?.DamageDealt ?? 0, damage.Damage);
            if (RandomBatchCombatRules.ConfirmDeathSave(startHealth, pawn.Health, effectiveDamage,
                native is { WasDamageSuppressed: true }))
                saved = _match.Complete(reservation, () =>
                {
                    pawn.Health = 1;
                    Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
                    FillClip(victim!);
                    var state = Passive(victim!);
                    state.Insurance = DeathInsuranceWindow.AfterSave(_match.Round, Server.CurrentTime);
                    if (Capturing && PlayingHuman(victim) && !IsBattleTestFor(victim))
                    {
                        ActorStats(Id(victim)).Saved = true;
                        _match.Combat(Id(victim), "saved");
                        _match.Combat(Id(victim), "saves", card: "death_insurance");
                    }
                    Status(VisualPlayer.From(victim), "death_insurance", "shield", state.Insurance.Until,
                        critical: true, world: true);
                    return true;
                }, Server.CurrentTime);
            else _match.Cancel(reservation);
        }
        var actual = RandomBatchCombatRules.ResolveHealthLoss(native?.HealthLost ?? 0, native?.HealthBefore ?? 0, before, pawn.Health,
            native is { WasDamageSuppressed: true });
        if (actual <= 0 && native is not { DamageDealt: > 0 }) return;
        BreakCloak(victim);
        var incoming = RandomBatchCombatRules.CountsAsIncoming(DamageSource(damage, attacker, victim));
        if (!saved && incoming && actual > 0 && victim.PawnIsAlive && pawn.Health > 0 &&
            ApplyReferenceRewind(victim, actual, measured.Armor))
            return;
        if (actual <= 0) return;
        if (_smokeDamageLevels.TryGetValue(damage.Handle, out var smokeLevel) && victim.PawnIsAlive && pawn.Health > 0)
            _visuals.Pulse(ReferenceBuffs.ToxicSmoke, "damage", Server.CurrentTime + .65f, VisualPlayer.From(victim),
                VisualAudience.Affected, smokeLevel, actual);
        if (incoming &&
            _blackHoles.TryGetValue(pawn.EntityHandle.Raw, out var hole))
        {
            hole.Expires -= 1;
            if (victim.PawnIsAlive && pawn.Health > 0) UpdateVortex(victim, hole);
        }
        if (!Enemy(attacker, victim!) || ExcludedDamage(damage)) return;
        // The post-hook knows actual HP loss after suppression, insurance and rewind.
        // Do not count player_hurt a second time or merge separate hits in the same tick.
        if (measured.Origin != default)
        {
            OnHurt(attacker!, victim, measured.Origin, actual);
            if (!IsBattleTestFor(victim)) ConfirmHit(attacker!, victim, actual, Math.Max(native?.DamageDealt ?? 0, damage.Damage));
        }
        var generated = Generated(damage);
        var weapon = DamageWeapon(damage, attacker);
        var gun = !generated && CaorenCupDamageSources.IsGun(weapon);
        RecordOpenings(attacker!, victim!);
        var sourceCard = generated ? _generatedProjectiles.GetValueOrDefault(damage.Inflictor.Raw)?.Card : null;
        if (RandomBatchCombatRules.ReceivesHeBuffs(weapon, generated, sourceCard))
            RecordBloodGrenadeDamage(attacker!, damage, actual);
        if (gun && attacker!.PawnIsAlive && _match.Level(Id(attacker), RandomCatalog.PistolMaster) > 0 &&
            Pistol(damage.Ability.Value?.As<CBasePlayerWeapon>() ?? attacker.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value) &&
            attacker.PlayerPawn.Value is { } pistolPawn)
        {
            var shooter = Id(attacker);
            if (_pistolReady.GetValueOrDefault(shooter) <= Server.CurrentTime &&
                Heal(pistolPawn, CombatAmounts.Pistol(pistolPawn.MaxHealth), RandomCatalog.PistolMaster) > 0)
                _pistolReady[shooter] = Server.CurrentTime + .2f;
        }
        if (!generated)
        {
            var key = (Id(attacker!), pawn.EntityHandle.Raw);
            _directDamage[key] = _directDamage.GetValueOrDefault(key) + actual;
        }
        if (gun && attacker!.PawnIsAlive) Drain(attacker, actual);
        if (!victim!.PawnIsAlive || pawn.Health <= 0) return;
        if (!generated && (gun || IsKnife(weapon)) && _match.Level(Id(attacker!), RandomCatalog.QuickScrape) > 0 &&
            attacker!.PlayerPawn.Value is { IsValid: true } sourcePawn)
            KnockUpAgain(pawn, sourcePawn);
        if (_match.Level(Id(attacker!), RandomCatalog.RootBomb) > 0 &&
            RandomBatchCombatRules.CanRoot(weapon, generated, actual, sourceCard))
            RootEnemy(pawn);
        if (!saved) EmergencyHeal(victim);
        if (gun) ArmorBuddy(victim);
        if (gun)
        {
            KineticHit(attacker!, victim);
            ApplyReferenceBleed(attacker!, pawn);
        }
        if (!generated && (gun || IsKnife(weapon))) ApplyReferenceSwap(attacker!, victim);
    }

    private bool Effect(string id, string key, int limit, double cooldown, Func<bool> effect, int amount = 1, string channel = "") =>
        _match.TryReserve(id, key, limit, cooldown, Server.CurrentTime, out var reservation, amount, channel) &&
        _match.Complete(reservation, effect, Server.CurrentTime);

    private int Heal(CCSPlayerPawn pawn, int amount, string card = "", string? healer = null)
    {
        var healed = RestoreHealth(pawn, amount);
        CreditHealing(pawn, healed, card, healer);
        if (healed >= 2 && _partners.Count > 0 && Controller(pawn) is { } player &&
            _partners.TryGetValue(Id(player), out var partner))
        {
            var ally = Utilities.GetPlayers().FirstOrDefault(other => Participant(other) && other.PawnIsAlive &&
                other.TeamNum == player.TeamNum && Id(other) == partner);
            if (ally?.PlayerPawn.Value is { IsValid: true } target)
                CreditHealing(target, RestoreHealth(target, healed / 2), RandomCatalog.BestPartners, Id(player));
        }
        return healed;
    }

    private static int RestoreHealth(CCSPlayerPawn pawn, int amount)
    {
        var restored = Math.Min(Math.Max(0, amount), Math.Max(0, pawn.MaxHealth - pawn.Health));
        if (restored <= 0 || pawn.Health <= 0) return 0;
        pawn.Health += restored;
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
        return restored;
    }

    private static int Armor(CCSPlayerPawn pawn, int amount)
    {
        var restored = Math.Min(Math.Max(0, amount), Math.Max(0, 100 - pawn.ArmorValue));
        if (restored <= 0) return 0;
        pawn.ArmorValue += restored;
        Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_ArmorValue");
        return restored;
    }

    private static bool FillClip(CCSPlayerController player, float fraction = 1)
    {
        var weapon = player.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value;
        return weapon is { IsValid: true } && CaorenCupWeaponAmmo.AddClip(weapon,
            (int)Math.Floor(CaorenCupWeaponAmmo.Capacity(weapon) * fraction)) > 0;
    }

    private void EmergencyHeal(CCSPlayerController player)
    {
        if (ApplyEmergencyCard(player, "comeback") || ApplyEmergencyCard(player, "last_chance")) return;
        ApplyEmergencyCard(player, RandomCatalog.Medkit);
    }

    private bool ApplyEmergencyCard(CCSPlayerController player, string key)
    {
        var pawn = player.PlayerPawn.Value!;
        var id = Id(player);
        if (key == "comeback")
            return pawn.Health < 40 && Effect(id, key, 1, 0, () =>
                { Heal(pawn, 100); Armor(pawn, 100); FillClip(player); return true; });
        if (key == "last_chance")
        {
            var amount = CombatAmounts.Emergency(pawn.Health, pawn.MaxHealth);
            return amount > 0 && Effect(id, key, 1, 0, () =>
            {
                var healed = Heal(pawn, amount, key) > 0;
                var smoked = pawn.AbsOrigin is { } origin && CreateSmoke(player, origin, key) is not null;
                return healed || smoked;
            });
        }
        if (key != RandomCatalog.Medkit) return false;
        var hp = _match.HealAfterDamage(id, pawn.Health, pawn.MaxHealth, true);
        if (hp == pawn.Health) return false;
        pawn.Health = hp;
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
        return true;
    }

    private bool ArmorBuddy(CCSPlayerController player)
    {
        var level = _match.Level(Id(player), "armor_buddy");
        var pawn = player.PlayerPawn.Value!;
        if (level == 0 || pawn.AbsOrigin is not { } origin) return false;
        var other = Utilities.GetPlayers().Where(Participant).Where(other => other.PawnIsAlive &&
            other.Slot != player.Slot && other.TeamNum == player.TeamNum)
            .Select(other => (Player: other, Distance: Distance(origin, other.PlayerPawn.Value!.AbsOrigin)))
            .Where(item => item.Distance <= 4 * 39.3701f && Visible(pawn, item.Player.PlayerPawn.Value!))
            .OrderBy(item => item.Distance).FirstOrDefault().Player;
        if (other?.PlayerPawn.Value is not { } teammate) return false;
        var health = level == 1 ? 30 : 60;
        var armor = level == 1 ? 10 : 15;
        return Effect(Id(player), "armor_buddy", 1, 0, () =>
        {
            var restored = Heal(pawn, health) + Heal(teammate, health) + Armor(pawn, armor) + Armor(teammate, armor);
            return restored > 0;
        });
    }

    private static float Distance(Vector from, Vector? to) => to is null ? float.PositiveInfinity :
        MathF.Sqrt(MathF.Pow(from.X - to.X, 2) + MathF.Pow(from.Y - to.Y, 2) + MathF.Pow(from.Z - to.Z, 2));

    private static bool Visible(CCSPlayerPawn from, CCSPlayerPawn to)
    {
        if (from.AbsOrigin is not { } a || to.AbsOrigin is not { } b) return false;
        var trace = Trace.TraceEndShape(new(a.X, a.Y, a.Z + 36), new(b.X, b.Y, b.Z + 36), from);
        return !trace.IsAllSolid && (trace.Fraction >= 0.98f || trace.HitEntity()?.EntityHandle.Raw == to.EntityHandle.Raw);
    }
}
