using System.Net;
using System.Text;
using System.Text.Json;
using Xunit;

namespace CaorenCupPlugin.Tests;

public sealed class RecordOutboxTests
{
    private sealed class Fake(Func<int, string, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public int Count;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            return reply(Interlocked.Increment(ref Count), doc.RootElement.GetProperty("id").GetString()!);
        }
    }
    private static HttpResponseMessage Ack(string id) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(new { success = true, id }), Encoding.UTF8, "application/json")
    };
    private static HttpClient Client(Fake fake) => new(fake) { BaseAddress = new Uri("http://localhost/") };

    [Theory]
    [InlineData("text/html", "<html>old site</html>")]
    [InlineData("application/json", "{\"success\":false}")]
    [InlineData("application/json", "{\"success\":true,\"id\":\"wrong\"}")]
    public async Task MissingAckSurvivesRestart(string mime, string message)
    {
        using var temp = new TestFolder();
        var failed = new TaskCompletionSource();
        using var offline = Client(new Fake((_,_)=>new(HttpStatusCode.OK) {
            Content = new StringContent(message,Encoding.UTF8,mime)
        }));
        await using(var writer = new RecordOutbox(temp.Path,offline,_=>failed.TrySetResult()))
        {
            Assert.True(writer.Offer(new {Id = "one"}));
            await failed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        Assert.Single(Directory.GetFiles(temp.Path,"*.json"));
        var good = new Fake((_,id)=>Ack(id));
        using var online = Client(good);
        await using var reader = new RecordOutbox(temp.Path,online,_=>{});
        await WaitForFlush(temp.Path,good,1);
    }

    [Fact]
    public async Task LastOpenMatchIsMarkedInterruptedAfterRestart()
    {
        using var temp = new TestFolder();
        var first = new Fake((_,id)=>Ack(id));
        using var client = Client(first);
        await using (var outbox = new RecordOutbox(temp.Path,client,_=>{}))
        {
            Assert.True(outbox.Offer(new {Id = "round"},new {Id = "recovery", State = "aborted"}));
            await WaitForFlush(temp.Path,first,1);
        }
        var received = new List<string>();
        var second = new Fake((_,id)=>{received.Add(id);return Ack(id);});
        using var online=Client(second);
        await using (var outbox = new RecordOutbox(temp.Path,online,_=>{}))
        {
            Assert.True(outbox.Offer(new {Id = "another-match"}));
            await WaitForFlush(temp.Path,second,2);
        }
        Assert.Equal(["recovery","another-match"],received);
        Assert.Empty(Directory.GetFiles(temp.Path));
    }

    [Fact]
    public async Task QuarantineInvalidPacketsWithoutStarvingNextMatch()
    {
        using var temp = new TestFolder();
        var server = new Fake((n,id)=>n switch {
            1=>new(HttpStatusCode.BadRequest), 2=>new(HttpStatusCode.RequestEntityTooLarge),
            3=>new(HttpStatusCode.Conflict), _=>Ack(id)
        });
        using var client = Client(server);
        await using var writer = new RecordOutbox(temp.Path,client,_=>{});
        for(int i=0;i<4;i++)Assert.True(writer.Offer(new {Id = i.ToString()}));
        await WaitForFlush(temp.Path,server,4);
        Assert.Equal(3,Directory.GetFiles(temp.Path,"*.rejected").Length);
    }

    private static async Task WaitForFlush(string path, Fake handler,int target)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(6));
        while(Volatile.Read(ref handler.Count)<target || Directory.GetFiles(path,"*.json").Length>0)
            await Task.Delay(10,timeout.Token);
    }
    private sealed class TestFolder : IDisposable
    {
        private readonly DirectoryInfo _folder=Directory.CreateTempSubdirectory("records-test-");
        public string Path=>_folder.FullName;
        public void Dispose()=>_folder.Delete(true);
    }
}
