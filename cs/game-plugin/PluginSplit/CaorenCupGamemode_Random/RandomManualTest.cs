using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Gamemodes.Random;

public enum RandomManualTestRoute { Activate, Effect, Attributes, Native }

public sealed record RandomManualTestPlan(RandomManualTestRoute Route, string Instruction, string? Grenade = null)
{
    public static RandomManualTestPlan For(BuffDefinition card)
    {
        if (card.Active) return new(RandomManualTestRoute.Activate, "按正式规则发动，沿用现有次数和冷却。");
        return card.Key switch
        {
            "reload_aftercare" => Effect("有生命或护甲缺口时，直接执行换弹后的回复。"),
            "pocket_medkit" => Effect("目标生命低于50点时测试应急回血。"),
            "ghost_delivery" => Effect("向目标周围抛出随机投掷物。"),
            "armor_buddy" => Effect("目标与近处无遮挡的队友需要有生命或护甲缺口。"),
            "smoke_supply" => Effect("交战后测试开局补烟；手投后按每枚独立计时。"),
            "legacy_double" => Effect("目标先携带手雷、烟或闪，再测试阵亡时的额外掉落。"),
            "last_chance" => Effect("目标生命不超过上限的25%时，测试回血和脚下烟雾。"),
            "kill_he" => Effect("在目标位置生成尸体炸弹，观察延迟引爆。"),
            "field_repair" => Effect("目标有生命缺口时，立即执行击杀回血。"),
            "death_bombs" => Effect("以目标为中心释放阵亡爆炸；近处无遮挡的队友也会受伤。"),
            "timed_grenade" => Effect("执行一次定时补给，观察高爆手雷是否到账。"),
            "death_heal" => Effect("对目标以外的存活队友执行阵亡治疗。"),
            "kill_reload" => Effect("目标持未装满的枪，测试击杀后的补满弹匣。"),
            "arsenal" => Effect("执行本回合道具补给；需要有投掷物空位。"),
            "team_rescue" => Effect("为幸存队友测试继承遗志的属性成长和补弹。"),
            "cluster_he" => Effect("在目标脚下生成分裂子雷；完整链条可再手投高爆手雷实测。"),
            "comeback" => Effect("目标生命低于40点时，测试回复生命、护甲和弹匣。"),
            RandomCatalog.Tank => Attributes("查看当前生命上限和体型；用实际击杀或助攻测试成长。"),
            RandomCatalog.Light => Attributes("查看体型和持刀速度；用实际击杀或助攻测试成长。"),
            RandomCatalog.Hardy => Attributes("查看当前生命上限。"),
            RandomCatalog.GrenadeReserve => Attributes("继续购买或拾取投掷物，核对单种和总购买上限。"),
            RandomCatalog.Ant => Attributes("看体型和生命上限，再试移动与攻击。"),
            RandomCatalog.PistolMaster => Attributes("试购买、拾取或使用主武器，再用手枪开火、打伤敌人。"),
            RandomCatalog.OldEra => Attributes("查看当前生命；用刀轻击、重击敌人比较伤害。"),
            RandomCatalog.HalfLife => Attributes("观察生命及上限随时间折半。"),
            "grenade_refund" or "he_supply" => Native("手投高爆手雷，观察补给与冷却。", "weapon_hegrenade"),
            "flash_to_he" => Native("连续手投闪光弹，核对每次补给的高爆手雷。", "weapon_flashbang"),
            "flash_retaliation" => Native("让敌人手投闪光弹致盲目标至少1秒。"),
            "knife_sprint" => Native("从枪械切到刀，比较切刀前后的移动速度。"),
            "smoke_haste" => Native("在空旷地面手投烟雾弹，进烟和出烟后移动。", "weapon_smokegrenade"),
            "magazine_repeat" => Native("用枪打空弹匣，观察自动补弹。"),
            "bounce_missile" => Native("在可见敌人附近手投高爆手雷，使其反弹一次。", "weapon_hegrenade"),
            "battering_ram" => Native("持刀持续前进，撞向近处无遮挡的敌人。"),
            "flash_partner" or "flash_chain" => Native("手投闪光弹致盲敌人至少1秒，观察追加的闪光。", "weapon_flashbang"),
            "death_insurance" => Native("让敌人造成一次致命伤，观察保留1点生命、补弹和短暂无敌。"),
            "lifesteal" => Native("先让目标失去生命，再用枪打伤敌人，对照回复量。"),
            "diagonal_speed" => Native("交替直走和斜走，比较速度。"),
            "extra_jump" => Native("跳起后再次按跳跃，观察可额外跳跃的次数。"),
            "ammo_coupon" => Native("连续开枪，观察射出子弹是否返还。"),
            "fast_switch" => Native("切到枪时立即开火，比较第一次开火等待。"),
            "soft_landing" => Native("从能摔伤 10 点以上的高度落到敌人身旁，观察免摔和冲击波。"),
            "fire_resist" or RandomCatalog.FirePotion => Native("站进敌方燃烧弹的火焰，观察受到的伤害。"),
            "smoke_regen" => Native("目标先受伤，再进入烟雾观察每秒回血。", "weapon_smokegrenade"),
            "recoil_control" => Native("同一把枪、同一位置，朝墙连射比较弹着。"),
            "mobile_accuracy" => Native("用同一把枪边跑边朝墙射击，比较弹着范围。"),
            "fast_trigger" => Native("用步枪或冲锋枪连续开火，比较射速。"),
            "time_resist" => Native("交战刚开始和存活一段时间后，让敌人用同一把枪命中同一部位。"),
            "kinetic_hit" => Native("开枪打伤地面的敌人，观察击退。"),
            RandomCatalog.Nuke => Native("手投高爆手雷，比较伤害和购买上限。", "weapon_hegrenade"),
            RandomCatalog.RootBomb => Native("手投高爆手雷，使一名敌人实际损失超过40点生命。", "weapon_hegrenade"),
            RandomCatalog.Sniper => Native("持狙移动，再用狙击枪命中敌人头部。"),
            RandomCatalog.Wager => Native("冻结结束后检查悬赏目标，拉开超过 1200 单位观察轮廓，再以武器击杀结算。"),
            RandomCatalog.FireFeast => Native("有敌人存活时，手投燃烧瓶，观察敌人脚下的火焰。", "weapon_molotov"),
            RandomCatalog.BloodHe => Native("手投高爆手雷并使敌人损失足够生命，观察扣血与后续回复。", "weapon_hegrenade"),
            RandomCatalog.KnifeAccel => Native("持刀轻击挥空或命中地形，再持刀移动。"),
            RandomCatalog.QuickScrape => Native("连续用枪或刀打伤敌人，观察击退、击飞和伤害。"),
            RandomCatalog.GlobalInsight => Native("在回合倒计时的整10秒处看敌方轮廓。"),
            RandomCatalog.BlindMonk => Native("让 800 单位内的敌人开枪或跑动，检查固定遮挡和短暂残影。"),
            RandomCatalog.FirstStrike => Native("下一回合分别试先打伤敌人、先被敌人打伤，观察后续伤害。"),
            RandomCatalog.DuelDomain => Native("进入 1v1，检查回血、加速、双方残影及脱离单挑后的恢复。"),
            RandomCatalog.ArmyTogether => Native("让存活队友靠近，再由敌人使用同一武器打伤目标，比较减伤。"),
            RandomCatalog.BestPartners => Native("只给其中一人装牌，剩两人时检查双方属性与共享治疗。"),
            RandomCatalog.Tiga => Native("新回合让一名敌人第一次看到目标，观察敌方画面。"),
            RandomCatalog.EnderPearl => Native("手投诱饵弹到可行走的位置，观察落点和扣血。", "weapon_decoy"),
            "toxic_smoke" => Native("手投烟雾弹，让敌人与受伤的队友站进烟里，观察伤害和治疗。", "weapon_smokegrenade"),
            "damage_rewind" => Native("先在可站立的位置停留，移动后承受非致命伤，观察位置与血甲回溯。"),
            "friendly_medic" => Native("让目标朝一名受伤队友开枪；分别验证开关队伤时的治疗。"),
            "grenade_split" => Native("手投高爆手雷观察分裂和伤害，再试闪、烟、诱饵和燃烧弹。", "weapon_hegrenade"),
            "extra_trajectories" => Native("让两名敌人分站准星两侧，实际开枪观察命中和弹药。"),
            "stable_armor" => Native("检查减伤后优先扣盾，破盾后等待充能。"),
            "round_salary" => Native("记下目标现金，结束本回合后核对到账和钱包上限。"),
            "active_cooldown" => Native("给目标装上快速突进或临时掩体，施放后比较冷却时间。"),
            "hit_swap" => Native("在两处开阔地，让目标用枪或刀打伤敌方玩家，观察双向换位。"),
            "head_only" => Native("分别用敌方枪械打腿和头，再用刀或手雷验证反制。"),
            "chicken_growth" => Native("让目标打死地图上的中立鸡，比较生命上限。"),
            "death_return" => Native("让敌方击杀目标并保持该队仍有人存活，观察三秒后的复活。"),
            "flash_immunity" => Native("让目标实际被闪光弹照到，观察白屏和闪光售后。", "weapon_flashbang"),
            "incendiary_immunity" => Native("按住跳跃键上升，空中松开后再次推进，落地恢复燃料。"),
            "gun_bleed" => Native("让目标开枪打伤敌人，对照其生命上限和接下来 6 秒的失血与蹲下止血。"),
            "leg_hit" => Native("用同一把枪分别击中腿部和身体，比较伤害。"),
            "weapon_scavenge" => Native("让目标捡一把敌人实际持有过的枪，开火后与自己的同款枪比较。"),
            "purchase_reserve" => Native("让目标实际购买一把枪，对照枪械的备弹、弹匣和易手后的状态。"),
            _ => Native(card.DetailedDescription)
        };
    }

    public static string? Denial(bool running, bool combat, bool alive, int ownedLevel, long expectedRevision, long actualRevision)
    {
        if (!running || !combat) return "请在随机乱斗正式交战时测试。";
        if (!alive) return "目标需要存活。";
        if (expectedRevision != 0 && expectedRevision != actualRevision) return "玩家状态已更新，请重新选择。";
        if (ownedLevel <= 0) return "目标没有可用的这张牌，请先给予或等封禁结束。";
        return null;
    }

    private static RandomManualTestPlan Effect(string instruction) => new(RandomManualTestRoute.Effect, instruction);
    private static RandomManualTestPlan Attributes(string instruction) => new(RandomManualTestRoute.Attributes, instruction);
    private static RandomManualTestPlan Native(string instruction, string? grenade = null) =>
        new(RandomManualTestRoute.Native, instruction, grenade);
}

public sealed partial class CaorenCupRandomPlugin
{
    private GameModeResult RunManualTest(CCSPlayerController target, RandomDebugRequest request)
    {
        _battleTesting = true;
        try { return RunIsolatedTest(target, request); }
        finally { _battleTesting = false; }
    }

    private GameModeResult RunIsolatedTest(CCSPlayerController target, RandomDebugRequest request)
    {
        var card = RandomCatalog.Find(request.BuffKey);
        if (card is null) return GameModeResult.Fail("请选择要测试的卡牌。");
        var id = Id(target);
        var view = _match.View(id, false);
        var denial = RandomManualTestPlan.Denial(IsRunning && _match.RoundOpen && view is not null,
            Rules() is { WarmupPeriod: false, FreezePeriod: false }, target.PawnIsAlive,
            _match.Level(id, card.Key), request.ExpectedRevision, view?.Revision ?? 0);
        if (denial is not null) return GameModeResult.Fail(denial);
        if (target.PlayerPawn.Value is not { IsValid: true } pawn) return GameModeResult.Fail("目标角色已失效。");
        var plan = RandomManualTestPlan.For(card);
        var result = plan.Route switch
        {
            RandomManualTestRoute.Activate => Activate(target, card.Key, view!.Revision),
            RandomManualTestRoute.Attributes => TestAttributes(target, pawn, card, plan),
            RandomManualTestRoute.Effect => RunManualEffect(target, pawn, card.Key)
                ? GameModeResult.Ok($"已执行效果。生命{pawn.Health}/{pawn.MaxHealth}，护甲{pawn.ArmorValue}。")
                : GameModeResult.Fail($"效果未生效：检查次数、冷却和条件。{plan.Instruction}"),
            _ => PrepareNativeTest(target, pawn, card, plan)
        };
        if (result.Success && plan.Route is RandomManualTestRoute.Activate or RandomManualTestRoute.Effect)
            AnnounceManualTest(target.PlayerName, card.Name, "手动触发");
        return result;
    }

    private void AnnounceManualTest(string player, string card, string action) =>
        AnnounceIntervention($"{player}：已{action}「{card}」，立即生效。");

    private GameModeResult TestAttributes(CCSPlayerController player, CCSPlayerPawn pawn,
        BuffDefinition card, RandomManualTestPlan plan)
    {
        float? BodyScale() => pawn.CBodyComponent?.SceneNode?.GetSkeletonInstance().Scale;
        var before = (pawn.Health, pawn.MaxHealth, pawn.ArmorValue, BodyScale());
        ApplyPawnAttributes(player);
        if (before != (pawn.Health, pawn.MaxHealth, pawn.ArmorValue, BodyScale()))
            AnnounceManualTest(player.PlayerName, card.Name, "刷新属性");
        return GameModeResult.Ok($"已重新应用当前属性。生命{pawn.Health}/{pawn.MaxHealth}，护甲{pawn.ArmorValue}。{plan.Instruction}");
    }

    private GameModeResult PrepareNativeTest(CCSPlayerController player, CCSPlayerPawn pawn, BuffDefinition card,
        RandomManualTestPlan plan)
    {
        if (plan.Grenade is not { } grenade || CaorenCupGrenadeSupply.Inventory(pawn).GetValueOrDefault(grenade) > 0)
            return GameModeResult.Ok($"等待实际操作：{plan.Instruction}");
        if (!TryGiveRandomGrenade(player, grenade))
            return GameModeResult.Fail($"道具槽满或无法补给。腾出道具槽后再试。{plan.Instruction}");
        AnnounceManualTest(player.PlayerName, card.Name, "补给测试道具");
        return GameModeResult.Ok($"已补给测试道具，等待实际操作：{plan.Instruction}");
    }

    private bool RunManualEffect(CCSPlayerController player, CCSPlayerPawn pawn, string key) => key switch
    {
        RandomCatalog.Reload => ApplyReloadRecovery(player, pawn),
        RandomCatalog.Medkit or "comeback" or "last_chance" => ApplyEmergencyCard(player, key),
        RandomCatalog.Ghost => Effect(Id(player), key, 1, 0, () => SpawnGhost(player)),
        "armor_buddy" => ArmorBuddy(player),
        "smoke_supply" or "arsenal" => GiveRoundSupplies(player, key),
        "legacy_double" => DeathSupplies(player, useLiveInventory: true),
        "kill_he" => KillSupplies(player, player),
        "field_repair" => ApplyReferenceKillHeal(player),
        "death_bombs" => pawn.AbsOrigin is { } blastOrigin && ApplyReferenceDeathBlast(player, blastOrigin),
        "timed_grenade" => ApplyReferenceTimedGrenade(player),
        "death_heal" => ApplyReferenceDeathHeal(player),
        RandomCatalog.TeamRescue => RescueTeam(player, excludeTarget: true),
        "cluster_he" => pawn.AbsOrigin is { } origin && TryClusterHe(player, origin),
        _ => false
    };
}
