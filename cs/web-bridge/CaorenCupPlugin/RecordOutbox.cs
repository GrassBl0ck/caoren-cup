using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;

namespace CaorenCupPlugin;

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
    private readonly Task _writer, _sender;
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public RecordOutbox(string directory, HttpClient client, Action<string> warn)
    {
        _directory = directory;
        _client = client;
        _warn = warn;
        _writer = Task.Run(WriteLoop);
        _sender = Task.Run(SendLoop);
    }

    public bool Offer(object packet, object? recovery = null) => _incoming.Writer.TryWrite(new(packet, recovery));

    internal static void Serialize(Stream target, object data) => JsonSerializer.Serialize(target, data, Options);

    private static void Persist(string file, object data)
    {
        using (var stream = File.Create(file + ".tmp"))
        {
            Serialize(stream, data);
            stream.Flush(true);
        }
        File.Move(file + ".tmp", file, true);
    }

    private async Task WriteLoop()
    {
        long serial = DateTime.UtcNow.Ticks;
        var marker = Path.Combine(_directory, "records-open.recovery");
        try
        {
            // An instance owns its own outbox. If it exited without a terminal event,
            // queue an abort after all previously spooled rounds, before new matches.
            if (File.Exists(marker))
            {
                File.Move(marker, Path.Combine(_directory, $"{serial:D19}-{Guid.NewGuid():N}.json"));
                if (_wake.CurrentCount == 0) _wake.Release();
            }
        }
        catch (Exception ex) { _warn("恢复未完成战绩失败：" + ex.Message); }
        await foreach (var item in _incoming.Reader.ReadAllAsync())
        {
            try
            {
                Directory.CreateDirectory(_directory);
                serial = Math.Max(DateTime.UtcNow.Ticks, serial + 1);
                var file = Path.Combine(_directory, $"{serial:D19}-{Guid.NewGuid():N}.json");
                Persist(file, item.Packet);
                if (item.Recovery is not null) Persist(marker, item.Recovery);
                else File.Delete(marker);
                if (_wake.CurrentCount == 0) _wake.Release();
            }
            catch (Exception ex) { _warn("写入战绩失败：" + ex.Message); }
        }
    }

    private async Task SendLoop()
    {
        var ct = _stop.Token;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (Directory.Exists(_directory))
                {
                    foreach (var file in Directory.EnumerateFiles(_directory, "*.json").Order(StringComparer.Ordinal))
                    {
                        if (!System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(file), @"^\d{19}-[a-f0-9]{32}\.json$")) continue;
                        ct.ThrowIfCancellationRequested();
                        using var body = new ByteArrayContent(await File.ReadAllBytesAsync(file, ct));
                        body.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                        using var result = await _client.PostAsync("api/plugin/records", body, ct);
                        if ((int)result.StatusCode is 400 or 409 or 413)
                        {
                            File.Move(file, file + ".rejected");
                            _warn("战绩协议拒绝，已保留待复查：" + Path.GetFileName(file));
                            continue;
                        }
                        result.EnsureSuccessStatusCode();
                        if (result.Content.Headers.ContentType?.MediaType != "application/json")
                            throw new InvalidDataException("战绩服务器未返回 JSON 回执");
                        using var ack = JsonDocument.Parse(await result.Content.ReadAsByteArrayAsync(ct));
                        using var sent = JsonDocument.Parse(body.ReadAsStream(ct));
                        if (!ack.RootElement.TryGetProperty("success", out var ok) || ok.ValueKind != JsonValueKind.True ||
                            !ack.RootElement.TryGetProperty("id", out var id) || id.GetString() != sent.RootElement.GetProperty("id").GetString())
                            throw new InvalidDataException("战绩未确认");
                        File.Delete(file);
                    }
                }
                await _wake.WaitAsync(TimeSpan.FromSeconds(15), ct);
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
        await Task.WhenAll(_writer, _sender);
        _stop.Dispose();
        _wake.Dispose();
    }
}
