using CaorenCup.Contracts;

namespace CaorenCup.Core;

internal static class PluginHelpCatalog
{
    // Runtime registry key → actual command, independently of /info lookup names.
    private static readonly (string Key, string Name, string Purpose, string Command)[] Modifications =
    [
        ("FireHealFeature", "火疗与火伤", "改变火焰伤害或改为回血", "/fh <对象> <倍率>"),
        ("BleedFeature", "流血与回血", "定时扣血或回血", "/bleed <对象> <间隔> <增减值>"),
        ("KillHealFeature", "击杀状态变更", "击杀后回血或扣血", "/kh <对象> [增减值]"),
        ("OneHpFeature", "转生与亡语", "死亡后复活或自爆", "/1hp <对象> <转生1/自爆2> [参数]"),
        ("LhImmFeature", "名刀无敌", "挡住致命伤害并短暂无敌", "/lhimm <对象> <秒数> <额外速度%>"),
        ("HeadSizeFeature", "头部缩放", "自动或指定玩家、阵营缩放头部", "/hd 1 [强度] 或 /hd 2 <对象> <倍率>"),
        ("FriendsVineFeature", "阵营体型循环缩放", "让同队玩家周期性变大变小", "/fv <最小倍数> <最大倍数> <周期秒数>"),
        ("DoubleJumpFeature", "二段跳", "允许在空中追加跳跃", "/dj <对象> <次数> [向上速度] [上升时可跳true/false]"),
        ("MovementRulesFeature", "全局移动规则", "调整重力、跳跃和移动速度等", "/move <项目> <值>"),
        ("DamageFeature", "伤害与锁血", "调整受伤倍率和血量损失上限", "/dmg <对象> <倍率> <上限> <秒数>"),
        ("FriendlyFireFeature", "友军伤害", "调整友伤和队友能否被击杀", "/ffire <对象> <倍率> <能否击杀0/1>"),
        ("IncDmgFeature", "动态时间伤害", "让伤害随回合时间变化", "/incdmg <对象> [每5秒倍率]"),
        ("ModifierFeature", "全局战斗规则", "调整爆头、吸血、自伤等", "/combat <项目> <参数>"),
        ("ArmorFeature", "护甲耐久", "调整买防弹衣后的护甲值", "/armor <对象> <耐久>"),
        ("AmmoFeature", "弹药与道具保留", "按概率保留子弹或道具", "/ammo <对象> [子弹概率] [道具概率]"),
        ("SmokeFeature", "烟雾规则", "改变烟雾时长和烟内血量变化", "/smoke <对象> <秒数> <增减值>"),
        ("EspFeature", "敌方透视", "让指定阵营隔墙看到敌人", "/esp <对象> [距离] [模式]"),
        ("KbFeature", "伤害击退", "命中时击退目标", "/kb <对象> [水平力] [垂直力] [友伤开关] [伤害倍数]"),
        ("BladeAuraFeature", "无极剑气", "挥刀时发出剑气", "/aura <对象> [击退开关] [衰减倍率] [最低伤害]"),
        ("WeaponSpeedFeature", "武器速度", "调整切枪和射击速度", "/wspd <对象> <切枪速度> <射速>"),
        ("AccuracyFeature", "武器精准", "调整移动精准惩罚和后坐力", "/acc <对象> <移动惩罚> <后坐力>"),
        ("LoadoutFeature", "默认装备", "调整发放装备和购买规则", "/loadout <项目> <参数>"),
        ("MoneyFeature", "经济倍率", "调整金钱奖励倍率", "/cash <对象> <倍率> [回合奖励开关]"),
        ("PresetFeature", "玩法预设", "一次应用一组玩法设置", "/preset <名称或编号> <对象>（/preset list scoped 查可选项）"),
    ];

    internal static IEnumerable<string> Render(IReadOnlyList<CaorenCupModuleDescriptor> modules)
    {
        yield return "=== 草台杯 规则与效果 ===";
        var loaded = modules.Select(module => module.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Modifications)
            if (loaded.Contains(entry.Key))
                yield return $"{entry.Name}｜{entry.Purpose}｜{entry.Command}";
        if (loaded.Contains("LoadoutFeature")) yield return "医疗针｜发给队伍或玩家，使用后生效｜/hs 对象 heal/reg/imm/res";
        yield return "全局血量上下限｜限制模块回血和扣血｜/hpcap <最小血量> <最大血量>";
    }

    internal static IEnumerable<string> RenderGameModes(IReadOnlyList<GameModeDescriptor> modes, IReadOnlyList<CaorenCupModuleDescriptor> modules)
    {
        yield return "=== 草台杯 比赛模式 ===";
        yield return "/gm（/gamemode）：查看帮助；选择、开局、停止和查模式状态仅限管理员。";
        var available = modes.Where(mode => mode.Available).ToArray();
        if (available.Length == 0) yield return "当前没有注册且可用的比赛模式。";
        foreach (var mode in available)
            yield return mode.Id == "duel"
                ? "/gm duel：选择单挑（管理员）；选择后用 /gm start 开始热身。"
                : $"/gm {mode.Id}：选择{mode.DisplayName}。";
        if (available.Any(mode => mode.Id == "duel"))
            yield return "/gm duel help：所有玩家可查看单挑帮助；其他单挑子命令仅限管理员。";
        else
            yield return "单挑：本服当前不可用；可用时在此列出。";
        if (available.Any(mode => mode.Id == "unbalanced"))
            yield return "阵营技能点｜非对称竞技默认开启｜.sp 1/3/5/rand 使用；/sp buy <1～5> 购买；管理员 /sp 管理。";
        yield return "/gm status 查状态；/gm start 启动已选模式；/gm stop 停止。";
        yield return "正式比赛：管理员 /pause（/p）、/unpause（/up）；玩家冻结时间可用 /tac（战术）、/tech（技术）。";
        yield return "/ccrestore <回合数>：恢复自动回合备份（管理员）。";
        yield return "其他小游戏｜已安装小游戏插件时，用 /minigames 查看列表。";
        var loaded = modules.Select(module => module.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (loaded.Contains("BombQuizFeature"))
        {
            yield return "=== 小玩法（不切换比赛模式） ===";
            yield return "黑客攻防｜下包后参与答题｜管理员 /bq <题型组合> [强制秒数] [CT延迟秒数]；/bq 0 关闭。";
        }
    }
}
