using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Modules.Cvars;

namespace CaorenCup.Features;

public sealed class ManagedCvarScope
{
    private readonly Dictionary<string, ManagedCvar> _managed = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _managed.Count;

    public void Set(string owner, string name, string value, string fallbackDefault, Action<string>? execute = null)
    {
        if (!_managed.ContainsKey(name))
        {
            string restoreValue = ReadCurrentValue(name) ?? fallbackDefault;
            _managed[name] = new ManagedCvar(name, restoreValue, owner);
        }

        (execute ?? Server.ExecuteCommand)($"{name} {value}");
    }

    public void ResetOwner(string owner, Action<string>? execute = null)
    {
        foreach (ManagedCvar item in _managed.Values
                     .Where(item => item.Owner.Equals(owner, StringComparison.OrdinalIgnoreCase))
                     .ToList())
        {
            (execute ?? Server.ExecuteCommand)($"{item.Name} {item.RestoreValue}");
            _managed.Remove(item.Name);
        }
    }

    public void ResetAll()
    {
        foreach (ManagedCvar item in _managed.Values.ToList())
        {
            Server.ExecuteCommand($"{item.Name} {item.RestoreValue}");
        }

        _managed.Clear();
    }

    public static string? ReadCurrentValue(string name)
    {
        try
        {
            ConVar? cvar = ConVar.Find(name);
            // 数字/布尔 CVar 的泛型读取必须匹配原生类型；统一快照使用文本接口。
            return cvar?.StringValue;
        }
        catch
        {
            return null;
        }
    }

    private sealed record ManagedCvar(string Name, string RestoreValue, string Owner);
}
