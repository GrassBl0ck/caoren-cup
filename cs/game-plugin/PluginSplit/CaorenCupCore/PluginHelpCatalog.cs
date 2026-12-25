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

    internal static IReadOnlyList<string> ModeCommandIds { get; } =
        ["competitive", "unbalanced", "deathmatch", "warmup", "random", "chaos", "duel", "rush", "infection", "ability"];

    private static readonly Dictionary<string, string> ModeAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["comp"] = "competitive",
        ["unb"] = "unbalanced",
        ["dm"] = "deathmatch"
    };

    internal static string ResolveMode(string? name)
    {
        var key = name?.Trim() ?? string.Empty;
        return ModeAliases.GetValueOrDefault(key) ?? key.ToLowerInvariant();
    }

    internal static IEnumerable<string> RenderGameModes(IReadOnlyList<GameModeDescriptor> modes)
    {
        yield return "/gm：查看当前模式、状态和用法。选择、启动和停止仅限管理员。";
        var available = modes.Where(mode => mode.Available).ToArray();
        foreach (var mode in available)
        {
            var alias = ModeAliases.FirstOrDefault(pair => pair.Value == mode.Id).Key;
            var selector = alias is null ? $"/gm {mode.Id}" : $"/gm {mode.Id}（/gm {alias}）";
            yield return mode.WaitingOnly ? $"{selector}：切到{mode.DisplayName}。"
                : $"{selector}：选择{mode.DisplayName}。";
        }
        yield return "/gm：直接输入 /<模式名> 查看该模式的指令。";
        yield return "/gm status 查状态；/gm start 启动已选模式；/gm stop 停止并回无限热身。";
    }

    internal static IEnumerable<string> RenderModeCommands(GameModeDescriptor mode)
    {
        yield return $"{mode.DisplayName}（/{mode.Id}）指令";
        yield return mode.WaitingOnly ? $"/gm {mode.Id}：由管理员切入，立即运行。"
            : $"/gm {mode.Id}：管理员选择一次，换图或修改设置后用 /{mode.Id} start 或 /gm start 开始热身。";
        if (mode.Id is "random" or "chaos")
        {
            yield return "管理员赛前改值后，本服跨局保留；客户端和指令开赛共用。";
            yield return $"/{mode.Id} reset：恢复本模式服主配置，保留本机预设。";
        }
        switch (mode.Id)
        {
            case "chaos":
                yield return "/chaos interval <1–5>：每组持续的回合数。注意脚底固定两回合交换身份。";
                yield return "/chaos preset 疯狂轮盘：只改五档概率，保留间隔和启用池。";
                yield return "/chaosnext F32 H01 H05：开赛后指定下一组完整玩法和 0～3 条小修改。";
                yield return "/chaosnext repeat 或 cancel：重复当前组或取消待执行的指定组。";
                yield return "/chaosinfo：查看当前生效的规则轮盘效果。";
                yield break;
            case "random":
                yield return "/random css_random_income 8：将每人每回合的基础券设为 8 张。";
                yield return "/randombuffs：打开强化菜单；/rbkeys：查主动技能键位。";
                yield return "/rbskill <技能名>：发动指定主动技能；/rbcast <1–3>：按槽发动。";
                break;
            case "unbalanced":
                yield return "/sp：查看技能点和可用操作。";
                break;
            case "ability":
                yield return "/ability_me：查看职业；/ult：使用主动技能；/charge buy：购买充能。";
                yield return "/ability_role <玩家> <职业>：管理员分配职业；/ability_roles：查看分配。";
                break;
            case "duel":
            case "infection":
                yield break;
        }

        var editable = mode.Cvars.Where(option => option.GameEditable).ToArray();
        if (editable.Length == 0) yield break;
        yield return $"/{mode.Id} <参数名> <值>：管理员在热身前设置本模式参数。";
        foreach (var option in editable)
        {
            var meaning = option.Name switch
            {
                "mp_freezetime" => "每回合开打前冻结秒数",
                "mp_roundtime_defuse" => "爆破图每回合分钟数",
                "mp_round_restart_delay" => "回合间等待秒数",
                "mp_maxrounds" => "常规回合总数",
                "mp_halftime" => "是否中场换边（0 否，1 是）",
                "mp_warmuptime" => "开赛前热身秒数",
                "mp_startmoney" => "开局金钱",
                "mp_buytime" => "每回合购买时长（秒）",
                "mp_buy_anywhere" => "是否允许在购买区以外购买（0 否，1 是）",
                "mp_autoteambalance" => "是否自动平衡队伍（0 否，1 是）",
                "mp_limitteams" => "两队允许的人数差（0 不限制）",
                _ => "模式设置",
            };
            var range = option.MinimumValue is not null && option.MaximumValue is not null
                ? $"，范围 {option.MinimumValue}–{option.MaximumValue}" : string.Empty;
            yield return $"{option.Name}：{meaning}。默认 {option.DefaultValue}{range}。";
        }
    }
}
