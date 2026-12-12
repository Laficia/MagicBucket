using System.Text;
using SrankFlag;

int checks = 0;
const string body = """{"world":"太阳海岸","map":"中萨纳兰"}""";
string post = $"POST /flag HTTP/1.1\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\n\r\n{body}";
foreach (int size in new[] { 1, 2, 3, 4, 11, 8192 })
{
    var parsed = await Parse(post, size);
    Check(parsed == ("POST", "/flag", body), $"Split UTF-8 POST, block size {size}");
}
Check(await Parse("GET /maps?q=abc HTTP/1.1\r\nHost: localhost\r\n\r\n") == ("GET", "/maps?q=abc", ""), "GET query");
Check(await Parse(post + "extra") == ("POST", "/flag", body), "Observe body boundary");
Check(await Parse("POST /flag HTTP/1.1\r\nContent-Length: 9000\r\n\r\n" + new string('a', 9000))
    == ("POST", "/flag", new string('a', 9000)), "Body spans buffers");
Check((await Parse("GET /ping HTTP/1.1\r\nHost: " + new string('a', 9000) + "\r\n\r\n")).Path == "/ping", "Header spans buffers");
Check((await Parse("POST /flag HTTP/1.1\r\n")).Method == null, "Incomplete header is ignored");
await Expect<EndOfStreamException>(post[..^1]);
await Expect<InvalidDataException>("POST /flag HTTP/1.1\r\nContent-Length: -1\r\n\r\n");
await Expect<InvalidDataException>("POST /flag HTTP/1.1\r\nContent-Length: 2147483647\r\n\r\n");
await Expect<OperationCanceledException>(post, new CancellationToken(true));
Console.WriteLine($"PASS: {checks} in-memory local API checks.");

void Check(bool ok, string reason)
{
    if (!ok) throw new InvalidOperationException(reason);
    checks++;
}

static async Task<(string? Method, string Path, string Body)> Parse(string request, int block = 8192, CancellationToken token = default)
{
    using var stream = new ChunkedStream(Encoding.UTF8.GetBytes(request), block);
    return await LocalHttpRequest.ReadAsync(stream, token);
}

async Task Expect<T>(string request, CancellationToken token = default) where T : Exception
{
    try { await Parse(request, token: token); }
    catch (T) { checks++; return; }
    throw new InvalidOperationException("Expected " + typeof(T).Name);
}

sealed class ChunkedStream(byte[] data, int block) : MemoryStream(data)
{
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) =>
        base.ReadAsync(buffer[..Math.Min(block, buffer.Length)], token);
}
