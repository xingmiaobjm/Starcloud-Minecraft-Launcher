
namespace Starcloud.Bridge;

public static partial class Program
{
    private static async Task<object?> DispatchAppAsync(TextWriter stdout, string method, JsonElement p)
    {
        switch (method)
        {
            case "app.paths":
                return new
                {
                    dataDir = LauncherPaths.DataDir,
                    logDir = LauncherPaths.LogsDir,
                    logFile = LauncherLog.CurrentFile,
                };
            default:
                throw new Exception($"未知方法：{method}");
        }
    }
}
