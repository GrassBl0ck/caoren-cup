using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace CaorenCupPlugin.Tests;

public sealed class DesktopArrivalTests
{
    private const ulong SteamId = 76561198000000060;
    private const long Start = 1_780_000_000_123;
    private static DesktopArrival Connection() => new(37, 2_083, SteamId, Start);

    [Fact]
    public void SlotReuseRequiresTheOriginalUserAndEntitySerial()
    {
        var arrival = Connection();
        Assert.True(arrival.SameConnection(37, 2_083));
        Assert.False(arrival.SameConnection(37, 2_084));
        Assert.False(arrival.SameConnection(38, 2_083));
        Assert.False(arrival.SameConnection(null, 2_083));
    }

    [Fact]
    public void WaitsForAuthorizationOnceAndDoesNotConvertAnOldOrMismatchedConnection()
    {
        var arrival = Connection();
        Assert.Equal(ArrivalDecision.Wait, arrival.Check(SteamId, null, Start));
        Assert.Equal(ArrivalDecision.Wait, arrival.Check(SteamId, 0, Start + 500));
        Assert.Equal(ArrivalDecision.Confirmed, arrival.Check(SteamId, SteamId, Start + 1000));
        Assert.Equal(ArrivalDecision.Ignore, arrival.Check(SteamId, SteamId, Start + 2000));

        var mismatch = Connection();
        Assert.Equal(ArrivalDecision.Ignore, mismatch.Check(SteamId, SteamId + 1, Start));
        Assert.Equal(ArrivalDecision.Ignore, mismatch.Check(SteamId, SteamId, Start + 1));
        Assert.Equal(ArrivalDecision.Ignore, Connection().Check(SteamId + 1, SteamId + 1, Start));
        Assert.Equal(ArrivalDecision.Ignore, Connection().Check(SteamId, SteamId, Start + 10_001));
        Assert.Equal(ArrivalDecision.Ignore, Connection().Check(SteamId, SteamId, Start - 1));
    }

    [Fact]
    public void InitiallyEmptyIdentityCannotConfirmUntilBothIdsAgree()
    {
        var arrival = new DesktopArrival(37, 2_083, 0, Start);
        Assert.Equal(ArrivalDecision.Wait, arrival.Check(0, 0, Start));
        Assert.Equal(ArrivalDecision.Wait, arrival.Check(SteamId, null, Start + 1000));
        Assert.Equal(ArrivalDecision.Confirmed, arrival.Check(SteamId, SteamId, Start + 2000));

        var neverAuthorized = Connection();
        for (var i = 0; i < 10; i++)
            Assert.Equal(ArrivalDecision.Wait, neverAuthorized.Check(SteamId, null, Start));
        Assert.Equal(ArrivalDecision.Ignore, neverAuthorized.Check(SteamId, null, Start));
    }

    [Theory]
    [InlineData("192.0.2.17:27005", "192.0.2.17")]
    [InlineData("192.0.2.17", "192.0.2.17")]
    [InlineData("[2001:db8::26]:27005", "2001:db8::26")]
    [InlineData("2001:db8::26", "2001:db8::26")]
    [InlineData("[::ffff:192.0.2.17]:27005", "192.0.2.17")]
    [InlineData("localhost:27005", null)]
    [InlineData("203.0.113.3:99999", null)]
    [InlineData("127.0.0.1:27005", null)]
    [InlineData("[::1]:27005", null)]
    [InlineData("0.0.0.0", null)]
    [InlineData("[::]:0", null)]
    [InlineData("224.0.0.1", null)]
    [InlineData("123", null)]
    [InlineData(null, null)]
    public void SendsOnlyTheNormalizedRemoteAddress(string? endpoint, string? expected) =>
        Assert.Equal(expected, DesktopArrival.RemoteAddress(endpoint));

    [Theory]
    [InlineData(null)]
    [InlineData("final-1")]
    public async Task ReportsOriginalConnectTimeViaTheExistingAuthenticatedClientEvenIfOldSiteReturns404(string? match)
    {
        var handler = new CaptureHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.invalid/") };
        http.DefaultRequestHeaders.Add("x-caoren-plugin-token", "test-only");
        var arrival = Connection();
        Assert.Equal(ArrivalDecision.Confirmed, arrival.Check(SteamId, SteamId, Start + 3000));
        await arrival.NotifyAsync(http, "192.0.2.17", match, CancellationToken.None);

        Assert.Equal(1, handler.Count);
        Assert.Equal(HttpMethod.Post, handler.Method);
        Assert.Equal("https://example.invalid/api/plugin/desktop-arrival", handler.Uri);
        Assert.True(handler.Authenticated);
        var body = handler.Body;
        Assert.Equal(match == null ? 3 : 4, body.EnumerateObject().Count());
        Assert.Equal("76561198000000060", body.GetProperty("steamId").GetString());
        Assert.Equal("192.0.2.17", body.GetProperty("address").GetString());
        Assert.Equal(Start, body.GetProperty("connectedAt").GetInt64());
        if (match != null) Assert.Equal(match, body.GetProperty("formalHostMatchId").GetString());
    }

    [Fact]
    public async Task CannotSendUntilConfirmedOrSendTwiceAfterAConnectionFailure()
    {
        var handler = new CaptureHandler { Offline = true };
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.invalid/") };
        var arrival = Connection();
        Assert.Equal(ArrivalDecision.Wait, arrival.Check(SteamId, null, Start));
        await arrival.NotifyAsync(http, "192.0.2.17", null, CancellationToken.None);
        Assert.Equal(0, handler.Count);
        Assert.Equal(ArrivalDecision.Confirmed, arrival.Check(SteamId, SteamId, Start + 500));
        await arrival.NotifyAsync(http, "192.0.2.17", null, CancellationToken.None);
        await arrival.NotifyAsync(http, "192.0.2.17", null, CancellationToken.None);
        Assert.Equal(1, handler.Count);
    }

    [Fact]
    public async Task UnloadingCancelsAHungSiteWithoutRetrying()
    {
        var handler = new CaptureHandler { Stall = true };
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.invalid/") };
        using var stop = new CancellationTokenSource();
        var arrival = Connection();
        Assert.Equal(ArrivalDecision.Confirmed, arrival.Check(SteamId, SteamId, Start));
        var task = arrival.NotifyAsync(http, "192.0.2.17", null, stop.Token);
        stop.Cancel();
        await task.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(1, handler.Count);
    }

    [Theory]
    [InlineData(1, "", "login")]
    [InlineData(2, "bind", "bind")]
    [InlineData(2, "BIND", "bind")]
    [InlineData(2, "other", null)]
    public void ExistingCodeCommandsRemainAvailable(int count, string arg, string? purpose) =>
        Assert.Equal(purpose, CaorenCupPlugin.GameCodePurpose(count, arg));

    [Theory]
    [InlineData("login", "登录 / 注册")]
    [InlineData("bind", "绑定此账号")]
    public async Task PausedPlayerEntryDirectsPlayersToTheClient(string purpose, string action)
    {
        using var response = new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = JsonContent.Create(new { success = false, error = "web_players_paused" }),
        };
        var message = await CaorenCupPlugin.ReadPausedPlayerMessageAsync(response, purpose);
        Assert.Contains("客户端", message);
        Assert.Contains(action, message);
        Assert.DoesNotContain("网页", message);
        Assert.DoesNotContain("/ccbind", message);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, true, null)]
    [InlineData(HttpStatusCode.Forbidden, false, "invalid_token")]
    [InlineData(HttpStatusCode.Forbidden, true, "web_players_paused")]
    [InlineData(HttpStatusCode.ServiceUnavailable, false, "web_players_paused")]
    public async Task OtherServerResponsesKeepTheirNormalLoginPath(HttpStatusCode status, bool success, string? error)
    {
        using var response = new HttpResponseMessage(status)
        {
            Content = JsonContent.Create(new { success, error, code = "test-only", purpose = "login" }),
        };
        Assert.Null(await CaorenCupPlugin.ReadPausedPlayerMessageAsync(response, "login"));
        if (status == HttpStatusCode.OK)
        {
            var result = await response.Content.ReadFromJsonAsync<PluginGameLoginCodeResponse>();
            Assert.Equal("test-only", result?.Code);
        }
    }

    private sealed class CaptureHandler : HttpMessageHandler
    {
        internal int Count;
        internal HttpMethod? Method;
        internal string? Uri;
        internal bool Authenticated;
        internal JsonElement Body;
        internal bool Stall;
        internal bool Offline;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Count++;
            if (Offline) throw new HttpRequestException();
            if (Stall) await Task.Delay(Timeout.Infinite, token);
            Method = request.Method;
            Uri = request.RequestUri?.AbsoluteUri;
            Authenticated = request.Headers.GetValues("x-caoren-plugin-token").Single() == "test-only";
            Body = JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(token));
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }
}
