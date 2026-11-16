using System.Globalization;

namespace Starcloud.App.Localization;

/// <summary>
/// 轻量本地化入口：目前文案即中文模板；带参数时按格式串填充。
/// （之前直接返回 key 忽略了 args，所有 "已按「{0}」搜索" 之类文案都会原样显示占位符。）
/// </summary>
public static class Loc
{
    public static string T(string key, params object?[] args) =>
        args.Length == 0 ? key : string.Format(CultureInfo.CurrentCulture, key, args);
}
