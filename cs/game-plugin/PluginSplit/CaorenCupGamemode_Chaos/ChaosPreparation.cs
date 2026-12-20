using System.Reflection;
using System.Runtime.CompilerServices;

namespace CaorenCup.Gamemodes.Chaos;

public sealed partial class ChaosPlugin
{
    private readonly struct FrameSample(string operation) : IDisposable
    {
        private readonly long started = System.Diagnostics.Stopwatch.GetTimestamp();

        public void Dispose()
        {
            double ms = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (ms >= 8)
                Console.WriteLine($"[草台杯] Chaos timing {operation} {ms:F2}ms tick={CounterStrikeSharp.API.Server.TickCount}");
        }
    }

    private readonly CancellationTokenSource _prepareStop = new();
    private Task<(long Stamp, ChaosPool Pool)>? _catalog;

    // Do not execute game callbacks, access entities or query native APIs here.
    // In particular the first draw must not JIT every solver and festival on the
    // same tick that CS2 is resetting the round.
    private void PrepareForMatch()
    {
        string path = Path.Combine(ModuleDirectory, "chaos-pool.json");
        var token = _prepareStop.Token;
        _catalog = Task.Run(() =>
        {
            long stamp = File.GetLastWriteTimeUtc(path).Ticks;
            var pool = ChaosPool.Read(path);
            return (stamp, pool);
        }, token);
        _ = Task.Run(() =>
        {
            try
            {
                const BindingFlags flags = BindingFlags.DeclaredOnly | BindingFlags.Static |
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                foreach (var type in typeof(ChaosPlugin).Assembly.GetTypes())
                {
                    if (type.ContainsGenericParameters) continue;
                    foreach (var method in type.GetMethods(flags))
                    {
                        if (token.IsCancellationRequested) return;
                        if (!method.IsAbstract && !method.ContainsGenericParameters && method.GetMethodBody() != null)
                            RuntimeHelpers.PrepareMethod(method.MethodHandle);
                    }
                }
                if (_catalog.IsCompletedSuccessfully && !token.IsCancellationRequested)
                    _catalog.Result.Pool.Draw(7, new HashSet<string>(), _ => true, new Random(0), requireFollowingGroup: true);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine("[草台杯] 轮盘后台预热未完成：" + error.Message);
            }
        }, token);
    }

    private ChaosPool ReadCatalog()
    {
        var path = Path.Combine(ModuleDirectory, "chaos-pool.json");
        if (_catalog is { IsCompletedSuccessfully: true } ready &&
            ready.Result.Stamp == File.GetLastWriteTimeUtc(path).Ticks) return ready.Result.Pool;
        return ChaosPool.Read(path);
    }
}
