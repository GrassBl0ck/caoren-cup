using System.Net;
using System.Text;
using CS2MiniGames.Framework;

namespace CS2MiniGames.Snake;

/// <summary>The CS2Snake toroidal board and scoring run inside the shared mini-game clock.</summary>
internal sealed class SnakeSession : IMiniGameSession
{
    private const int Width = 19;
    private const int Height = 6;
    private readonly Random _random;
    private readonly TimeSpan _interval;
    private readonly Func<IReadOnlyList<SnakeScore>> _readScores;
    private readonly Func<int> _readBest;
    private readonly Action<int> _finish;
    private readonly Action _close;
    private readonly ulong _steamId;
    private readonly List<(int X, int Y)> _body = [];
    private (int X, int Y) _direction, _pendingDirection, _food;
    private TimeSpan _untilMove;
    private bool _showScores;
    private bool _ended;
    private int _score;

    internal SnakeSession(int slot, ulong steamId, TimeSpan interval, bool scoresOnly, Random random,
        Func<IReadOnlyList<SnakeScore>> readScores, Func<int> readBest, Action<int> finish, Action close)
    {
        PlayerSlot = slot;
        _steamId = steamId;
        _random = random;
        _interval = interval;
        _readScores = readScores;
        _readBest = readBest;
        _finish = finish;
        _close = close;
        Reset();
        _showScores = scoresOnly;
    }

    public int PlayerSlot { get; }
    public bool IsClosed { get; private set; }
    public long Revision { get; private set; }

    private void Reset()
    {
        _body.Clear();
        for (var i = 0; i < 3; i++) _body.Add((Width / 2 + i, Height / 2));
        _direction = _pendingDirection = (-1, 0);
        SetFood();
        _score = 0;
        _ended = false;
        _showScores = false;
        _untilMove = _interval;
        Revision++;
    }

    private void SetFood()
    {
        var index = _random.Next(Width * Height - _body.Count);
        for (var y = 0; y < Height; y++)
        for (var x = 0; x < Width; x++)
        {
            if (_body.Contains((x, y))) continue;
            if (index-- != 0) continue;
            _food = (x, y);
            return;
        }
    }

    public void HandleActions(IReadOnlyCollection<MiniGameAction> actions)
    {
        if (IsClosed) return;
        if (actions.Contains(MiniGameAction.Exit)) { Close(); return; }
        if (actions.Contains(MiniGameAction.RotateCounterClockwise)) { Reset(); return; }
        if (_showScores || _ended) return;
        foreach (var action in actions)
        {
            (int X, int Y) next = action switch
            {
                MiniGameAction.Hold => (0, -1),
                MiniGameAction.SoftDrop => (0, 1),
                MiniGameAction.MoveLeft => (-1, 0),
                MiniGameAction.MoveRight => (1, 0),
                _ => default
            };
            if (next != default && next != (-_direction.X, -_direction.Y)) _pendingDirection = next;
        }
    }

    public void Update(TimeSpan elapsed)
    {
        if (IsClosed || _showScores || _ended) return;
        _untilMove -= elapsed;
        if (_untilMove > TimeSpan.Zero) return;
        _untilMove = _interval;
        _direction = _pendingDirection;
        var head = ((_body[0].X + _direction.X + Width) % Width, (_body[0].Y + _direction.Y + Height) % Height);
        if (_body.Contains(head))
        {
            EndGame();
            return;
        }
        _body.Insert(0, head);
        Revision++;
        if (head != _food) { _body.RemoveAt(_body.Count - 1); return; }
        _score += 10;
        if (_body.Count == Width * Height) EndGame();
        else SetFood();
    }

    private void EndGame()
    {
        _ended = true;
        Revision++;
        _finish(_score);
    }

    public string Render() => _ended || _showScores ? RenderScores() : RenderBoard();

    private string RenderBoard()
    {
        var html = new StringBuilder($"""<font color="#8ee6a2">贪吃蛇</font>　{_score} 分<br>""");
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var cell = (x, y);
                var color = _body.Contains(cell) ? "#8ee6a2" : cell == _food ? "#e8ad63" : "#455364";
                html.Append($"<font color='{color}'>■</font>");
            }
            html.Append("<br>");
        }
        return html.Append("WASD 转向　R 重开　Tab 退出").ToString();
    }

    private string RenderScores()
    {
        var html = new StringBuilder(_ended ? $"本局得分：{_score}<br>" : $"个人最佳：{_readBest()}<br>");
        html.Append("<font color='#8ee6a2'>贪吃蛇排行榜</font><br>");
        var scores = _readScores();
        if (scores.Count == 0) html.Append("暂无成绩<br>");
        for (var i = 0; i < scores.Count; i++)
        {
            var entry = scores[i];
            var name = entry.Name.Length > 20 ? entry.Name[..20] : entry.Name;
            var color = entry.SteamId == _steamId ? "#e8ad63" : "#e4e8ef";
            html.Append($"<font color='{color}'>{i + 1}. {WebUtility.HtmlEncode(name)}　{entry.Score}</font><br>");
        }
        return html.Append("R 开新局　Tab 退出").ToString();
    }

    public void Close()
    {
        if (IsClosed) return;
        IsClosed = true;
        _close();
    }
}
