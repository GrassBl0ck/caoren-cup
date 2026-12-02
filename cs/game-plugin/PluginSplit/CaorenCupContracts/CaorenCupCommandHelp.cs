using System.Text.Json;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Contracts;

/// <summary>Private command help backed by the same catalog as the admin menu.</summary>
public static class CaorenCupCommandHelp
{
    private sealed record Entry(string Name, string Console, string Permission, string[] Usage,
        string[] Parameters, string[] Examples, string[] Notes);

    private static readonly Lazy<Dictionary<string, Entry>> Entries = new(() =>
    {
        using var stream = OpenCatalog();
        return (JsonSerializer.Deserialize<Entry[]>(stream) ?? [])
            .ToDictionary(entry => entry.Name, StringComparer.OrdinalIgnoreCase);
    });

    public static Stream OpenCatalog() => typeof(CaorenCupCommandHelp).Assembly
        .GetManifestResourceStream("CaorenCup.CommandHelpCatalog.json")
        ?? throw new InvalidOperationException("Missing command help catalog resource.");

    public static IEnumerable<string> Lines(string name)
    {
        var entry = Entries.Value[name];
        yield return $"{entry.Name} · 控制台：{entry.Console} · 权限：{entry.Permission}";
        foreach (var usage in entry.Usage) yield return $"用法：{usage}";
        foreach (var parameter in entry.Parameters) yield return $"参数：{parameter}";
        foreach (var example in entry.Examples) yield return $"示例：{example}";
        foreach (var note in entry.Notes) yield return note;
    }

    public static void Reply(CCSPlayerController? player, string name)
    {
        foreach (var line in Lines(name)) ReplyLine(player, line);
    }

    public static void ReplyLine(CCSPlayerController? player, string line)
    {
        if (player is not null)
            CaorenCupChat.PrintHelpToChat(player, line);
        else
            Console.WriteLine($"[草台杯] {CaorenCupChat.StripChatColors(line)}");
    }
}
