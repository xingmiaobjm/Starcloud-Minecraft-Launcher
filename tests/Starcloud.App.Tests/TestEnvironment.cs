using System.Runtime.CompilerServices;
using Starcloud.App.Views.Shared;

namespace Starcloud.App.Tests;

/// <summary>
/// 程序集级测试环境：必须在任何测试（含普通 [Fact]）之前执行。
/// 普通 [Fact] 若先触发 ModTitleHelper/LocalVersionAssets，会经 LauncherPaths.DataDir
/// 把真实 %APPDATA% 固化进静态单例，之后所有依赖 TestRoot 的 UI 测试都会错乱。
/// </summary>
internal static class TestEnvironment
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        var data = Path.Combine(TestAppBuilder.TestRoot, "data");
        Directory.CreateDirectory(data);
        Environment.SetEnvironmentVariable("STARCLOUD_DATA_DIR", data);
        // 测试不触发 MC 百科的标题翻译网络请求（只保留本地缓存查询）。
        ModTitleHelper.NetworkResolveEnabled = false;
    }
}
