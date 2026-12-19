
namespace Starcloud.Bridge;

public static partial class Program
{
    private static async Task<object?> DispatchShellAsync(TextWriter stdout, string method, JsonElement p)
    {
        switch (method)
        {
            case "shell.openPath":
            {
                // 打开目录 / 在文件夹中显示。Linux 下走 xdg-open，Windows 走 explorer。
                var target = p.GetProperty("path").GetString()!;
                if (string.IsNullOrWhiteSpace(target)) throw new Exception("路径为空");
                var full = Path.GetFullPath(target);
                var dir = Directory.Exists(full) ? full : Path.GetDirectoryName(full);
                if (dir is null || !Directory.Exists(dir))
                    throw new Exception($"路径不存在：${target}");
                OpenFolder(dir);
                return new { ok = true, path = dir };
            }

            default:
                throw new Exception($"未知方法：{method}");
        }
    }
}
