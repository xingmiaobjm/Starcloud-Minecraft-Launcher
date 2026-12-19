
namespace Starcloud.Bridge;

public static partial class Program
{
    private static async Task<object?> DispatchGameAsync(TextWriter stdout, string method, JsonElement p)
    {
        switch (method)
        {
            case "game.kill":
            {
                var sessionId = p.GetProperty("sessionId").GetInt32();
                if (!Sessions.TryGetValue(sessionId, out var session))
                    return new { ok = false, alreadyExited = true };
                session.Kill(entireTree: true);
                return new { ok = true };
            }

            default:
                throw new Exception($"未知方法：{method}");
        }
    }
}
