using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;

namespace CaotaiCupPlugin;

// No game handles cross this boundary. Disk and retry work run independently.
public sealed class RecordOutbox : IAsyncDisposable
{
    private sealed record Work(object Packet, object? Recovery);
    private readonly Channel<Work> _incoming = Channel.CreateBounded<Work>(128);
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly string _directory;
    private readonly HttpClient _client;
    private readonly Action<string> _warn;
    private readonly Task _writer;
    private volatile string? _publishing;
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public RecordOutbox(string directory, HttpClient client, Action<string> warn)
    {
        _directory = directory;
        _client = client;
        _warn = warn;
        _writer = Task.Run(WriteLoop);
    }

    public bool Offer(object packet, object? recovery = null) => _incoming.Writer.TryWrite(new(packet, recovery));

    internal static void Serialize(Stream target, object data) => JsonSerializer.Serialize(target, data, Options);

    private static void Stage(string file, object data)
    {
        using var stream = File.Create(file + ".tmp");
        Serialize(stream, data);
        stream.Flush(true);
    }

    private IEnumerable<string> QueueFiles() => Directory.Exists(_directory)
        ? Directory.EnumerateFiles(_directory, "*.json").Where(file =>
            System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(file), @"^[0-9]{19}-[a-f0-9]{32}\.json$"))
        : [];

    private static bool ClosedBy(string marker, string last)
    {
        try
        {
            using var open = JsonDocument.Parse(File.ReadAllBytes(marker));
            using var queued = JsonDocument.Parse(File.ReadAllBytes(last));
            var packet = queued.RootElement;
            return packet.GetProperty("state").GetString() is "complete" or "surrender" or "aborted"
                && packet.GetProperty("id").GetString() is { Length: > 0 } id
                && open.RootElement.GetProperty("id").GetString() == id
                && packet.GetProperty("start").GetInt64() == open.RootElement.GetProperty("start").GetInt64()
                && packet.GetProperty("mode").GetString() == open.RootElement.GetProperty("mode").GetString()
                && packet.GetProperty("timeline").GetInt64() == open.RootElement.GetProperty("timeline").GetInt64();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            // Old or malformed files go through normal per-packet handling.
            return false;
        }
    }

    private async Task RetryDisk(Action write)
    {
        var delay = 250;
        while (true)
        {
            try
            {
                write();
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (_stop.IsCancellationRequested) throw;
                _warn("战绩写入待重试：" + ex.Message);
                try { await Task.Delay(delay, _stop.Token); }
                catch (OperationCanceledException) { /* One final attempt during unload. */ }
                delay = Math.Min(delay * 2, 15000);
            }
        }
    }

    private async Task WriteLoop()
    {
        long serial = 0;
        string NextFile()
        {
            serial = Math.Max(DateTime.UtcNow.Ticks, serial + 1);
            return Path.Combine(_directory, $"{serial:D19}-{Guid.NewGuid():N}.json");
        }

        var marker = Path.Combine(_directory, "records-open.recovery");
        try
        {
            // Inspect the tail before the sender can consume it, even after clock rollback.
            await RetryDisk(() =>
            {
                var last = QueueFiles().Max(StringComparer.Ordinal);
                if (last != null && long.TryParse(Path.GetFileName(last).AsSpan(0, 19), out var ticks))
                    serial = Math.Min(ticks, DateTime.MaxValue.Ticks);
                if (!File.Exists(marker)) return;
                if (last != null && ClosedBy(marker, last)) File.Delete(marker);
                else File.Move(marker, NextFile());
            });
        }
        catch (Exception ex) { _warn("恢复未完成战绩失败：" + ex.Message); }

        var sender = Task.Run(SendLoop);
        await foreach (var item in _incoming.Reader.ReadAllAsync())
        {
            var file = NextFile();
            try
            {
                await RetryDisk(() =>
                {
                    Directory.CreateDirectory(_directory);
                    // Open before publication. For settlement keep the terminal packet
                    // out of the sender's snapshot until its marker is cleared.
                    Stage(file, item.Packet);
                    if (item.Recovery is not null)
                    {
                        Stage(marker, item.Recovery);
                        File.Move(marker + ".tmp", marker, true);
                    }
                    _publishing = file;
                    File.Move(file + ".tmp", file);
                });
                if (item.Recovery is null) await RetryDisk(() => File.Delete(marker));
                _publishing = null;
                if (_wake.CurrentCount == 0) _wake.Release();
            }
            catch (Exception ex) { _warn("写入战绩失败：" + ex.Message); }
        }
        await sender;
    }

    private void Reject(string file, string reason)
    {
        var target = file + ".rejected";
        if (File.Exists(target)) target = $"{file}.{Guid.NewGuid():N}.rejected";
        File.Move(file, target);
        _warn(reason + "，已保留待复查：" + Path.GetFileName(target));
    }

    private static string? PacketId(byte[] data)
    {
        try
        {
            using var sent = JsonDocument.Parse(data);
            return sent.RootElement.ValueKind == JsonValueKind.Object &&
                sent.RootElement.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
                ? id.GetString() : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
    }

    private async Task SendLoop()
    {
        var ct = _stop.Token;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var changed = false;
                foreach (var file in QueueFiles().Order(StringComparer.Ordinal))
                {
                    ct.ThrowIfCancellationRequested();
                    if (file == _publishing) break;
                    var data = await File.ReadAllBytesAsync(file, ct);
                    var packetId = PacketId(data);
                    if (string.IsNullOrWhiteSpace(packetId))
                    {
                        Reject(file, "本地战绩包损坏");
                        continue;
                    }
                    using var body = new ByteArrayContent(data);
                    body.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                    using var result = await _client.PostAsync("api/plugin/records", body, ct);
                    // A manual retry may have replaced this path while HTTP was in flight.
                    var current = await File.ReadAllBytesAsync(file, ct);
                    if (!data.AsSpan().SequenceEqual(current))
                    {
                        changed = true;
                        break;
                    }
                    if ((int)result.StatusCode is 400 or 409 or 413)
                    {
                        Reject(file, "战绩协议拒绝");
                        continue;
                    }
                    result.EnsureSuccessStatusCode();
                    if (result.Content.Headers.ContentType?.MediaType != "application/json")
                        throw new InvalidDataException("战绩服务器未返回 JSON 回执");
                    using var ack = JsonDocument.Parse(await result.Content.ReadAsByteArrayAsync(ct));
                    if (!ack.RootElement.TryGetProperty("success", out var ok) || ok.ValueKind != JsonValueKind.True ||
                        !ack.RootElement.TryGetProperty("id", out var id) || id.GetString() != packetId)
                        throw new InvalidDataException("战绩未确认");
                    File.Delete(file);
                }
                if (!changed) await _wake.WaitAsync(TimeSpan.FromSeconds(15), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                _warn("战绩待补传：" + ex.Message);
                try { await Task.Delay(TimeSpan.FromSeconds(15), ct); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _incoming.Writer.TryComplete();
        _stop.Cancel();
        await _writer;
        _stop.Dispose();
        _wake.Dispose();
    }
}
