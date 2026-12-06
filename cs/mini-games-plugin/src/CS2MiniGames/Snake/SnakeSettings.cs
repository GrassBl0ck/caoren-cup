using System.Text.Json;

namespace CS2MiniGames.Snake;

public sealed class SnakeSettings
{
    public bool ShowHighscorePlaceholders { get; set; } = true;
    public bool ResetScoresWeekly { get; set; }
    public bool ResetScoresMonthly { get; set; }
    public int GameSpeed { get; set; } = 91;

    internal TimeSpan MoveInterval
    {
        get
        {
            int speed = Math.Clamp(GameSpeed, 1, 100);
            return TimeSpan.FromMilliseconds(400 - (speed - 1) * 340 / 99);
        }
    }

    internal DateTimeOffset? NextReset(DateTimeOffset lastReset) =>
        ResetScoresMonthly ? lastReset.AddMonths(1) : ResetScoresWeekly ? lastReset.AddDays(7) : null;

    internal static SnakeSettings ReadLegacy(string path) =>
        !File.Exists(path) ? new() :
        JsonSerializer.Deserialize<SnakeSettings>(File.ReadAllText(path), new JsonSerializerOptions
        {
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            PropertyNameCaseInsensitive = true
        }) ?? throw new InvalidDataException("旧贪吃蛇配置没有有效内容。");
}
