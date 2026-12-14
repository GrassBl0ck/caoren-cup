namespace CaorenCup.Contracts;

// A slot is attached to the player's action, never to a card or to its visual position.
// null = not confirmed, "" = no binding, otherwise a short display name.
public readonly record struct RandomSkillKeys(string? First, string? Second, string? Third)
{
    public string Label(int slot)
    {
        var key = slot switch
        {
            1 => First, 2 => Second, 3 => Third,
            _ => throw new ArgumentOutOfRangeException(nameof(slot))
        };
        return key switch { null => $"槽位{slot}", "" => "未绑定", _ => key };
    }

    public static RandomSkillKeys FromClient(string?[]? keys)
    {
        if (keys is not { Length: 3 }) return default;
        var unique = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in keys)
            if (!string.IsNullOrEmpty(key) && !unique.Add(key)) return default;
        return new(ShortName(keys[0]), ShortName(keys[1]), ShortName(keys[2]));
    }

    private static string? ShortName(string? key) => key switch
    {
        null or "" => key,
        "MOUSE3" => "中键", "MOUSE4" => "鼠标4", "MOUSE5" => "鼠标5",
        "MWHEELUP" => "滚轮↑", "MWHEELDOWN" => "滚轮↓",
        "LEFTARROW" => "←", "RIGHTARROW" => "→", "DOWNARROW" => "↓", "UPARROW" => "↑",
        "SPACE" => "空格", "BACKSPACE" => "退格", "SEMICOLON" => ";",
        "KP_DIVIDE" => "小键/", "KP_MULTIPLY" => "小键*", "KP_MINUS" => "小键-",
        "KP_PLUS" => "小键+", "KP_DEL" => "小键.", "KP_ENTER" => "小键回车",
        ['K', 'P', '_', >= '0' and <= '9'] => "小键" + key[3],
        [>= 'A' and <= 'Z' or >= '0' and <= '9'] or ['F', >= '1' and <= '9'] or ['F', '1', >= '0' and <= '2'] => key,
        "ENTER" or "TAB" or "INS" or "HOME" or "PGUP" or "DEL" or "END" or "PGDN" or
            "CTRL" or "SHIFT" or "ALT" or "RCTRL" or "RSHIFT" or "RALT" or "CAPSLOCK" or
            "-" or "=" or "[" or "]" or "'" or "," or "." or "/" => key,
        _ => null
    };
}

public static class RandomSkillKeyDirectory
{
    private sealed record Snapshot(object Owner, Dictionary<ulong, RandomSkillKeys> Players, long Expires);
    private static Snapshot? _current;

    public static void Update(object owner, Dictionary<string, string?[]>? packet, long expires)
    {
        if (packet is not { Count: > 0 and <= 128 }) { Clear(owner); return; }
        var players = new Dictionary<ulong, RandomSkillKeys>();
        foreach (var (id, slots) in packet)
            if (id.Length == 17 && id.All(char.IsAsciiDigit) && ulong.TryParse(id, out var steamId))
                players[steamId] = RandomSkillKeys.FromClient(slots);
        Volatile.Write(ref _current, new Snapshot(owner, players, expires));
    }

    public static RandomSkillKeys Read(ulong steamId)
    {
        var current = Volatile.Read(ref _current);
        return current is not null && Environment.TickCount64 < current.Expires
            ? current.Players.GetValueOrDefault(steamId) : default;
    }

    public static void Clear(object owner)
    {
        var current = Volatile.Read(ref _current);
        if (ReferenceEquals(current?.Owner, owner)) Interlocked.CompareExchange(ref _current, null, current);
    }
}
