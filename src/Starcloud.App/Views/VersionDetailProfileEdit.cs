using System.Text.RegularExpressions;
using Starcloud.Core.Services;

namespace Starcloud.App.Views;

/// <summary>A validated edit of the fields owned by the detail page. Runtime statistics and flags stay intact.</summary>
public sealed record VersionDetailProfileEdit
{
    public string? Category { get; init; }
    public string? Note { get; init; }
    public string? Isolation { get; init; }
    public string? GameDirectory { get; init; }
    public string MemoryMode { get; init; } = "global";
    public double MinimumMemory { get; init; }
    public double MaximumMemory { get; init; }
    public string JavaMode { get; init; } = "global";
    public string? JavaPath { get; init; }
    public string WindowMode { get; init; } = "global";
    public double Width { get; init; }
    public double Height { get; init; }
    public bool? Fullscreen { get; init; }
    public string? Language { get; init; }
    public string? Server { get; init; }
    public string? EnvironmentVariables { get; init; }
    public string? PreCommand { get; init; }
    public string? PostCommand { get; init; }
    public string? JvmArguments { get; init; }
    public string? GameArguments { get; init; }

    public static int ModeIndex(string? mode, bool legacyOverride = false) =>
        (mode ?? (legacyOverride ? "manual" : "global")) switch { "auto" => 1, "manual" => 2, _ => 0 };
    public static string Mode(int index) => index switch { 1 => "auto", 2 => "manual", _ => "global" };
    public static string? Optional(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    public static List<string> Lines(string? text) => (text ?? "").Split(['\r', '\n'],
        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private static int Integer(double value, int minimum, int maximum, string label)
    {
        if (!double.IsFinite(value) || value != Math.Truncate(value) || value < minimum || value > maximum)
            throw new InvalidOperationException($"{label}必须是 {minimum}–{maximum} 之间的整数。");
        return (int)value;
    }

    /// <summary>Validate everything before changing any property, so a rejected edit cannot partially persist.</summary>
    public void ApplyTo(VersionProfile profile)
    {
        if (Isolation is not (null or "shared" or "isolated")) throw new InvalidOperationException("无效的隔离模式。");
        foreach (var mode in new[] { MemoryMode, JavaMode, WindowMode })
            if (mode is not ("global" or "auto" or "manual")) throw new InvalidOperationException("无效的配置档位。");
        int? min = null, max = null, width = null, height = null;
        if (MemoryMode == "manual")
        {
            min = Integer(MinimumMemory, 0, 1048576, "最小内存");
            max = Integer(MaximumMemory, 1, 1048576, "最大内存");
            if (min > max) throw new InvalidOperationException("最大内存不能小于最小内存。");
        }
        var java = Optional(JavaPath);
        if (WindowMode == "manual")
        {
            width = Integer(Width, 200, 32767, "窗口宽度");
            height = Integer(Height, 200, 32767, "窗口高度");
        }
        var gameDirectory = Optional(GameDirectory);
        if (gameDirectory is not null)
        {
            if (gameDirectory.Length > 400) throw new InvalidOperationException("游戏目录路径过长（最多 400 个字符）。");
            if (gameDirectory is "." or "..") throw new InvalidOperationException("游戏目录不能是 . 或 ..。");
            if (gameDirectory.IndexOfAny(Path.GetInvalidPathChars()) >= 0 ||
                gameDirectory.IndexOfAny(['<', '>', '"', '|', '?', '*']) >= 0)
                throw new InvalidOperationException("游戏目录包含非法字符。");
        }
        var server = Optional(Server);
        if (server is not null)
        {
            var match = Regex.Match(server, @"^[^\s:/\\]+(?::([0-9]{1,5}))?$", RegexOptions.CultureInvariant);
            if (!match.Success || (match.Groups[1].Success &&
                (!int.TryParse(match.Groups[1].Value, out var port) || port is < 1 or > 65535)))
                throw new InvalidOperationException("服务器地址应为 host 或 host:port，端口范围 1–65535。");
        }
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in (EnvironmentVariables ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var separator = line.IndexOf('=');
            var key = separator < 0 ? "" : line[..separator].Trim();
            if (!Regex.IsMatch(key, @"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant))
                throw new InvalidOperationException("环境变量每行使用 NAME=value，名称仅包含字母、数字和下划线，且不能以数字开头。");
            if (!env.TryAdd(key, line[(separator + 1)..]))
                throw new InvalidOperationException($"环境变量名称重复：{key}。");
        }
        profile.Category = Optional(Category);
        profile.Note = string.IsNullOrWhiteSpace(Note) ? null : Note;
        profile.Isolation = Isolation;
        profile.GameDirectory = gameDirectory;
        profile.MemoryMode = MemoryMode; profile.MemoryMinMb = min; profile.MemoryMaxMb = max;
        profile.JavaMode = JavaMode; profile.JavaPath = JavaMode == "manual" ? java : null;
        profile.WindowMode = WindowMode; profile.WindowWidth = width; profile.WindowHeight = height;
        profile.Fullscreen = WindowMode == "manual" ? Fullscreen : null;
        profile.LanguageOverride = Optional(Language); profile.ServerAddress = server; profile.EnvVars = env;
        profile.PreLaunchCommand = Optional(PreCommand); profile.PostLaunchCommand = Optional(PostCommand);
        profile.ExtraJvmArgs = Lines(JvmArguments); profile.ExtraGameArgs = Lines(GameArguments);
    }
}
