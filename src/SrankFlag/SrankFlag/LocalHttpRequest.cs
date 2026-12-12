using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SrankFlag;

// The local API serves one request per connection. A partial POST must never dispatch a command.
internal static class LocalHttpRequest
{
    private const int MaxBytes = 1024 * 1024;

    internal static async Task<(string? Method, string Path, string Body)> ReadAsync(Stream stream, CancellationToken token)
    {
        var buffer = new byte[8192];
        int used = 0, headerEnd;
        while (true)
        {
            if (used == buffer.Length)
            {
                if (buffer.Length >= MaxBytes) throw new InvalidDataException("请求头过长");
                Array.Resize(ref buffer, buffer.Length * 2);
            }
            int read = await stream.ReadAsync(buffer.AsMemory(used), token).ConfigureAwait(false);
            if (read == 0) return (null, "", "");
            // The terminator can straddle two reads.
            int start = Math.Max(0, used - 3);
            used += read;
            int match = buffer.AsSpan(start, used - start).IndexOf("\r\n\r\n"u8);
            if (match < 0) continue;
            headerEnd = start + match;
            break;
        }

        string[] lines = Encoding.UTF8.GetString(buffer, 0, headerEnd).Split("\r\n");
        string[] request = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (request.Length < 2) throw new InvalidDataException("无效请求行");
        int length = 0;
        foreach (string line in lines)
        {
            if (!line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) continue;
            if (!int.TryParse(line.AsSpan(15).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out length) || length > MaxBytes)
                throw new InvalidDataException("无效请求长度");
        }
        int offset = headerEnd + 4;
        int available = used - offset;
        if (available < length)
        {
            if (offset + length > buffer.Length) Array.Resize(ref buffer, offset + length);
            await stream.ReadExactlyAsync(buffer.AsMemory(used, length - available), token).ConfigureAwait(false);
        }
        return (request[0].ToUpperInvariant(), request[1], Encoding.UTF8.GetString(buffer, offset, length));
    }
}
