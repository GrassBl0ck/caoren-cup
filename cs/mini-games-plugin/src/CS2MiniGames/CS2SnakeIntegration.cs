using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Timers;
using CS2MiniGames.Snake;
using Microsoft.Extensions.Logging;

namespace CS2MiniGames;

public sealed partial class CS2MiniGamesPlugin
{
    private SnakeScores? _snakeScores;
    private SnakeSettings? _snakeSettings;

    private void LoadSnake()
    {
        try
        {
            var oldConfig = Path.Combine(Server.GameDirectory, "csgo", "addons", "counterstrikesharp",
                "configs", "plugins", "CS2Snake", "CS2Snake.json");
            var settings = Config.Snake ?? SnakeSettings.ReadLegacy(oldConfig);
            var oldFolder = Path.Combine(Path.GetDirectoryName(ModuleDirectory)!, "CS2Snake");
            var scores = new SnakeScores(Path.Combine(ModuleDirectory, "snake.db"));
            try { scores.Initialize(Path.Combine(oldFolder, "database.db"), settings.ShowHighscorePlaceholders); }
            catch { scores.Dispose(); throw; }
            _snakeScores = scores;
            _snakeSettings = settings;
            if (settings.ResetScoresWeekly || settings.ResetScoresMonthly)
                AddTimer(600, ResetSnakeIfDue, TimerFlags.REPEAT);
        }
        catch (Exception error)
        {
            Logger.LogError(error, "贪吃蛇初始化失败；保留旧文件，不影响俄罗斯方块。");
        }
    }

    [ConsoleCommand("css_snake", "开始贪吃蛇")]
    public void OnSnakeCommand(CCSPlayerController? player, CommandInfo command) => OpenSnake(player, command, false);

    [ConsoleCommand("css_topsnake", "查看贪吃蛇排行榜")]
    [ConsoleCommand("css_snaketop")]
    [ConsoleCommand("css_snakehighscore")]
    [ConsoleCommand("css_snakescore")]
    public void OnSnakeScoresCommand(CCSPlayerController? player, CommandInfo command) => OpenSnake(player, command, true);

    private void OpenSnake(CCSPlayerController? player, CommandInfo command, bool scoresOnly)
    {
        if (!CanStartGame(player, command) || player is null || _manager is null) return;
        if (_snakeScores is not { } scores || _snakeSettings is not { } settings)
        {
            CaorenCupChat.Reply(player, "贪吃蛇暂不可用，请联系管理员检查配置或榜单数据。");
            return;
        }
        var steamId = SteamIdentityResolver.ResolveStableSteamId(player.AuthorizedSteamID?.SteamId64, player.SteamID);
        if (!steamId.HasValue)
        {
            CaorenCupChat.Reply(player, "Steam 身份尚未验证，请稍后重试。");
            return;
        }
        var slot = player.Slot;
        if (_manager.TryGet(slot, out _))
        {
            CaorenCupChat.Reply(player, "你已打开一个小游戏，请先按 Tab 退出。");
            return;
        }
        var id = steamId.Value;
        var session = new SnakeSession(slot, id, settings.MoveInterval, scoresOnly, new Random(), () => scores.Top(),
            () => scores.Best(id), score =>
            {
                scores.Save(new(id, player.PlayerName, score));
                CaorenCupChat.PrintToChatAll($"贪吃蛇：{player.PlayerName} 获得 {score} 分。");
            },
            () => ClosePlayerBinding(slot));
        StartMiniGame(player, session, "贪吃蛇", () => CaorenCupChat.PrintToChat(player,
            "贪吃蛇：WASD 转向，R 重开，Tab 退出。输入 /topsnake 看榜。"));
    }

    [RequiresPermissions("@css/resetsnake")]
    [ConsoleCommand("css_resetsnake", "重置贪吃蛇排行榜")]
    [ConsoleCommand("css_snakereset")]
    public void OnResetSnakeCommand(CCSPlayerController? player, CommandInfo command)
    {
        if (_snakeScores is not { } scores || _snakeSettings is not { } settings)
        {
            CaorenCupChat.Reply(player, "贪吃蛇榜单暂不可用。");
            return;
        }
        scores.Reset(settings.ShowHighscorePlaceholders, DateTimeOffset.UtcNow);
        CaorenCupChat.PrintToChatAll("贪吃蛇排行榜已重置，即刻生效。");
    }

    [ConsoleCommand("css_nextsnakereset", "查看贪吃蛇排行榜下次重置时间")]
    [ConsoleCommand("css_snakeresetnext")]
    public void OnNextSnakeResetCommand(CCSPlayerController? player, CommandInfo command)
    {
        if (_snakeScores is not { } scores || _snakeSettings is not { } settings)
        {
            CaorenCupChat.Reply(player, "贪吃蛇榜单暂不可用。");
            return;
        }
        if (settings.NextReset(scores.LastReset()) is not { } reset)
        {
            CaorenCupChat.Reply(player, "贪吃蛇排行榜未启用定期重置。");
            return;
        }
        var remaining = reset - DateTimeOffset.UtcNow;
        var left = remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        CaorenCupChat.Reply(player, $"距离下次贪吃蛇清榜还有 {left.Days} 天 {left.Hours} 小时 {left.Minutes} 分钟。");
    }

    private void ResetSnakeIfDue()
    {
        if (_snakeScores is not { } scores || _snakeSettings is not { } settings) return;
        var now = DateTimeOffset.UtcNow;
        if (settings.NextReset(scores.LastReset()) is not { } next || next > now) return;
        scores.Reset(settings.ShowHighscorePlaceholders, now);
        CaorenCupChat.PrintToChatAll("贪吃蛇排行榜已按计划重置，即刻生效。");
    }
}
