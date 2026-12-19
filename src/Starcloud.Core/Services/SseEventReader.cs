using System.Text;

namespace Starcloud.Core.Services;

/// <summary>text/event-stream 的最小解析：按 event/data 行回调，忽略 ready 与空载荷。</summary>
internal static class SseEventReader
{
    public static async Task ReadAsync(HttpResponseMessage resp,
        Func<string, string, Task> onEvent, CancellationToken ct)
    {
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string? eventName = null;
        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line is null) return;
            if (line.Length == 0)
            {
                eventName = null;
                continue;
            }
            if (line.StartsWith("event:", StringComparison.Ordinal))
            {
                eventName = line[6..].Trim();
            }
            else if (line.StartsWith("data:", StringComparison.Ordinal) &&
                     eventName is { Length: > 0 } name && name != "ready")
            {
                var payload = line[5..].Trim();
                if (payload.Length == 0) continue;
                await onEvent(name, payload);
            }
        }
    }
}
