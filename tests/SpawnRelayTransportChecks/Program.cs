using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using SrankFlag;

var builder = WebApplication.CreateBuilder();
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
await using var server = builder.Build();
server.UseWebSockets();
int denied = 0, limited = 0, connections = 0, redirects = 0;
int policyConnections = 0, policyFrames = 0;
var policyClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var wire = new TaskCompletionSource<(string, string, string, string, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
var close = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var queued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var newRound = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var afterRound = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
server.MapGet("/denied", context => { Interlocked.Increment(ref denied); context.Response.StatusCode = 403; return Task.CompletedTask; });
server.MapGet("/redirect", context => { Interlocked.Increment(ref redirects); context.Response.Redirect("/denied"); return Task.CompletedTask; });
server.MapGet("/busy", context => { Interlocked.Increment(ref limited); context.Response.StatusCode = 429; context.Response.Headers.RetryAfter = "299"; return Task.CompletedTask; });
server.MapGet("/maintenance", context => { context.Response.StatusCode = 503; context.Response.Headers.RetryAfter = "360"; return Task.CompletedTask; });
server.MapGet("/stale", async context =>
{
    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    await socket.SendAsync("""{"Type":"Counter","WorldId":123,"TerritoryId":621,"Time":1770000000,"Counter":{"0":21}}"""u8.ToArray(),
        WebSocketMessageType.Text, true, context.RequestAborted);
    await socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, "stop", context.RequestAborted);
});
server.MapGet("/round", async context =>
{
    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    var buffer = new byte[2048];
    async Task<string> Read()
    {
        var packet = await socket.ReceiveAsync(buffer.AsMemory(), context.RequestAborted);
        return Encoding.UTF8.GetString(buffer, 0, packet.Count);
    }
    await Read(); // The initial query keeps further sends queued for one second.
    await queued.Task.WaitAsync(context.RequestAborted);
    await socket.SendAsync("""{"Type":"Attempt","WorldId":123,"TerritoryId":621,"InstanceId":1,"Failed":false}"""u8.ToArray(),
        WebSocketMessageType.Text, true, context.RequestAborted);
    await newRound.Task.WaitAsync(context.RequestAborted);
    await socket.SendAsync("""{"Type":"ggnore","WorldId":123,"TerritoryId":621,"InstanceId":1,"Failed":false,"Time":102}"""u8.ToArray(),
        WebSocketMessageType.Text, true, context.RequestAborted);
    afterRound.TrySetResult([await Read(), await Read(), await Read()]);
});
server.MapGet("/policy", async context =>
{
    Interlocked.Increment(ref policyConnections);
    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    try
    {
        var buffer = new byte[2048];
        while ((await socket.ReceiveAsync(buffer.AsMemory(), context.RequestAborted)).MessageType != WebSocketMessageType.Close)
            Interlocked.Increment(ref policyFrames);
    }
    catch (OperationCanceledException) { }
    catch (WebSocketException) { }
    finally { policyClosed.TrySetResult(); }
});
server.MapGet("/valid", async context =>
{
    Interlocked.Increment(ref connections);
    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    byte[] buffer = new byte[2048];
    var packet = await socket.ReceiveAsync(buffer.AsMemory(), context.RequestAborted);
    wire.TrySetResult((context.Request.Headers.UserAgent.ToString(), context.Request.Headers["user-type"].ToString(),
        context.Request.Headers["ranks-spawn-helper-user"].ToString(), packet.MessageType.ToString(),
        Encoding.UTF8.GetString(buffer, 0, packet.Count)));
    await socket.SendAsync(new byte[] { 0xff }, WebSocketMessageType.Binary, true, context.RequestAborted);
    await socket.SendAsync("{\"Type\":\"Broad"u8.ToArray(), WebSocketMessageType.Binary, false, context.RequestAborted);
    await socket.SendAsync("cast\",\"Message\":\"施工同步\"}"u8.ToArray(), WebSocketMessageType.Binary, true, context.RequestAborted);
    await close.Task.WaitAsync(context.RequestAborted);
    await socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, "disallowed", context.RequestAborted);
});
await server.StartAsync();
var baseAddress = server.Urls.Single().Replace("http:", "ws:", StringComparison.Ordinal);
int assertions = 0;
void Check(bool pass, string error) { if (!pass) throw new InvalidOperationException(error); assertions++; }
async Task Until(Func<bool> ok)
{
    using var timeout = new CancellationTokenSource(5000);
    while (!ok()) await Task.Delay(10, timeout.Token);
}
using (var client = new SpawnRelayClient(new Uri(baseAddress + "/valid")))
{
    Check(!client.IsConnected && !client.TryQuery(["水晶塔"]), "transport connected or queued without a character session");
    client.Start("无原服务器");
    Check(client.Status.Contains("等待有效") && connections == 0, "incomplete identity was transmitted");
    const string actor = "测试者@水晶塔";
    client.Start(actor);
    await Until(() => client.IsConnected);
    Check(client.TryQuery(["水晶塔"]) && !client.TryQuery(["水晶塔"]), "query cooldown not enforced");
    var (agent, kind, user, frame, json) = await wire.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Check(agent == $"SrankFlag/{typeof(SpawnRelayClient).Assembly.GetName().Version}" && kind == "Dalamud", "wrong client identity");
    Check(user == BitConverter.ToString(Encoding.UTF8.GetBytes(actor)).Replace('-', ' '), "wrong actor encoding");
    Check(frame == "Text" && JsonDocument.Parse(json).RootElement.GetProperty("Type").GetString() == "GetTrackerList", "incorrect wire request");
    RelayInbound? inbound = null;
    await Until(() => client.TryRead(out inbound!));
    Check(inbound is { Type: "Broadcast", Message: "施工同步" }, "fragmented binary update lost");
    Check(!client.TryCount(uint.MaxValue, 147, 1, 113, false, 5) && !client.TryCount(1, 147, 1, 113, false, long.MaxValue), "invalid upload accepted");
    close.SetResult();
    await Until(() => client.Status.Contains("已停止重试"));
    client.Start(actor);
    Check(!client.IsConnected && !client.TryAttempt(1, 147, 1, false) && connections == 1, "policy refusal replayed or accepted attempts");
}
using (var client = new SpawnRelayClient(new Uri(baseAddress + "/denied")))
{
    client.Start("测试者@水晶塔");
    await Until(() => client.Status.Contains("HTTP 403"));
    Check(denied == 1 && !client.IsConnected, "HTTP refusal not terminal");
}
using (var client = new SpawnRelayClient(new Uri(baseAddress + "/redirect")))
{
    client.Start("测试者@水晶塔");
    await Until(() => client.Status.Contains("HTTP 302"));
    Check(redirects == 1 && denied == 1, "sent identity to redirect target");
}
using (var client = new SpawnRelayClient(new Uri(baseAddress + "/busy")))
{
    client.Start("测试者@水晶塔");
    await Until(() => client.Status.Contains("299 秒"));
    client.Stop();
    Check(limited == 1 && client.Status == "联机已关闭", "rate limit or stop during backoff broken");
    client.Start("测试者@水晶塔");
    await Until(() => client.Status.Contains("连接冷却"));
    Check(limited == 1 && !client.IsConnected, "toggling during Retry-After issued another handshake");
}
using (var client = new SpawnRelayClient(new Uri(baseAddress + "/stale")))
{
    client.Start("测试者@水晶塔");
    await Until(() => client.Status.Contains("已停止重试"));
    Check(!client.IsConnected && !client.TryRead(out _), "a closed socket left unread counters for the next connection");
}
using (var client = new SpawnRelayClient(new Uri(baseAddress + "/maintenance")))
{
    client.Start("测试者@水晶塔");
    await Until(() => client.Status.Contains("秒后重试"));
    Check(client.Status.Contains("360 秒"), "ignored Retry-After during maintenance");
}
using (var client = new SpawnRelayClient(new Uri(baseAddress + "/round")))
{
    client.Start("测试者@水晶塔");
    await Until(() => client.IsConnected);
    Check(client.TryQuery(["水晶塔"]) && client.TryCount(123, 621, 1, 0, true, 101) &&
        client.TryAttempt(123, 621, 1, false) && client.TryCount(123, 621, 2, 0, true, 102),
        "could not stage two instances");
    queued.SetResult();
    await Until(() => client.TryRead(out var update) && update.Type == "Attempt");
    Check(client.TryCount(123, 621, 1, 0, true, 103) && client.TryCount(123, 621, 1, 0, true, 104), "new round rejected");
    newRound.SetResult();
    var packets = await afterRound.Task.WaitAsync(TimeSpan.FromSeconds(7));
    using var other = JsonDocument.Parse(packets[0]);
    using var fresh = JsonDocument.Parse(packets[1]);
    using var second = JsonDocument.Parse(packets[2]);
    Check(other.RootElement.GetProperty("InstanceId").GetInt32() == 2 &&
        fresh.RootElement.GetProperty("InstanceId").GetInt32() == 1 &&
        fresh.RootElement.GetProperty("StartTime").GetInt64() == 103 &&
        second.RootElement.GetProperty("StartTime").GetInt64() == 103,
        "an old count or result escaped after a round ended, or another instance or a new round was lost");
}
using (var client = new SpawnRelayClient(new Uri(baseAddress + "/policy")))
{
    const string actor = "测试者@水晶塔";
    client.SetOriginalHelperLoaded(true);
    client.Start(actor);
    Check(client.OriginalHelperLoaded && client.Status != "正在连接" && policyConnections == 0,
        "the original helper was already loaded but the client started a session");
    client.SetOriginalHelperLoaded(false);
    client.Start(actor);
    await Until(() => client.IsConnected);
    long initialConnection = client.ConnectionId;
    Check(policyConnections == 1 && client.TryQuery(["水晶塔"]) && client.TryCount(1, 147, 1, 113, false, 100),
        "helper unload did not allow an independent bucket connection and queued messages");
    await Until(() => Volatile.Read(ref policyFrames) == 1);
    client.SetOriginalHelperLoaded(true);
    client.Start(actor);
    await policyClosed.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Check(!client.IsConnected && policyFrames == 1 && !client.TryQuery(["水晶塔"]) &&
        !client.TryCount(1, 147, 1, 113, false, 100) && !client.TryAttempt(1, 147, 1, false),
        "loading the original helper left a stale queue or accepted a send from an old button");
    client.SetOriginalHelperLoaded(false);
    client.Start(actor);
    using var resumeDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
    while (!client.IsConnected) await Task.Delay(50, resumeDeadline.Token);
    Check(client.ConnectionId != initialConnection, "a reconnect cannot be distinguished from the old connection after zoning");
    Check(policyConnections == 2 && policyFrames == 1, "automatic resume bypassed cooldown or replayed an old increment");
}
await server.StopAsync();
Console.WriteLine($"PASS: {assertions} relay transport checks using loopback only.");
