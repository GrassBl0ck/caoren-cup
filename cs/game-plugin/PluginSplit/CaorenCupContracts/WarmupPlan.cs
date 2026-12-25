using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace CaorenCup.Contracts;

// Optional, owned by the loaded provider. No game objects or delegates from another
// plugin are retained by Core; a reload gets a fresh plan.
public interface IWarmupParticipant
{
    WarmupPlan Preparation { get; }
}

public sealed class WarmupPlan(Action[] exercises, params Type[] hotPaths)
{
    private int _exercise;
    private bool _compiled = hotPaths.Length == 0;
    private Type? _filteredOwner;
    private HashSet<string>? _names;

    // A large plugin can also contain unrelated admin and maintenance commands.
    // Include the selected callbacks and their generated lambdas/state machines only.
    public WarmupPlan LimitTo(Type owner, params string[] names)
    {
        _filteredOwner = owner;
        _names = new(names, StringComparer.Ordinal);
        return this;
    }

    private bool Selected(Type owner, MethodBase method)
    {
        if (_filteredOwner != owner) return true;
        if (_names!.Contains(method.Name)) return true;
        string name = method.Name.StartsWith('<') ? method.Name : method.DeclaringType!.Name;
        int end = name.IndexOf('>');
        return name.StartsWith('<') && end > 1 && _names.Contains(name[1..end]);
    }

    private IEnumerator<MethodBase>? _methods;
    private string? _failedMatch;
    private bool _running;
    public bool Complete { get; private set; }

    // Called synchronously on the server thread. Never queue a worker which might
    // first run after the live transition. One rehearsal or a small JIT slice per call.
    public bool Advance(string matchId)
    {
        if (Complete || _running || _failedMatch == matchId) return false;
        _running = true;
        try
        {
            if (_compiled)
            {
                if (_exercise == exercises.Length) Complete = true;
                else
                {
                    exercises[_exercise]();
                    _exercise++;
                }
                return true;
            }

            _methods ??= Candidates().GetEnumerator();
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < 24; i++)
            {
                if (!_methods.MoveNext())
                {
                    _methods.Dispose();
                    _methods = null;
                    _compiled = true;
                    Complete = exercises.Length == 0;
                    break;
                }
                var method = _methods.Current;
                try { RuntimeHelpers.PrepareMethod(method.MethodHandle); }
                catch (Exception error)
                {
                    Console.Error.WriteLine($"[草台杯] 预编译跳过 {method.Name}：{error.Message}");
                }
                if (Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 4) break;
            }
        }
        catch (Exception error)
        {
            _failedMatch = matchId;
            Console.Error.WriteLine($"[草台杯] 本场停止此项预热：{error.Message}");
        }
        finally { _running = false; }
        return true;
    }

    // Immediate-entry activities have no warmup timer. Complete their small,
    // self-contained plan before registering handlers or enabling play.
    public void PrepareImmediately()
    {
        while (Advance("setup")) { }
    }

    private IEnumerable<MethodBase> Candidates()
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        foreach (var owner in hotPaths)
        {
            foreach (var type in owner.GetNestedTypes(flags).Prepend(owner))
            {
                if (type.ContainsGenericParameters) continue;
                foreach (var method in type.GetMethods(flags).Cast<MethodBase>().Concat(type.GetConstructors(flags)))
                {
                    if (Selected(owner, method) && !method.IsAbstract && !method.ContainsGenericParameters && method.GetMethodBody() != null &&
                        !(method.IsStatic && method.IsConstructor))
                        yield return method;
                }
            }
        }
    }
}
