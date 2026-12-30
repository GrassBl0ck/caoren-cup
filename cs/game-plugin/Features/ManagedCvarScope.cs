using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;

namespace CaotaiCup.Features;

public sealed class ManagedCvarScope
{
    private readonly Dictionary<string, ManagedCvar> _managed = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _managed.Count;

    public bool HasOwner(string owner) => _managed.Values.Any(item => item.IndexOf(owner) >= 0);

    public void Set(string owner, string name, string value, string fallbackDefault, Action<string>? execute = null)
    {
        if (!_managed.TryGetValue(name, out var item))
        {
            item = new ManagedCvar(name, ReadCurrentValue(name) ?? fallbackDefault);
            _managed.Add(name, item);
        }

        // A mode and a manual setting can own the same variable. Keep one layer per
        // owner, ordered by the last write, without losing the initial server value.
        var prior = item.IndexOf(owner);
        if (prior >= 0) item.Layers.RemoveAt(prior);
        item.Layers.Add(new Layer(owner, value));
        (execute ?? Server.ExecuteCommand)($"{name} {value}");
    }

    public void ResetOwner(string owner, Action<string>? execute = null)
    {
        foreach (var item in _managed.Values.ToArray())
        {
            int index = item.IndexOf(owner);
            if (index < 0) continue;
            if (index == item.Layers.Count - 1)
            {
                var restore = index == 0 ? item.RestoreValue : item.Layers[index - 1].Value;
                (execute ?? Server.ExecuteCommand)($"{item.Name} {restore}");
            }

            // If the write throws, the failed layer stays available for retry.
            item.Layers.RemoveAt(index);
            if (item.Layers.Count == 0) _managed.Remove(item.Name);
        }
    }

    public void ResetAll()
    {
        foreach (var item in _managed.Values.ToArray())
        {
            Server.ExecuteCommand($"{item.Name} {item.RestoreValue}");
            _managed.Remove(item.Name);
        }
    }

    // 配置快照和规则轮盘按运行时名称查找，读到类型后才能选用对应的 ConVar<T>。
    public static ConVarBase? FindVariable(string name)
    {
        var index = NativeAPI.GetConvarAccessIndexByName(name);
        return index == 0 ? null : new ConVarBase(index);
    }

    public static string? ReadCurrentValue(string name)
    {
        try
        {
            // 数字/布尔 CVar 的泛型读取必须匹配原生类型；统一快照使用文本接口。
            return FindVariable(name)?.ValueAsString;
        }
        catch
        {
            return null;
        }
    }

    private sealed record Layer(string Owner, string Value);

    private sealed record ManagedCvar(string Name, string RestoreValue)
    {
        public List<Layer> Layers { get; } = [];
        public int IndexOf(string owner) =>
            Layers.FindIndex(layer => layer.Owner.Equals(owner, StringComparison.OrdinalIgnoreCase));
    }
}
