using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;

namespace CaorenCup.Gamemodes.Infection;

internal sealed record InfectionEventBrush(InfectionEventSiteLabel Label, string Model, Vector3 Min, Vector3 Max,
    uint Handle, uint Index);

internal sealed record InfectionEventSite(InfectionEventSiteLabel Label, uint Brush, int Index, Vector3 Floor);

internal sealed record InfectionBombTargetProfile(string Model, Vector3 Min, Vector3 Max, IReadOnlyList<Vector3> Hints);

internal sealed record InfectionBombSites(string StockSha, InfectionBombTargetProfile A, InfectionBombTargetProfile B)
{
    internal static InfectionBombSites Load(string moduleDirectory, string map)
    {
        using var input = File.OpenRead(InfectionStockMaps.ReadTerritoryPath(moduleDirectory, map));
        using var document = JsonDocument.Parse(input);
        var root = document.RootElement;
        var sites = root.GetProperty("bombSites");
        var sha = root.GetProperty("stockMapSha256").GetString() ?? "";
        var a = ReadTarget(sites.GetProperty("A"));
        var b = ReadTarget(sites.GetProperty("B"));
        if (root.GetProperty("map").GetString() != map || sha.Length != 64 || !sha.All(Uri.IsHexDigit) ||
            a.Model == b.Model)
            throw new InvalidDataException($"{map} 的原版地图指纹或 A/B 实体配置无效。");
        return new(sha, a, b);

        InfectionBombTargetProfile ReadTarget(JsonElement site)
        {
            var model = site.GetProperty("model").GetString() ?? "";
            var min = ReadPosition(site.GetProperty("min"));
            var max = ReadPosition(site.GetProperty("max"));
            var hints = site.GetProperty("hints").EnumerateArray().Select(ReadPosition).ToArray();
            if (!model.StartsWith($"maps/{map}/entities/", StringComparison.Ordinal) ||
                !model.EndsWith(".vmdl", StringComparison.Ordinal) ||
                min.X >= max.X || min.Y >= max.Y || min.Z >= max.Z || hints.Length is 0 or > 8 ||
                hints.Any(hint => !InfectionEventSites.Inside(hint, min, max)))
                throw new InvalidDataException($"{map} 的爆破区或落点配置无效。");
            return new(model, min, max, hints);
        }

        static Vector3 ReadPosition(JsonElement vector)
        {
            if (vector.GetArrayLength() != 3) throw new InvalidDataException("爆破区坐标必须是三维坐标。");
            var value = new Vector3(vector[0].GetSingle(), vector[1].GetSingle(), vector[2].GetSingle());
            if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z))
                throw new InvalidDataException("爆破区坐标无效。");
            return value;
        }
    }
}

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

    internal static bool Inside(Vector3 point, Vector3 min, Vector3 max) =>
        Vector3.Min(point, max) == point && Vector3.Max(point, min) == point;

    internal static (InfectionEventSite A, InfectionEventSite B) ResolveProfile(IReadOnlyList<InfectionEventBrush> brushes,
        InfectionBombSites profile, Func<Vector3, Vector3?> clearFloor)
    {
        if (brushes.Count != 2 || brushes[0].Handle == brushes[1].Handle || brushes[0].Index == brushes[1].Index)
            throw new InvalidOperationException("原版 A/B 爆破区数量或身份不符。");
        return (Find(InfectionEventSiteLabel.A, profile.A), Find(InfectionEventSiteLabel.B, profile.B));

        InfectionEventSite Find(InfectionEventSiteLabel label, InfectionBombTargetProfile target)
        {
            var brush = brushes.SingleOrDefault(b => b.Label == label && b.Model == target.Model &&
                NearBounds(b.Min, target.Min) && NearBounds(b.Max, target.Max) &&
                b.Handle is not (0 or uint.MaxValue) && b.Index > 0)
                ?? throw new InvalidOperationException($"原版 {label} 点爆破区签名不符。");
            foreach (var hint in target.Hints)
                if (clearFloor(hint) is { } floor && Inside(floor, brush.Min, brush.Max))
                    return new(label, brush.Handle, checked((int)brush.Index), floor);
            throw new InvalidOperationException($"原版 {label} 点未找到可用落点。");
        }

        static bool NearBounds(Vector3 actual, Vector3 expected)
        {
            // The VPK hull extrema and the engine's world-space extrema may round differently.
            var delta = Vector3.Abs(actual - expected);
            return delta.X <= 2 && delta.Y <= 2 && delta.Z <= 2;
        }
    }

    // Worker only: CSS GameDirectory has been captured on the game thread. Never use the engine here.
    internal static string? CheckStockFile(string gameDirectory, string map, string sha)
    {
        try
        {
            if (!Path.IsPathFullyQualified(gameDirectory)) return "CSS 游戏根路径无效。";
            if (!InfectionStockMaps.IsKnown(map)) return "没有对应的官方地图。";
            var stem = Path.Combine(gameDirectory, "csgo", "maps", map);
            if (Directory.Exists(stem) || new[] { ".bsp", ".vmap", ".vmap_c", "_dir.vpk" }.Any(ext => File.Exists(stem + ext)))
                return "不是已验证的独立原版地图布局。";
            using var file = File.OpenRead(stem + ".vpk");
            return string.Equals(Convert.ToHexString(SHA256.HashData(file)), sha, StringComparison.OrdinalIgnoreCase)
                ? null : "原版地图 VPK SHA-256 不匹配。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return "无法读取原版地图 VPK：" + ex.Message;
        }
    }
}

// One prep result per loaded map; dropping a job does not wait for or run its completion on the game thread.
internal sealed class InfectionC4Map
{
    private string? _map;
    private Task<(InfectionBombSites? Sites, string? Error)>? _job;

    internal void Prepare(string? map, string gameDirectory, string moduleDirectory, bool linux)
    {
        _map = map;
        _job = linux && map is not null && InfectionStockMaps.IsKnown(map) ? Task.Run(() =>
        {
            var sites = map == InfectionEventSites.Map ? null : InfectionBombSites.Load(moduleDirectory, map);
            return (sites, InfectionEventSites.CheckStockFile(gameDirectory, map, sites?.StockSha ?? InfectionEventSites.Sha));
        }) : null;
    }

    internal void EnsurePrepared(string? map, string gameDirectory, string moduleDirectory, bool linux)
    {
        if (_job is null || _map != map) Prepare(map, gameDirectory, moduleDirectory, linux);
    }

    internal void Clear()
    {
        _job = null;
        _map = null;
    }

    internal InfectionBombSites? RequireStock(string map)
    {
        if (_map != map || _job is not { } job)
            throw new InvalidOperationException("天降 C4 只支持已验证的 Linux 原版地图。");
        if (!job.IsCompleted) throw new InvalidOperationException("天降 C4 原版地图 SHA-256 尚在预检，本次跳过。");
        if (!job.IsCompletedSuccessfully)
            throw new InvalidOperationException("天降 C4 地图预检失败。", job.Exception);
        var (sites, error) = job.Result;
        if (error is not null) throw new InvalidOperationException(error);
        return sites;
    }
}
