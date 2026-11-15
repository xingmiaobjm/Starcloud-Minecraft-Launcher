using Starcloud.Core.Services;

namespace Starcloud.App.Services.Contracts;

/// <summary>应用生命周期：初始化重试/关闭。页面只依赖此契约，不直接碰 AppServices。</summary>
public interface IAppInitialization
{
    void RetryInitialization();
    Task InitializeAsync();
    Task ShutdownAsync();
}

/// <summary>账户头像读取：UI 不直接依赖 SkinLibraryService/AppServices。</summary>
public interface IAccountAvatarService
{
    Task<byte[]?> ReadHeadAsync(StoredAccount? account);
}

/// <summary>页面只需要的初始化入口：保证服务图已就绪，不暴露具体初始化实现。</summary>
public interface IAppRuntime
{
    Task EnsureInitializedAsync();
}
