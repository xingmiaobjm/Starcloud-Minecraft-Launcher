using Starcloud.App.ViewModels;
using Starcloud.Core.Services;

namespace Starcloud.App.Services.Contracts;

/// <summary>
/// 版本详情页用例：实例配置读写、文件校验补全、live 设置与初始化入口。
/// 页面只依赖本契约，不直接持有 AppServices。
/// </summary>
public interface IVersionDetailServices
{
    IVersionManagementService VersionManagement { get; }

    /// <summary>Java 运行时扫描（含该版本官方运行时目录优先级）。</summary>
    IJavaRuntimeService Java { get; }

    /// <summary>实现必须每次读取最新实例（设置更新会替换整个 LauncherSettings 引用）。</summary>
    LauncherSettings Settings { get; }

    /// <summary>等价原 AppServices.InitializeAsync：确保服务图与 UI 状态就绪。</summary>
    Task EnsureInitializedAsync();
}
