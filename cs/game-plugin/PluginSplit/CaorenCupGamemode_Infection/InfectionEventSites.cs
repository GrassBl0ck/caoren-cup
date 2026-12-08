using System.Numerics;
using System.Security.Cryptography;

namespace CaorenCup.Gamemodes.Infection;

internal sealed record InfectionEventBrush(InfectionEventSiteLabel Label, string Model, Vector3 Min, Vector3 Max,
    uint Handle, uint Index);

internal sealed record InfectionEventSite(InfectionEventSiteLabel Label, uint Brush, int Index, Vector3 Floor);

internal static class InfectionEventSites
{
    internal const string Map = "de_dust2";
    internal const string Sha = "51D6BB432B6553BFAE6C38219A527C5DE2464A2B107080F2B8BE7D8427EBB885";

    private sealed record Signature(string Model, Vector3 Min, Vector3 Max, Vector3 Hint);
    private static readonly Signature[] Stock = [
        new("maps/de_dust2/entities/unnamed_2_23316.vmdl", new(976, 2336, 96), new(1248, 2624, 192), new(1145, 2476, 98)),
        new("maps/de_dust2/entities/unnamed_2_23326.vmdl", new(-1728, 2496, 0), new(-1344, 2864, 96), new(-1536, 2677, 9.33f))
    ];

    internal static (InfectionEventSite A, InfectionEventSite B) Resolve(IReadOnlyList<InfectionEventBrush> brushes,
        Func<Vector3, Vector3?> clearFloor)
    {
        if (brushes.Count != 2 || brushes[0].Handle == brushes[1].Handle || brushes[0].Index == brushes[1].Index)
            throw new InvalidOperationException("原版 A/B 爆破区数量或身份不符。");
        return (Find(InfectionEventSiteLabel.A, Stock[0]), Find(InfectionEventSiteLabel.B, Stock[1]));

        InfectionEventSite Find(InfectionEventSiteLabel label, Signature sig)
        {
            var brush = brushes.SingleOrDefault(b => b.Label == label && b.Model == sig.Model &&
                b.Min == sig.Min && b.Max == sig.Max && b.Handle is not (0 or uint.MaxValue) && b.Index > 0)
                ?? throw new InvalidOperationException($"原版 {label} 点爆破区签名不符。");
            if (clearFloor(sig.Hint) is not { } floor ||
                !(floor.X >= sig.Min.X && floor.X <= sig.Max.X && floor.Y >= sig.Min.Y && floor.Y <= sig.Max.Y &&
                  floor.Z >= sig.Min.Z && floor.Z <= sig.Max.Z))
                throw new InvalidOperationException($"原版 {label} 点未通过落地及净空检查。");
            return new(label, brush.Handle, checked((int)brush.Index), floor);
        }
    }

    // Worker only: CSS GameDirectory has been captured on the game thread. Never use the engine here.
    internal static string? CheckStockFile(string gameDirectory)
    {
        try
        {
            if (!Path.IsPathFullyQualified(gameDirectory)) return "CSS 游戏根路径无效。";
            var stem = Path.Combine(gameDirectory, "csgo", "maps", Map);
            if (Directory.Exists(stem) || new[] { ".bsp", ".vmap", ".vmap_c", "_dir.vpk" }.Any(ext => File.Exists(stem + ext)))
                return "不是已验证的独立原版地图布局。";
            using var file = File.OpenRead(stem + ".vpk");
            return Convert.ToHexString(SHA256.HashData(file)) == Sha ? null : "原版地图 VPK SHA-256 不匹配。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return "无法读取原版地图 VPK：" + ex.Message;
        }
    }
}

// One prep result per loaded map; dropping a job does not wait for or run its completion on the game thread.
internal sealed class InfectionC4Map(Func<string, Task<string?>> startCheck)
{
    private Task<string?>? _job;

    internal InfectionC4Map() : this(root => Task.Run(() => InfectionEventSites.CheckStockFile(root))) { }

    internal void Prepare(string? map, string gameDirectory, bool linux)
    {
        _job = linux && map == InfectionEventSites.Map ? startCheck(gameDirectory) : null;
    }

    internal void EnsurePrepared(string? map, string gameDirectory, bool linux)
    {
        if (_job is null) Prepare(map, gameDirectory, linux);
    }

    internal void Clear() => _job = null;

    internal void RequireStock(string map)
    {
        if (map != InfectionEventSites.Map || _job is not { } job)
            throw new InvalidOperationException("天降 C4 仅支持已验证的 Linux 原版 de_dust2。");
        if (!job.IsCompleted) throw new InvalidOperationException("天降 C4 原版地图 SHA-256 尚在预检，本次跳过。");
        if (!job.IsCompletedSuccessfully)
            throw new InvalidOperationException("天降 C4 地图预检失败。", job.Exception);
        if (job.Result is { } reason) throw new InvalidOperationException(reason);
    }
}
