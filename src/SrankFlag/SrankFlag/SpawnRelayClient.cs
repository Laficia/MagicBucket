using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace SrankFlag;

internal sealed class SpawnRelayClient : IDisposable
{
    private sealed class Session(string identity)
    {
        internal readonly string Identity = identity;
        internal readonly CancellationTokenSource Lifetime = new();
        internal bool Finished;
    }

    private sealed class RelayRefusal(string reason) : Exception(reason);
    private sealed class QueuedSend(string payload, RelayScope? scope)
    {
        internal readonly string Payload = payload;
        internal readonly RelayScope? Scope = scope;
    }

    private static readonly Uri Service = new("wss://nuko.me/ws");
    private readonly Uri endpoint;
    private readonly object gate = new();
    private readonly Queue<RelayInbound> incoming = new();
    private readonly HashSet<QueuedSend> pending = [];
    private readonly Dictionary<RelayScope, (long Start, long Last)> ownStarts = [];
    private ChannelWriter<QueuedSend>? outgoing;
    private Session? session;
    private long lastQuery = long.MinValue / 2, lastAttempt = long.MinValue / 2;
    private long nextConnectAt, connectionId;
    private volatile string status = "联机已关闭";
    private bool disposed;
    private bool originalHelperLoaded;

    internal SpawnRelayClient() => endpoint = Service;
    internal SpawnRelayClient(Uri localTestEndpoint) =>
        endpoint = localTestEndpoint.Scheme == "ws" && localTestEndpoint.IsLoopback ? localTestEndpoint :
            throw new ArgumentException("测试仅允许本机回环地址", nameof(localTestEndpoint));

    internal string Status => status;
    // A redraw or a zone transition can span an entire disconnect and reconnect.
    internal long ConnectionId { get { lock (gate) return outgoing != null ? connectionId : 0; } }
    internal bool IsConnected => ConnectionId != 0;
    internal bool OriginalHelperLoaded { get { lock (gate) return originalHelperLoaded; } }

    internal bool SetOriginalHelperLoaded(bool loaded)
    {
        lock (gate)
        {
            if (disposed || originalHelperLoaded == loaded) return false;
            originalHelperLoaded = loaded;
            if (loaded) StopLocked();
            return true;
        }
    }

    internal void Start(string characterAtHomeWorld)
    {
        lock (gate)
        {
            if (disposed || originalHelperLoaded || session?.Identity == characterAtHomeWorld) return;
            StopLocked();
            int separator = characterAtHomeWorld?.IndexOf('@') ?? -1;
            if (separator <= 0 || separator == characterAtHomeWorld!.Length - 1 || characterAtHomeWorld.Length > 100 ||
                separator != characterAtHomeWorld.LastIndexOf('@') || characterAtHomeWorld.Any(char.IsControl))
            { status = "等待有效的角色名和原服务器"; return; }
            var active = session = new(characterAtHomeWorld);
            status = "正在连接";
            _ = Task.Run(() => RunAsync(active));
        }
    }

    internal void Stop() { lock (gate) StopLocked(); }
    private void StopLocked()
    {
        if (session is { } previous)
        {
            if (previous.Finished) previous.Lifetime.Dispose();
            else previous.Lifetime.Cancel();
        }
        session = null;
        ClearConnectionLocked();
        status = "联机已关闭";
    }

    private void ClearConnectionLocked()
    {
        outgoing = null;
        pending.Clear();
        incoming.Clear();
        ownStarts.Clear();
    }

    private bool EnqueueLocked(string payload, RelayScope? scope = null)
    {
        var send = new QueuedSend(payload, scope);
        if (outgoing?.TryWrite(send) != true) return false;
        pending.Add(send);
        return true;
    }

    internal bool TryQuery(string[] serverNames)
    {
        lock (gate)
        {
            long now = Environment.TickCount64;
            if (outgoing == null || now - lastQuery < 30_000 || serverNames.Length is 0 or > 32 ||
                serverNames.Any(name => string.IsNullOrWhiteSpace(name) || name.Length > 32 || name.Any(char.IsControl))) return false;
            if (!EnqueueLocked(SpawnRelayProtocol.GetTrackerList(serverNames))) return false;
            lastQuery = now;
            return true;
        }
    }

    internal bool TryCount(uint world, uint territory, uint instance, uint subject, bool isItem, long observedAt)
    {
        lock (gate)
        {
            var scope = new RelayScope(world, territory, instance);
            if (outgoing == null || !scope.Valid || observedAt is <= 0 or > 253402300799 ||
                !SpawnRelayProtocol.SupportsCounter(territory, subject, isItem)) return false;
            foreach (var (key, own) in ownStarts)
                if (observedAt - own.Last >= SpawnRelayProtocol.IdleSeconds) ownStarts.Remove(key);
            long start = ownStarts.TryGetValue(scope, out var previous) ? previous.Start : observedAt;
            if (!EnqueueLocked(SpawnRelayProtocol.AddData(scope, subject, isItem, start), scope)) return false;
            ownStarts[scope] = (start, observedAt);
            return true;
        }
    }

    internal bool TryAttempt(uint world, uint territory, uint instance, bool failed)
    {
        lock (gate)
        {
            long now = Environment.TickCount64;
            var scope = new RelayScope(world, territory, instance);
            if (outgoing == null || !scope.Valid || !SpawnRelayProtocol.SupportsAttempt(territory) ||
                now - lastAttempt < 30_000 ||
                incoming.Any(update => update.Scope == scope && update.Type is "ggnore" or "Attempt")) return false;
            if (!EnqueueLocked(SpawnRelayProtocol.Attempt(scope, failed), scope)) return false;
            lastAttempt = now;
            return true;
        }
    }

    internal bool TryRead(out RelayInbound update)
    {
        lock (gate) return incoming.TryDequeue(out update!);
    }

    private async Task RunAsync(Session active)
    {
        var token = active.Lifetime.Token;
        int failures = 0;
        try
        {
            using var transport = new HttpMessageInvoker(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
            while (!token.IsCancellationRequested)
            {
                long waitMs;
                lock (gate)
                {
                    if (session != active) return;
                    long now = Environment.TickCount64;
                    waitMs = Math.Max(0, nextConnectAt - now);
                    if (waitMs == 0) nextConnectAt = now + 15_000;
                    else status = $"连接冷却 · {(waitMs + 999) / 1000} 秒";
                }
                if (waitMs > 0)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(waitMs, 86_400_000)), token).ConfigureAwait(false);
                    continue;
                }
                using var socket = new ClientWebSocket();
                socket.Options.CollectHttpResponseDetails = true;
                socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(40);
                var version = typeof(SpawnRelayClient).Assembly.GetName().Version?.ToString() ?? "0.0.0.0";
                socket.Options.SetRequestHeader("User-Agent", $"SrankFlag/{version}");
                socket.Options.SetRequestHeader("client-name", "SrankFlag");
                socket.Options.SetRequestHeader("user-type", "Dalamud");
                socket.Options.SetRequestHeader("plugin-version", version);
                socket.Options.SetRequestHeader("server-version", "v5");
                socket.Options.SetRequestHeader("iscn", "true");
                socket.Options.SetRequestHeader("ranks-spawn-helper-user", BitConverter.ToString(Encoding.UTF8.GetBytes(active.Identity)).Replace('-', ' '));
                long connectedAt = 0;
                try
                {
                    SetStatus(active, "正在连接");
                    using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        deadline.CancelAfter(TimeSpan.FromSeconds(15));
                        await socket.ConnectAsync(endpoint, transport, deadline.Token).ConfigureAwait(false);
                    }
                    connectedAt = Environment.TickCount64;
                    var channel = Channel.CreateBounded<QueuedSend>(new BoundedChannelOptions(24) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
                    lock (gate)
                    {
                        if (session != active) return;
                        connectionId++;
                        outgoing = channel.Writer;
                        status = "已连接";
                    }
                    using var connected = CancellationTokenSource.CreateLinkedTokenSource(token);
                    var receiving = ReceiveAsync(active, socket, connected.Token);
                    var sending = SendAsync(socket, channel.Reader, connected.Token);
                    var finished = await Task.WhenAny(receiving, sending).ConfigureAwait(false);
                    try { await finished.ConfigureAwait(false); }
                    finally
                    {
                        lock (gate) { if (session == active) ClearConnectionLocked(); }
                        channel.Writer.TryComplete();
                        connected.Cancel();
                        socket.Abort();
                        try { await Task.WhenAll(receiving, sending).ConfigureAwait(false); } catch { }
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (RelayRefusal refusal) { SetStatus(active, refusal.Message); return; }
                catch (Exception) when ((int)socket.HttpStatusCode is >= 300 and < 500 and not 408 and not 429)
                { SetStatus(active, $"服务拒绝连接（HTTP {(int)socket.HttpStatusCode}）；已停止重试"); return; }
                catch (Exception ex) when (ex is WebSocketException or IOException or HttpRequestException or OperationCanceledException) { }
                if (token.IsCancellationRequested) break;
                if (connectedAt != 0 && Environment.TickCount64 - connectedAt > 300_000) failures = 0;
                int seconds = Math.Min(900, 60 << Math.Min(failures++, 4)) + Random.Shared.Next(0, 11);
                if (socket.HttpStatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                {
                    if (socket.HttpStatusCode == HttpStatusCode.TooManyRequests) seconds = Math.Max(seconds, 120);
                    if (socket.HttpResponseHeaders?.TryGetValue("Retry-After", out var advice) == true)
                    {
                        string? value = advice.FirstOrDefault();
                        if (int.TryParse(value, out var delay)) seconds = Math.Max(seconds, delay);
                        else if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date))
                            seconds = (int)Math.Max(seconds, Math.Min(int.MaxValue, Math.Ceiling((date - DateTimeOffset.UtcNow).TotalSeconds)));
                    }
                }
                lock (gate)
                    if (session == active) nextConnectAt = Environment.TickCount64 + 1000L * seconds;
                if (seconds >= 86400) { SetStatus(active, "服务要求长时间限流；已停止重试"); return; }
                string cause = socket.HttpStatusCode == HttpStatusCode.TooManyRequests ? "服务限流" : "连接中断";
                SetStatus(active, $"{cause} · {seconds} 秒后重试");
                await Task.Delay(TimeSpan.FromSeconds(seconds), token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { SetStatus(active, "连接发生错误；已停止重试"); }
        finally
        {
            lock (gate)
            {
                if (session == active) ClearConnectionLocked();
                active.Finished = true;
                if (session != active) active.Lifetime.Dispose();
            }
        }
    }

    private async Task SendAsync(ClientWebSocket socket, ChannelReader<QueuedSend> reader, CancellationToken token)
    {
        await foreach (var send in reader.ReadAllAsync(token).ConfigureAwait(false))
        {
            lock (gate) { if (!pending.Remove(send)) continue; }
            await socket.SendAsync(Encoding.UTF8.GetBytes(send.Payload).AsMemory(), WebSocketMessageType.Text, true, token).ConfigureAwait(false);
            await Task.Delay(1000, token).ConfigureAwait(false);
        }
    }

    private async Task ReceiveAsync(Session active, ClientWebSocket socket, CancellationToken token)
    {
        byte[] buffer = new byte[8192];
        using var frame = new MemoryStream();
        (RelayScope Scope, bool Failed, string Type, long At)? lastResult = null;
        while (!token.IsCancellationRequested)
        {
            var part = await socket.ReceiveAsync(buffer.AsMemory(), token).ConfigureAwait(false);
            if (part.MessageType == WebSocketMessageType.Close)
            {
                if (socket.CloseStatus is WebSocketCloseStatus.PolicyViolation or WebSocketCloseStatus.ProtocolError or
                    WebSocketCloseStatus.InvalidMessageType or WebSocketCloseStatus.InvalidPayloadData or WebSocketCloseStatus.MandatoryExtension
                    || (int?)socket.CloseStatus >= 4000)
                    throw new RelayRefusal($"服务拒绝协议（{(int?)socket.CloseStatus}）；已停止重试");
                return;
            }
            if (frame.Length + part.Count > SpawnRelayProtocol.MaxMessageBytes) throw new RelayRefusal("服务消息过大；已断开");
            frame.Write(buffer, 0, part.Count);
            if (!part.EndOfMessage) continue;
            bool parsed = SpawnRelayProtocol.TryRead(frame.GetBuffer().AsMemory(0, (int)frame.Length), out var message);
            frame.SetLength(0);
            if (!parsed) continue;
            lock (gate)
            {
                if (session != active || outgoing == null) return;
                // Invalidate only sends already queued for this world, map and instance.
                // A later event in the same place has its own queue entry.
                if (message.Type is "ggnore" or "Attempt")
                {
                    // The short and detailed forms may arrive separately for the same result.
                    long now = Environment.TickCount64;
                    if (lastResult is { } previous && previous.Scope == message.Scope &&
                        previous.Type != message.Type && previous.Failed == message.Failed && now - previous.At < 5_000)
                    {
                        lastResult = null;
                        continue;
                    }
                    lastResult = (message.Scope, message.Failed, message.Type, now);
                    pending.RemoveWhere(send => send.Scope == message.Scope);
                    ownStarts.Remove(message.Scope);
                }
                if (incoming.Count >= 128) incoming.Dequeue();
                incoming.Enqueue(message);
            }
            if (message.Type == "Error") throw new RelayRefusal("服务返回错误；已停止重试");
        }
    }

    private void SetStatus(Session active, string text)
    {
        lock (gate) { if (session == active) status = text; }
    }

    public void Dispose() { lock (gate) { disposed = true; StopLocked(); } }
}
