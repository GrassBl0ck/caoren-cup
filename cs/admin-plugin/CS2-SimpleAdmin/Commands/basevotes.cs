using CaorenCup.Contracts;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Translations;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Menu;

namespace CS2_SimpleAdmin;

public partial class CS2_SimpleAdmin
{
    /// <summary>
    /// Handles the vote command, creates voting menu for players, and collects answers.
    /// Displays results after timeout and resets voting state.
    /// </summary>
    /// <param name="caller">The player/admin who initiated the vote, or null for console.</param>
    /// <param name="command">Command object containing question and options.</param>
    [RequiresPermissions("@css/generic")]
    [CommandHelper(minArgs: 2, usage: "<question> [... options ...]", whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void OnVoteCommand(CCSPlayerController? caller, CommandInfo command)
    {
        if (_localizer == null) return;
        if (caller != null && SilentPlayers.Contains(caller.Slot))
        {
            CaorenCupChat.Reply(caller, "请先退出隐身再发起公开投票。");
            return;
        }
        if (VoteInProgress)
        {
            CaorenCupChat.Reply(caller, "已有投票进行中，请在结束后重试。");
            return;
        }

        var question = command.GetArg(1);
        var answers = Enumerable.Range(2, Math.Max(0, command.ArgCount - 2)).Select(command.GetArg).ToArray();
        if (string.IsNullOrWhiteSpace(question) || !AdminBallot.IsValid(answers))
        {
            CaorenCupChat.Reply(caller, "请输入投票问题和选项，选项不能为空或重复。");
            return;
        }

        Helper.LogCommand(caller, command);
        var ballot = new AdminBallot(VoteAnswers);
        _currentBallot = ballot;
        VoteInProgress = true;
        foreach (var answer in answers) VoteAnswers.Add(answer, 0);

        // A map change cancels the timer; old menus must not count towards the next vote.
        AddTimer(30, () =>
        {
            if (_currentBallot != ballot) return;
            var results = VoteAnswers.ToArray();
            ResetAdminVote();
            foreach (var player in Helper.GetValidPlayers())
            {
                using var culture = new WithTemporaryCulture(player.GetLanguage());
                SendVoteMessage(player, "sa_admin_vote_message_results", question);
                foreach (var (key, value) in results)
                    SendVoteMessage(player, "sa_admin_vote_message_results_answer", key, value);
            }
        }, CounterStrikeSharp.API.Modules.Timers.TimerFlags.STOP_ON_MAPCHANGE);

        string callerName = caller == null ? _localizer["sa_console"] : caller.PlayerName;
        Helper.PrintToCenterAll(_localizer["sa_admin_vote_message", callerName, question]);
        foreach (var player in Helper.GetValidPlayers())
        {
            using var culture = new WithTemporaryCulture(player.GetLanguage());
            var voteMenu = Helper.CreateMenu(_localizer["sa_admin_vote_menu_title", question]);
            foreach (var answer in answers)
            {
                voteMenu.AddMenuOption(answer, (voter, option) =>
                {
                    if (_currentBallot == ballot && ballot.TryVote(voter.SteamID, answer))
                        option.Disabled = true;
                });
            }
            voteMenu.PostSelectAction = PostSelectAction.Close;
            SendVoteMessage(player, "sa_admin_vote_message", callerName, question);
            voteMenu.Open(player);
        }
    }

    private static AdminBallot? _currentBallot;

    private static void ResetAdminVote()
    {
        _currentBallot = null;
        VoteInProgress = false;
        VoteAnswers.Clear();
    }

    private static void SendVoteMessage(CCSPlayerController player, string key, params object[] args)
    {
        if (_localizer == null) return;
        CaorenCupChat.Send(CaorenCupChat.StripChatColors(_localizer[key, args]),
            CaorenCupChatAudience.Global, player.PrintToChat);
    }
}

internal sealed class AdminBallot(Dictionary<string, int> answers)
{
    private readonly HashSet<ulong> _voters = [];

    public static bool IsValid(string[] options) =>
        options.Length > 0 && !options.Any(string.IsNullOrWhiteSpace) &&
        options.Distinct(StringComparer.Ordinal).Count() == options.Length;

    public bool TryVote(ulong voter, string answer)
    {
        if (!answers.ContainsKey(answer) || !_voters.Add(voter)) return false;
        answers[answer]++;
        return true;
    }
}
