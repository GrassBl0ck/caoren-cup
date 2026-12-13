using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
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

    private sealed record ManagedCvar(string Name, string RestoreValue, string Owner);
}
