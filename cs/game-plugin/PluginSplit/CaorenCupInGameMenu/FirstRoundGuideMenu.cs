using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Features.InGameMenu;

public sealed partial class CaorenCupInGameMenuPlugin
{
    private sealed record GuideCopy(string Title, string Flow, string Goals, string Controls, string? Rules = null);

    private static readonly IReadOnlyDictionary<string, GuideCopy> FirstRoundGuideCopy =
        new Dictionary<string, GuideCopy>(StringComparer.OrdinalIgnoreCase)
        {
            ["competitive"] = new("竞技",
                "按本场地图和阵营进入对局。每回合交战，按本场设置换边和结算。",
                "进攻方推进并尝试安包；防守方守点，炸弹安下后及时拆除。回合胜负累积为比赛比分。",
                "按 CS2 原有键位操作。用 /cm 查看本局可用操作，投票用 /cv。"),
            ["unbalanced"] = new("非对称竞技",
                "两边人数可以不相等，仍按本场竞技规则打回合并结算比分。",
                "人数较少的一方可能获得技能点等补偿。和队友一起决定技能点的用途；发起全队购买后按提示确认。",
                "用 /sp 查技能点、可用项目和操作指令；根据当前时机和剩余额度使用。"),
            ["rush"] = new("RUSH",
                "在本场指定地图进行进攻与防守，按赛制打回合、换边并结算比分。",
                "进攻方尽快突破并完成本图目标；防守方拖延和阻止目标达成。观察本回合地图和服务器提示。",
                "用 CS2 原有按键移动、攻击和操作目标。用 /cm 查本局可用指令。"),
            ["duel"] = new("单挑",
                "在同一地图分武器阶段打回合，完成本场配置的全部回合后按比分结算。",
                "按当前阶段的枪械规则交战；一些换枪选择只在下一回合生效。双方协商类武器按提示确认。",
                "用 /duel 查本模式规则，用 /guns 查可选枪械。"),
            ["chaos"] = new("规则轮盘",
                "全场共用一组规则。换组时卡牌分批划过，开打前没播完就用小窗继续；本轮规则已生效。",
                "看到规则再决定怎么打。卡面给机制摘要，聊天公布细节和实际数值；输赢仍按本场赛制结算。",
                "用 /chaosinfo 回看当前效果。轮盘自动抽取，没有需要按键选牌的步骤。"),
            ["random"] = new("随机乱斗",
                "比赛打满24回合。首回合看完或跳过指引后打开选牌，之后在回合冻结期自动打开。",
                "每回合最多购买两张强化，同名强化每回合限购一次。买满两张或主动跳过才算选完，关闭选牌不算。",
                "用 /randombuffs 打开选牌，用 /rbkeys 查看主动技能键。也可以输入 /rbskill 加技能名发动。",
                "距离：没有加减速时，持刀在平地直走1秒约250单位。\n" +
                "百分比：未另行说明时按基础值计算。先结算基础属性升级，再按该数值计算强化的百分比加成。\n" +
                "联动：一个强化的效果可以触发其他强化，但必须满足后者的条件，并遵守牌面明说的限制。效果不会无限循环；牌面明确写出的限次连锁照常结算。"),
            ["ability"] = new("异能模式",
                "在房间完成职业禁选和分配，开打前核对自己的职业。比赛仍按本局地图目标、回合和阵营结算。",
                "不同职业有不同被动与主动效果。看清技能说明、可用时机和充能，再决定何时使用。",
                "用 /ability_me 查自己的职业，/ult 发动主动技能，在战斗 HUD 看充能；需要时用 /charge buy 购买。"),
            ["undercover"] = new("卧底模式",
                "分队、选图、选边后获知自己的身份。赛中照常打竞技回合，并在指定阶段处理秘密任务或问答；终局指认后结算角色分。",
                "士兵帮本队获胜并判断卧底；卧底隐藏身份、完成秘密任务；侦探用问答和线索判断卧底，并于终局指认。",
                "留意自己的私密提示和网页任务页，按本局提示操作。不要公开身份或任务；角色、问答和计分见客户端手册。"),
        };

    private readonly IMenuHudSurface _firstGuideSurface = new CustomHudMenuSurface("panorama/layout/custom_game/caoren_first_round_guide.xml");
    private readonly Dictionary<ulong, long> _openFirstGuides = [];
    private float _nextFirstGuideUpdate;

    private bool FirstRoundGuideOwnsInput(CCSPlayerController player) => _openFirstGuides.ContainsKey(player.SteamID);

    private static bool FirstRoundGuidePending(CCSPlayerController player) =>
        CaorenCupFirstRoundGuideAccess.TryGet()?.ViewFor(player.SteamID) is not null;

    private void RegisterFirstRoundGuideMenu()
    {
        RegisterListener<Listeners.OnTick>(() =>
        {
            if (Server.CurrentTime < _nextFirstGuideUpdate) return;
            _nextFirstGuideUpdate = Server.CurrentTime + .1f;
            RefreshFirstGuides();
        });
        RegisterListener<Listeners.OnMapStart>(_ => _nextFirstGuideUpdate = 0);
        RegisterListener<Listeners.OnMapEnd>(ClearFirstGuides);
    }

    private void RefreshFirstGuides()
    {
        var service = CaorenCupFirstRoundGuideAccess.TryGet();
        foreach (var player in VoteHumans().Where(player => player.Connected == PlayerConnectedState.Connected))
        {
            var guide = service?.ViewFor(player.SteamID);
            if (guide is null || !FirstRoundGuideCopy.TryGetValue(guide.ModeId, out var copy))
            {
                CloseFirstGuide(player.SteamID, player);
                continue;
            }
            if (_openFirstGuides.GetValueOrDefault(player.SteamID) == guide.Sequence && _firstGuideSurface.IsAlive) continue;
            _firstGuideSurface.EnsureEntity();
            if (!_firstGuideSurface.IsAlive) continue;
            var steamId = player.SteamID.ToString();
            ForgetCombat(player);
            ClosePersonalMenu(player);
            CloseVotePage(player);
            ClosePlayerMenu(player);
            CloseHeldMatchMenu(steamId, player);
            _firstGuideSurface.SetVariable(player, "guide_mode_title", copy.Title);
            _firstGuideSurface.SetVariable(player, "guide_mode_flow", copy.Flow);
            _firstGuideSurface.SetVariable(player, "guide_mode_goals", copy.Goals);
            _firstGuideSurface.SetVariable(player, "guide_mode_controls", copy.Controls);
            _firstGuideSurface.SetVariable(player, "guide_mode_rules", copy.Rules ?? "");
            _firstGuideSurface.SetClass(player, "guide_rules", "Hidden", copy.Rules is null);
            _firstGuideSurface.SetClass(player, "dialog", "Hidden", false);
            _firstGuideSurface.SetInputCapture(player, true);
            _openFirstGuides[player.SteamID] = guide.Sequence;
        }
        if (_openFirstGuides.Count == 0 && _firstGuideSurface.IsAlive) _firstGuideSurface.RemoveEntity();
    }

    private bool HandleFirstGuideClick(CCSPlayerController player, CCSCustomHudLayout layout, string buttonId)
    {
        if (!_firstGuideSurface.IsOurLayout(layout)) return false;
        if (buttonId is not ("first_guide_done" or "first_guide_skip") || !_openFirstGuides.TryGetValue(player.SteamID, out var sequence))
            return true;
        var service = CaorenCupFirstRoundGuideAccess.TryGet();
        var guide = service?.ViewFor(player.SteamID);
        if (guide?.Sequence != sequence || service?.Acknowledge(player.SteamID, sequence) != true) return true;
        CloseFirstGuide(player.SteamID, player);
        if (guide.ModeId == "random") OpenRoundRandomMenus(player);
        return true;
    }

    private void CloseFirstGuide(ulong steamId, CCSPlayerController? player)
    {
        if (!_openFirstGuides.Remove(steamId) || player is not { IsValid: true }) return;
        _firstGuideSurface.SetClass(player, "dialog", "Hidden", true);
        _firstGuideSurface.ReleaseInput(player);
    }

    private void ClearFirstGuides()
    {
        _openFirstGuides.Clear();
        _firstGuideSurface.RemoveEntity();
    }
}
