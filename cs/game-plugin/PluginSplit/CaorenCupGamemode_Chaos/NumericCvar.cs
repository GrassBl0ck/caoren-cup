using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Modules.Cvars;

namespace CaorenCup.Gamemodes.Chaos;

// Native typed writes are immediate, unlike queued console commands. Restore only our last value.
internal static class NumericCvar
{
    public static bool Available(string name,decimal value) => ConVar.Find(name) is {} c
        && c.Type switch { ConVarType.Bool=>value is 0 or 1, ConVarType.Int32=>decimal.Truncate(value)==value,
            ConVarType.Float32=>true, _=>false };

    public static decimal Read(string name)
    {
        var c=ConVar.Find(name);
        return c?.Type switch { ConVarType.Bool=>c.GetPrimitiveValue<bool>()?1:0,
            ConVarType.Float32=>(decimal)c.GetPrimitiveValue<float>(),ConVarType.Int32=>c.GetPrimitiveValue<int>(), _=>0 };
    }

    public static Action Set(string name,decimal value)
    {
        var c=ConVar.Find(name) ?? throw new InvalidOperationException("服务器缺少 "+name);
        return c.Type switch {
            ConVarType.Bool=>Write(c,value!=0),
            ConVarType.Int32=>Write(c,(int)value),
            ConVarType.Float32=>Write(c,(float)value),
            _=>throw new InvalidOperationException("不支持的服务器参数类型："+name)
        };
    }
    private static Action Write<T>(ConVar c,T value) where T:unmanaged,IEquatable<T>
    {
        T previous=c.GetPrimitiveValue<T>();
        try {
            c.SetValue(value);
            if (!c.GetPrimitiveValue<T>().Equals(value)) throw new InvalidOperationException("参数未生效："+c.Name);
        } catch { c.SetValue(previous); throw; }
        return () => RestoreIfOwned(() => c.GetPrimitiveValue<T>(), restored =>
        {
            c.SetValue(restored);
            if (!c.GetPrimitiveValue<T>().Equals(restored))
                throw new InvalidOperationException("参数恢复失败：" + c.Name);
        }, value, previous);
    }

    internal static void RestoreIfOwned<T>(Func<T> read, Action<T> write, T last, T previous)
        where T : IEquatable<T>
    {
        if (read().Equals(last)) write(previous);
    }
}
