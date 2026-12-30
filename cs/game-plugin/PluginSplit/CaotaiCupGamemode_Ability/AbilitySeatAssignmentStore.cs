using System.Text.Json;

namespace CaotaiCup.Gamemodes.Ability;

/// <summary>管理员手动分配的职业，按 SteamID 保存，重启后仍可使用。</summary>
public sealed class AbilitySeatAssignmentStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _path;
    private readonly Dictionary<string, string> _assignments = new(StringComparer.Ordinal);

    public AbilitySeatAssignmentStore(string path) => _path = path;

    public IReadOnlyDictionary<string, string> Snapshot => _assignments;

    public void Load()
    {
        _assignments.Clear();
        if (!File.Exists(_path)) return;
        try
        {
            var loaded = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_path), JsonOptions);
            if (loaded is null) return;
            foreach (var pair in loaded)
            {
                if (string.IsNullOrWhiteSpace(pair.Key) || string.IsNullOrWhiteSpace(pair.Value)) continue;
                _assignments[pair.Key] = pair.Value;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[草台杯] 异能职业分配文件读取失败：{ex.Message}");
        }
    }

    public bool TryGet(string steamId, out string abilityId) => _assignments.TryGetValue(steamId, out abilityId!);

    public void Set(string steamId, string abilityId)
    {
        var next = new Dictionary<string, string>(_assignments) { [steamId] = abilityId };
        Save(next);
    }

    public bool Remove(string steamId)
    {
        var next = new Dictionary<string, string>(_assignments);
        if (!next.Remove(steamId)) return false;
        Save(next);
        return true;
    }

    public void Clear() => Save(new(StringComparer.Ordinal));

    private void Save(Dictionary<string, string> next)
    {
        var temporary = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(temporary, JsonSerializer.Serialize(next, JsonOptions));
            File.Move(temporary, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temporary); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"[草台杯] 异能分配临时文件清理失败：{cleanup.Message}");
            }
            throw new IOException("异能职业分配文件写入失败", ex);
        }
        _assignments.Clear();
        foreach (var pair in next) _assignments.Add(pair.Key, pair.Value);
    }
}
