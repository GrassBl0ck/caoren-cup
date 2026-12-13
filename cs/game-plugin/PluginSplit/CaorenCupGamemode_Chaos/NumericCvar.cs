using CaorenCup.Features;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Modules.Cvars;

namespace CaorenCup.Gamemodes.Chaos;

// Native typed writes are immediate, unlike queued console commands. Restore only our last value.
internal static class NumericCvar
{
    public static bool Available(string name,decimal value) => ManagedCvarScope.FindVariable(name) is {} c
        && c.Type switch { ConVarType.Bool=>value is 0 or 1, ConVarType.Int32=>decimal.Truncate(value)==value,
            ConVarType.Float32=>true, _=>false };

    public static decimal Read(string name)
    {
        var c=ManagedCvarScope.FindVariable(name);
        return c?.Type switch
        {
            ConVarType.Bool => c.As<bool>().Value ? 1 : 0,
            ConVarType.Float32 => (decimal)c.As<float>().Value,
            ConVarType.Int32 => c.As<int>().Value,
            _ => 0
        };
    }

    public static Action Set(string name,decimal value)
    {
        var c=ManagedCvarScope.FindVariable(name) ?? throw new InvalidOperationException("服务器缺少 "+name);
        return c.Type switch {
            ConVarType.Bool=>Write(c,value!=0),
            ConVarType.Int32=>Write(c,(int)value),
            ConVarType.Float32=>Write(c,(float)value),
            _=>throw new InvalidOperationException("不支持的服务器参数类型："+name)
        };
    }
    private static Action Write<T>(ConVarBase variable, T value) where T : unmanaged, IEquatable<T>
    {
        var c = variable.As<T>();
        T previous = c.Value;
        try
        {
            c.Value = value;
            if (!c.Value.Equals(value)) throw new InvalidOperationException("参数未生效：" + c.Name);
        }
        catch
        {
            c.Value = previous;
            throw;
        }
        return () => RestoreIfOwned(() => c.Value, restored =>
        {
            c.Value = restored;
            if (!c.Value.Equals(restored))
                throw new InvalidOperationException("参数恢复失败：" + c.Name);
        }, value, previous);
    }

    internal static void RestoreIfOwned<T>(Func<T> read, Action<T> write, T last, T previous)
        where T : IEquatable<T>
    {
        if (read().Equals(last)) write(previous);
    }
}
