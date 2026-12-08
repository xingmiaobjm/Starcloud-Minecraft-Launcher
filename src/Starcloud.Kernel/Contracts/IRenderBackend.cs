// 渲染器/转译器契约：ZL2 的 Renderers / FCL 的 RendererPlugin 都能映射成它。
//
// 内核只认"这个后端要什么组件、设什么环境变量、加什么 JVM 参数、支持哪些版本"；
// 具体实现是数据/插件，换 MG、Zink、GL4ES、ANGLE 不用改启动链。

namespace Starcloud.Stellaria.Kernel.Contracts;

/// <summary>渲染后端需要的运行时上下文（组件目录、APK native 目录、Mesa EGL 路径）。</summary>
public sealed record RenderContext(
    string ComponentsRoot,
    string? NativeLibDir = null,
    string? MesaEglPath = null,
    Func<string, bool>? Exists = null,
    string? RenderNativesDir = null);

public interface IRenderBackend
{
    string Id { get; }
    string Name { get; }

    /// <summary>需要部署的运行组件名（mesa-zink / gl4es / mobileglues…）；空 = 不需要。</summary>
    string ComponentName { get; }

    /// <summary>-Dorg.lwjgl.opengl.libname 的值；空 = 不设置（由桥的 glfwGetProcAddress 提供）。</summary>
    string OpenGlLibraryName { get; }

    bool RequiresVulkan { get; }

    /// <summary>版本/加载器适用性（版本区间在插件里声明）。</summary>
    bool Supports(string versionId);

    IReadOnlyList<string> BuildJvmArguments(RenderContext context);

    IReadOnlyDictionary<string, string> BuildEnvironment(RenderContext context);
}
