using Avalonia.Media.Imaging;

namespace Starcloud.App.ViewModels;

public sealed record LocalVersionItem(string Id, string RootDirectory, string Loader, string VersionType,
    string? BaseVersion, string? Category, bool Isolated, long SizeBytes, DateTime? LastPlayedAt,
    bool Pinned, bool Favorite, Bitmap? Icon, string? MetadataError, bool Hidden = false)
{
    public string VersionDirectory => Path.Combine(RootDirectory, "versions", Id);
    public string KindText => MetadataError is not null ? "元数据损坏" : Loader switch
    {
        "forge" => "Forge", "neoforge" => "NeoForge", "fabric" => "Fabric", "quilt" => "Quilt",
        "legacyfabric" => "Legacy Fabric", "ornithe" => "Ornithe", "babric" => "Babric",
        "liteloader" => "LiteLoader", "optifine" => "OptiFine", "cleanroom" => "Cleanroom", "rift" => "Rift",
        _ => VersionType switch { "snapshot" => "快照版", "old_beta" => "远古 Beta", "old_alpha" => "远古 Alpha", _ => "正式版" },
    };
    public string SizeText => SizeBytes > 0 ? $"{SizeBytes / 1024d / 1024d:0.0} MB" : "未找到客户端";
    public string LastPlayedText => FormatLastPlayed(LastPlayedAt, DateTime.Now);

    // Match WinUI VersionRowHelpers: compare local calendar dates, not elapsed 24-hour periods.
    internal static string FormatLastPlayed(DateTime? time, DateTime now)
    {
        if (time is not { } last) return "从未启动";
        var days = (now.Date - last.Date).Days;
        return days switch
        {
            <= 0 => $"今天 {last:HH:mm}",
            1 => $"昨天 {last:HH:mm}",
            < 30 => $"{days} 天前",
            < 365 => $"{days / 30} 个月前",
            _ => $"{last:yyyy-MM-dd}",
        };
    }
    public long PlaySeconds { get; init; }
    public string PlayTimeText => PlaySeconds switch
    {
        >= 3600 => $"{PlaySeconds / 3600.0:F1} 小时",
        >= 60 => $"{PlaySeconds / 60} 分钟",
        > 0 => $"{PlaySeconds} 秒",
        _ => "暂无游玩记录",
    };
    public string SearchKey => $"{Id} {Category} {KindText} {BaseVersion}";
    public bool HasIcon => Icon is not null;
    public bool HasCategory => !string.IsNullOrWhiteSpace(Category);
    public string PinLabel => Pinned ? "取消置顶" : "置顶";
    public string FavoriteLabel => Favorite ? "取消收藏" : "收藏";
    public string HideLabel => Hidden ? "取消隐藏" : "隐藏此版本";
}
