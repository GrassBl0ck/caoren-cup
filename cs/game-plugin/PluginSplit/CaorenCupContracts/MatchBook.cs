namespace CaorenCup.Contracts;

// Snapshots belong to one live match. No pawn handles, mutable inventories, callbacks,
// or references to previous matches are retained in the report.
public sealed record TicketSummary(int Balance, int Performance, int Limit, int BaseNext, string Income, string Reminder);
public sealed record BuildCard(string Key, string Name, string Quality, int Level, string State,
    string Contribution, bool Core = false)
{
    public IReadOnlyDictionary<string, long>? Evidence { get; init; }
    public int Growth { get; init; }
    public int MaxLevel { get; init; }
    public string Description { get; init; } = "";
}
public sealed record MatchLine(string Id, string Name, int Team, int Kills, int Deaths, int Assists, int Damage,
    string Detail = "")
{
    public TicketSummary? Tickets { get; init; }
    public IReadOnlyList<BuildCard> Cards { get; init; } = [];
    public IReadOnlyDictionary<string, long>? Metrics { get; init; }
    public IReadOnlyDictionary<string, int>? Levels { get; init; }
    public string?[] Slots { get; init; } = [];
    public string[] Trades { get; init; } = [];
    public IReadOnlyDictionary<string, int[]>? OpeningBuild { get; init; }
    public string?[]? OpeningSlots { get; init; }
    public string Economy { get; init; } = "";
}

public sealed record Moment(string Key, string Actor, string Text, int Priority,
    bool Hidden = false, double Rank = 0, bool Carnival = false);

public sealed record HonorOffer(int Number, string Title, int Category, string Actor, double Value, double Tie,
    string Reason, bool Shared = false);

public sealed record RoundReport(int Number, int Winner, string GameId, string Title, string Objective,
    string Star, string StarReason, IReadOnlyList<MatchLine> Players, IReadOnlyList<Moment> Moments)
{
    public string? RuleVersion { get; init; }
    public IReadOnlyDictionary<string,string>? Rules { get; init; }
    public string[]? ModifierIds { get; init; }
    public int Group { get; init; }
    public string Modifiers { get; init; } = "";
    public bool Swapped { get; init; }
    public int WinningTeam => Winner is 2 or 3 ? Swapped ? 5 - Winner : Winner : 0;
}

public sealed record RoundReview(RoundReport Report, Moment? Featured);
public sealed record HonorSeat(int Number, string Title, int Category, IReadOnlyList<HonorOffer> Winners);
public enum EntertainmentKind { Standard, Custom, Intervention }

public sealed record MatchReview(Guid Match, string Mode, int TeamA, int TeamB, IReadOnlyList<RoundReview> Rounds,
    IReadOnlyList<HonorOffer> Earned, IReadOnlyList<HonorSeat> Public)
{
    public EntertainmentKind Kind { get; init; }
    public RoundReview Latest => Rounds[^1];
}

public readonly record struct TicketBalance(int Round, int Balance, int Performance, int Limit);

public interface IEntertainmentSource
{
    MatchBook Results { get; }
    TicketBalance? Wallet(string id) => null;
}

public sealed class MatchBook
{
    private readonly Random _tieBreaker;
    private readonly List<RoundReview> _rounds = [];
    private string _mode = "";
    private int _a, _b;
    public Guid Match { get; private set; }
    public MatchReview? Review { get; private set; }
    public EntertainmentKind Kind { get; private set; }

    public void MarkCustom()
    {
        if (Match != Guid.Empty && Kind == EntertainmentKind.Standard) Kind = EntertainmentKind.Custom;
    }

    public void MarkIntervention()
    {
        if (Match != Guid.Empty) Kind = EntertainmentKind.Intervention;
    }
    public Moment? Featured => _rounds.LastOrDefault()?.Featured;
    public int Score(int team) => team switch { 2 => _a, 3 => _b, _ => 0 };
    public int FeaturedCount(string actor) => _rounds.Count(r => r.Featured?.Actor == actor);

    public MatchBook(Random? tieBreaker = null) => _tieBreaker = tieBreaker ?? Random.Shared;

    public void Start(string mode)
    {
        if (mode is not ("random" or "chaos")) throw new ArgumentOutOfRangeException(nameof(mode));
        Stop();
        Match = Guid.NewGuid();
        _mode = mode;
    }

    public void Stop()
    {
        _rounds.Clear();
        _a = _b = 0;
        _mode = "";
        Kind = EntertainmentKind.Standard;
        Match = Guid.Empty;
        Review = null;
    }

    // Replayed callbacks do not draw a new moment, change the score or reevaluate awards.
    public bool Submit(RoundReport report, Func<int, IEnumerable<HonorOffer>> awards) =>
        SubmitCore(report, awards, publish: true);

    public static MatchReview? Preview(RoundReport report, Func<int, IEnumerable<HonorOffer>> awards)
    {
        var scratch = new MatchBook(new Random(291))
        {
            Match = new Guid(1, 0, 0, new byte[8]),
            _mode = report.GameId == "random" ? "random" : "chaos"
        };
        scratch.SubmitCore(report, awards, publish: false);
        return scratch.Review;
    }

    private bool SubmitCore(RoundReport report, Func<int, IEnumerable<HonorOffer>> awards, bool publish)
    {
        if (Match == Guid.Empty || report.Number <= (_rounds.LastOrDefault()?.Report.Number ?? 0) ||
            (_mode == "random") != (report.GameId == "random")) return false;
        var players = report.Players.Where(p => Human(p.Id) && p.Team is 2 or 3)
            .DistinctBy(p => p.Id).Select(p => p with { Cards = p.Cards.ToArray() }).ToArray();
        var roster = players.Select(p => p.Id).ToHashSet();
        var moments = report.Moments.Where(m => m.Priority > 0 && m.Key.Length != 0 &&
                !string.IsNullOrWhiteSpace(m.Text) && (m.Actor == "" || roster.Contains(m.Actor)))
            .OrderByDescending(m => m.Priority).ThenByDescending(m => m.Rank)
            .DistinctBy(m => (m.Key, m.Actor, m.Carnival)).ToArray();
        var spotlight = Select(moments);
        var snapshot = report with
        {
            Players = players, Star = roster.Contains(report.Star) ? report.Star : "",
            Moments = moments.Where(m => m.Hidden || m == spotlight).ToArray()
        };
        if (report.WinningTeam == 2) _a++;
        if (report.WinningTeam == 3) _b++;
        _rounds.Add(new(snapshot, spotlight));
        try
        {
            var participants = _rounds.SelectMany(r => r.Report.Players).Select(p => p.Id).ToHashSet();
            var eligible = awards(_a == _b ? 0 : _a > _b ? 2 : 3).Where(o => participants.Contains(o.Actor));
            var earned = Winners(eligible);
            Review = new(Match, _mode, _a, _b, _rounds.ToArray(), earned, Seats(_mode, earned)) { Kind = Kind };
            if (publish) MatchJournal.Publish(Review);
            return true;
        }
        catch
        {
            _rounds.RemoveAt(_rounds.Count - 1);
            if (report.WinningTeam == 2) _a--;
            if (report.WinningTeam == 3) _b--;
            throw;
        }
    }

    private static bool Human(string id) => !string.IsNullOrWhiteSpace(id) && id != "0" &&
        !id.StartsWith("bot:", StringComparison.OrdinalIgnoreCase);

    private Moment? Select(Moment[] moments)
    {
        if (moments.Length == 0) return null;
        var recent = _rounds.TakeLast(5).Select(r => r.Featured?.Key).ToHashSet();
        return moments.OrderByDescending(m => m.Priority)
            .ThenBy(m => recent.Contains(m.Key))
            .ThenBy(m => m.Priority < 4 && m.Actor.Length != 0 && m.Actor == Featured?.Actor)
            .ThenByDescending(m => m.Rank)
            .ThenBy(_ => _tieBreaker.Next()).First();
    }

    private static HonorOffer[] Winners(IEnumerable<HonorOffer> offers)
    {
        var result = new List<HonorOffer>();
        foreach (var group in offers.Where(o => double.IsFinite(o.Value) && double.IsFinite(o.Tie))
            .GroupBy(o => o.Number).OrderBy(g => g.Key))
        {
            var sorted = group.OrderByDescending(o => o.Value).ThenByDescending(o => o.Tie)
                .ThenBy(o => o.Actor, StringComparer.Ordinal).DistinctBy(o => o.Actor).ToArray();
            var best = sorted[0];
            result.AddRange(sorted.Where(o => o.Shared || (o.Value == best.Value && o.Tie == best.Tie)));
        }
        return result.ToArray();
    }

    // A tied title uses one seat. Public caps never remove a private award.
    private static HonorSeat[] Seats(string mode, HonorOffer[] earned)
    {
        int[] categories = mode == "chaos" ? [4, 1, 2, 3, 1, 2] : [6, 1, 2, 3, 4, 5];
        var pool = earned.GroupBy(o => o.Number).Select(g => g.ToArray()).ToList();
        var appearances = new Dictionary<string, int>();
        var seats = new List<HonorSeat>();
        void Pick(int category)
        {
            var choice = pool.Where(g => category == 0 || g[0].Category == category)
                .Select(g => (Group: g, Eligible: g.Where(o => appearances.GetValueOrDefault(o.Actor) < 2).ToArray()))
                .Where(c => c.Eligible.Length > 0)
                .OrderByDescending(c => c.Eligible[0].Number == (mode == "chaos" ? 30 : 74))
                .ThenByDescending(c => c.Eligible.Any(o => !appearances.ContainsKey(o.Actor)))
                .ThenBy(c => c.Eligible.Length)
                .ThenBy(c => c.Eligible[0].Number).FirstOrDefault();
            if (choice.Group == null) return;
            var first = choice.Eligible[0];
            seats.Add(new(first.Number, first.Title, first.Category, choice.Eligible));
            foreach (var winner in choice.Eligible)
                appearances[winner.Actor] = appearances.GetValueOrDefault(winner.Actor) + 1;
            pool.Remove(choice.Group);
        }
        foreach (int category in categories) Pick(category);
        for (int i = seats.Count; i < 6; i++) Pick(0);
        return seats.ToArray();
    }
}
