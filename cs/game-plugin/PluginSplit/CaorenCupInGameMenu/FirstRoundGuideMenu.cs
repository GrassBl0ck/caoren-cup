using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Commands;
using CounterStrikeSharp.API.Modules.Commands;
using System.Collections;
using System.Reflection;

namespace CaorenCup.Features.InGameMenu;

public sealed partial class CaorenCupInGameMenuPlugin
{
    internal sealed record GuideLine(string Key, string Text, string? Heading = null);
    internal sealed record GuideCopy(string Title, string Flow, GuideLine[] Lines,
        string? Takeaway = null, string? ScrollHint = null);

    internal const int GuideLineSlots = 10;
    internal static readonly IReadOnlyDictionary<string, GuideCopy> FirstRoundGuideCopy =
        new Dictionary<string, GuideCopy>(StringComparer.OrdinalIgnoreCase)
        {
            ["unbalanced"] = new("非对称竞技",
                "两队人数不同。少人方开局获得技能点，半场落后的一方也会获得补偿。点数全队共用，队员可以自己出钱为全队买点。",
                [
                    new("/sp", "查看本队余额。", Heading: "按键和指令"),
                    new("/sp 1、/sp 3、/sp 5", "选择固定档，分别花 1、3、5 点。"),
                    new("/sp r", "随机花 0～5 点。每回合只能抽一次，不能和固定档混用。"),
                    new("/sp buy", "自己付款，为全队买 1 点，当回合就能用。"),
                    new("每人每回合限买 2 点", "少人方每点 $1200。多人方每多 1 人，每点就多花 $200。"),
                    new("例如 3 对 5", "3 人队每点 $1200，5 人队每点 $1600。")
                ], "全队每回合最多花 5 点。先和队友商量好，再由一人申请。",
                ScrollHint: "↓ 买点规则见下方"),
            ["infection"] = new("生化模式",
                "这局不用下包。CT 是守卫，T 是感染者。倒计时从 5 分钟开始。",
                [
                    new("守卫 · CT", "倒计时结束时还有一名守卫存活就赢。守卫只有一条命，阵亡后转为感染者。"),
                    new("感染者 · T", "阵亡后可反复复活。最后一名守卫战死就赢，同时到时也算感染者赢。"),
                    new("每次有效击杀 −0.5 秒", "守卫击杀感染者可以缩短倒计时。自杀、坠落和事件爆炸不计入。"),
                    new("看屏幕四角", "绿区归守卫，红区归感染者，灰区无人占领。半透明墙提示另一侧的颜色，不挡路。"),
                    new("连续独占 1 秒", "进入敌方区域后，只有己方在场才能夺取。离开或遇到争夺，进度就会重置。双方出生点不能抢。"),
                    new("守卫补给", "可以随地免费购买装备，普通武器备弹无限。夺回红区能减少前线复活点。深入 T 出生点会减速并降低伤害。", Heading: "注意事项"),
                    new("感染者复活", "通常持刀，偶尔有额外装备。新红区预警结束后才开放复活。没有合适的前线位置时会在后方复活。"),
                    new("出生保护", "移动或攻击会解除保护。"),
                    new("天降 C4", "留意事件提示。看到「天降 C4」时，双方都要离开预警区域。", Heading: "其他帮助")
                ], ScrollHint: "↓ 事件提示见下方"),
            ["chaos"] = new("规则轮盘",
                "先看本轮目标，再决定怎么打。双方使用同一套玩法，额外搭配最多三条小修改。",
                [
                    new("看上方", "爆破按原目标；限时赛看本轮击杀或积分。狂欢结束会全员归位，再打爆破。", Heading: "你的目标和注意事项"),
                    new("看下方", "阵营图标两侧是个人状态，左下是小修改。中上方的预警优先处理。"),
                    new("/chaosinfo", "揭晓后查看完整规则。输入 /atlas 可自由查阅全部玩法。", Heading: "其他帮助")
                ], "按住 HUD 查看规则，松开返回；技能键按自己的客户端设置。"),
            ["random"] = new("随机乱斗",
                "冻结时点击整张卡购买。每回合强化累积，换边也保留。解冻后只可查看或发动技能。",
                [
                    new("赚强化券", "直接击杀 +2，被敌方击杀、助攻、安包或拆包各 +1。实际余额和表现上限看左下角。", Heading: "强化券的获取"),
                    new("买牌与升级", "再买同名牌即可升级。定向回合在「我的构筑」中点亮的卡可直接升级。", Heading: "数值和机制规范"),
                    new("/randombuffs、/ccmenu", "打开商店或查看构筑。输入 /atlas 可查图鉴，不花券。", Heading: "按键和指令"),
                    new("/rbkeys", "查看三个主动技能键。")
                ], "技能最多三个。第四张主动牌需选择替换或放弃；键位可在客户端「账户中心 → 游戏键位」设置。"),
            ["ability"] = new("异能模式",
                "各职业分工不同。被动技能满足条件就生效，主动技能攒够充能后手动释放。",
                [
                    new("/ability_me", "在房间完成职业禁选和分配后，查看自己的职业。"),
                    new("职业配合", "根据职业特点和队友分工，选好发动技能的时机。", Heading: "你的目标和注意事项"),
                    new("击杀或阵亡 +2 点", "回合结束每人再得 1 点。充能有上限，点数和条件看屏幕。", Heading: "数值规范"),
                    new("/ult", "也可按职业主动键。交战时须存活，每回合最多成功一次。", Heading: "按键和指令"),
                    new("/charge buy", "存活时在购买时间内到购买区买 1 点充能，每回合限买一次。"),
                    new("首购 $1000", "每买一次，你的下次价格就涨 $500，不影响队友。")
                ], "价格不封顶，换边不重置。新比赛从 $1000 重新算。",
                ScrollHint: "↓ 充能价格见下方"),
            ["undercover"] = new("卧底模式",
                "先在网页查看自己的身份。每队有士兵和卧底，参赛人数不超过 8 人时不设侦探。不要在公屏透露身份或任务。",
                [
                    new("士兵", "帮本队赢下回合，也要留意两边谁在反复做不寻常的事。", Heading: "你的目标和注意事项"),
                    new("卧底", "在网页查看九宫格任务，尽量把任务藏在正常行动里。横、竖、斜都能连线，差一格可以优先补齐。"),
                    new("侦探", "第 12 回合结束后有 45 秒向主持人提问。猜任务目标即可，不必猜准次数和细节。"),
                    new("第二问扣 12 分", "第一问回答「是」或「部分是」，问答就结束。若回答「否」，则进入第二问。主持人回答第二问后才扣分。"),
                    new("个人得分", "赛后分别指认己方和对方的卧底，按个人总分决定优胜者。下表中负数表示扣分。", Heading: "数值规范")
                ], ScrollHint: "↓ 向下滚动查看得分表")
        };

    private readonly IMenuHudSurface _firstGuideSurface = new CustomHudMenuSurface("panorama/layout/custom_game/caoren_first_round_guide.xml");
    internal readonly record struct GuideWindow(string ModeId, long? Sequence, bool ReturnToDraft = false)
    {
        public bool IsReplay => Sequence is null;

        internal bool ShouldReturnToDraft(bool exitAll) =>
            !exitAll && ModeId == "random" && ReturnToDraft && IsReplay;

        internal bool Confirm(ulong player, ICaorenCupFirstRoundGuide? service)
        {
            if (Sequence is not { } sequence) return true;
            return service is not null && service.ViewFor(player)?.Sequence == sequence &&
                service.Acknowledge(player, sequence);
        }
    }

    private readonly Dictionary<ulong, GuideWindow> _openFirstGuides = [];
    private bool _helpAlias;
    private float _nextFirstGuideUpdate;
    private bool _resumeDraft;
    private static bool DraftOnHold => CaorenCupFirstRoundGuideAccess.TryGet()?.HoldsRoundPresentation("random") == true;

    private bool FirstRoundGuideOwnsInput(CCSPlayerController player) => _openFirstGuides.ContainsKey(player.SteamID);

    private static bool FirstRoundGuidePending(CCSPlayerController player) =>
        CaorenCupFirstRoundGuideAccess.TryGet()?.ViewFor(player.SteamID) is not null;

    private void RegisterFirstRoundGuideMenu()
    {
        AddCommand("css_cchelp", "重看本局玩法指引；/cchelp reset 重置当前模式", OnGuideCommand);
        RegisterEventHandler<EventRoundStart>((_, _) =>
        {
            Server.NextFrame(NotifyLateReaders);
            return HookResult.Continue;
        });
        RegisterListener<Listeners.OnMapStart>(_ => _nextFirstGuideUpdate = 0);
        RegisterListener<Listeners.OnMapEnd>(ClearFirstGuides);
    }

    private void TickFirstGuide()
    {
        if (Server.CurrentTime < _nextFirstGuideUpdate) return;
        _nextFirstGuideUpdate = Server.CurrentTime + .1f;
        RefreshFirstGuides();
        if (_resumeDraft && !DraftOnHold)
        {
            _resumeDraft = false;
            OpenRoundRandomMenus();
        }
    }

    private void RegisterGuideHelpAlias()
    {
        if (_helpAlias || !CanRegisterHelp(CommandManager)) return;
        AddCommand("css_help", "重看本局玩法指引", OnGuideCommand);
        _helpAlias = true;
    }

    // CSS 381 exposes registration but no public lookup. If the registry changes, keep /cchelp only.
    internal static bool CanRegisterHelp(ICommandManager manager)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var registry = manager.GetType().GetField("_inner", flags)?.GetValue(manager) ?? manager;
        return registry.GetType().GetField("_commandDefinitions", flags)?.GetValue(registry) is IDictionary commands
            && !commands.Contains("css_help") && !commands.Contains("help");
    }

    internal static string? GuideTitle(string? modeId, bool helpAlias) =>
        modeId is not null && FirstRoundGuideCopy.TryGetValue(modeId, out var copy)
            ? $"{copy.Title}　·　{(helpAlias ? "/help" : "/cchelp")} 可重看" : null;

    private static string? ActiveGuideMode() =>
        CaorenCupMatchAdministration.GetActiveGameModeId(CaorenCupCoreAccess.TryGet()?.GameModes);

    private void OnGuideCommand(CCSPlayerController? player, CommandInfo command)
    {
        if (player is null || !IsHuman(player)) return;
        var automatic = CaorenCupFirstRoundGuideAccess.TryGet()?.ViewFor(player.SteamID);
        var mode = automatic?.ModeId ?? ActiveGuideMode();
        if (mode is null || !FirstRoundGuideCopy.ContainsKey(mode))
        {
            CaorenCupChat.Reply(player, "当前模式没有赛前指引。用 /helpall 查看指令。");
            return;
        }
        if (command.ArgCount == 2 && command.GetArg(1).Equals("reset", StringComparison.OrdinalIgnoreCase) &&
            mode is "random" or "chaos")
        {
            try
            {
                if (CaorenCupPreferencesAccess.TryGet() is not IGuidePreferences settings) return;
                settings.ResetGuide(player.SteamID, mode);
                CaorenCupChat.Reply(player, "已重置本模式指引。下一场首次参与时重新显示。");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { CaorenCupChat.Reply(player, "指引记录未能保存，请稍后重试。"); }
            return;
        }
        if (FirstRoundGuideOwnsInput(player) && _firstGuideSurface.IsAlive) return;
        var sid = player.SteamID.ToString();
        if (IsVoteDraftAwaitingInput(sid) || _chatRelays.ContainsKey(sid))
        {
            CaorenCupChat.Reply(player, "请先完成或取消聊天输入，再查看指引。");
            return;
        }
        bool returnToDraft = mode == "random" && _personalViews.GetValueOrDefault(sid) == PersonalView.Random;
        if (!ShowGuide(player, new(mode, automatic?.Sequence, returnToDraft)))
            CaorenCupChat.Reply(player, "指引界面暂时无法打开，请稍后重试。");
    }

    private void RefreshFirstGuides()
    {
        var service = CaorenCupFirstRoundGuideAccess.TryGet();
        var mode = _openFirstGuides.Count == 0 ? null : ActiveGuideMode();
        foreach (var player in VoteHumans().Where(player => player.Connected == PlayerConnectedState.Connected))
        {
            var guide = service?.ViewFor(player.SteamID);
            var open = _openFirstGuides.TryGetValue(player.SteamID, out var current);
            if (guide is null)
            {
                if (open && current.IsReplay && current.ModeId == mode)
                {
                    if (!_firstGuideSurface.IsAlive) ShowGuide(player, current);
                    continue;
                }
                if (open && !current.IsReplay && current.ModeId == mode)
                    GuideTips.Remember(player, current.ModeId, "start");
                CloseFirstGuide(player.SteamID, player);
                continue;
            }
            if (open && current.Sequence == guide.Sequence && _firstGuideSurface.IsAlive) continue;
            ShowGuide(player, new(guide.ModeId, guide.Sequence));
        }
        if (_openFirstGuides.Count == 0 && _firstGuideSurface.IsAlive) _firstGuideSurface.RemoveEntity();
    }

    private bool ShowGuide(CCSPlayerController player, GuideWindow window)
    {
        if (!_enabled || !FirstRoundGuideCopy.TryGetValue(window.ModeId, out var copy)) return false;
        _firstGuideSurface.EnsureEntity();
        if (!_firstGuideSurface.IsAlive) return false;
        CloseAtlas(player);
        ForgetCombat(player);
        ClosePersonalMenu(player);
        CloseVotePage(player);
        ClosePlayerMenu(player);
        CloseHeldMatchMenu(player.SteamID.ToString(), player);
        _firstGuideSurface.SetVariable(player, "guide_mode_title", GuideTitle(window.ModeId, _helpAlias)!);
        _firstGuideSurface.SetVariable(player, "guide_mode_flow", copy.Flow);
        // Native labels reflow independently; CustomHud does not allow inline HTML.
        for (int i = 0; i < GuideLineSlots; i++)
        {
            var line = i < copy.Lines.Length ? copy.Lines[i] : null;
            _firstGuideSurface.SetClass(player, $"guide_line_{i}", "Hidden", line is null);
            if (line is null) continue;
            _firstGuideSurface.SetClass(player, $"guide_heading_{i}", "Hidden", line.Heading is null);
            if (line.Heading is not null)
                _firstGuideSurface.SetVariable(player, $"guide_heading_{i}", line.Heading);
            _firstGuideSurface.SetVariable(player, $"guide_key_{i}", line.Key);
            var text = line.Key == "/rbkeys" ? GuideTips.Keys(RandomSkillKeyDirectory.Read(player.SteamID)) : line.Text;
            _firstGuideSurface.SetVariable(player, $"guide_text_{i}", text);
        }
        bool undercover = window.ModeId.Equals("undercover", StringComparison.OrdinalIgnoreCase);
        _firstGuideSurface.SetClass(player, "guide_score_header", "Hidden", !undercover);
        _firstGuideSurface.SetClass(player, "guide_scores", "Hidden", !undercover);
        _firstGuideSurface.SetClass(player, "guide_scroll_hint", "Hidden", copy.ScrollHint is null);
        if (copy.ScrollHint is not null)
            _firstGuideSurface.SetVariable(player, "guide_scroll_hint", copy.ScrollHint);
        _firstGuideSurface.SetClass(player, "dialog", "UndercoverGuide", undercover);
        _firstGuideSurface.SetClass(player, "dialog", "InfectionGuide", window.ModeId.Equals("infection", StringComparison.OrdinalIgnoreCase));
        _firstGuideSurface.SetClass(player, "guide_takeaway", "Hidden", copy.Takeaway is null);
        if (copy.Takeaway is not null)
            _firstGuideSurface.SetVariable(player, "guide_mode_controls", copy.Takeaway);
        _firstGuideSurface.SetClass(player, "dialog", "Hidden", false);
        _firstGuideSurface.SetInputCapture(player, true);
        _openFirstGuides[player.SteamID] = window;
        return true;
    }

    private bool HandleFirstGuideClick(CCSPlayerController player, CCSCustomHudLayout layout, string buttonId)
    {
        if (!_firstGuideSurface.IsOurLayout(layout)) return false;
        if (buttonId is "first_guide_done" or "first_guide_skip") DismissGuide(player);
        return true;
    }

    private void DismissGuide(CCSPlayerController player, bool exitAll = false)
    {
        if (!_openFirstGuides.TryGetValue(player.SteamID, out var window) ||
            !window.Confirm(player.SteamID, CaorenCupFirstRoundGuideAccess.TryGet())) return;
        if (!window.IsReplay) GuideTips.Remember(player, window.ModeId, "start");
        CloseFirstGuide(player.SteamID, player);
        if (window.ShouldReturnToDraft(exitAll))
            OpenRoundRandomMenus(player);
    }

    private void CloseFirstGuide(ulong steamId, CCSPlayerController? player)
    {
        if (!_openFirstGuides.Remove(steamId) || player is not { IsValid: true }) return;
        _firstGuideSurface.SetClass(player, "dialog", "Hidden", true);
        _firstGuideSurface.ReleaseInput(player);
    }

    private void ClearFirstGuides()
    {
        _resumeDraft = false;
        _nextFeatureTip.Clear();
        _openFirstGuides.Clear();
        _firstGuideSurface.RemoveEntity();
    }
}
