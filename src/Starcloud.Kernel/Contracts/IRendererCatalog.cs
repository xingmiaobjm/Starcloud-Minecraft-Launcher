// 渲染器目录契约：UI / 诊断页用它列出"有哪些渲染器、当前能不能用、为什么不能用"。
//
// 内核只认契约，不认具体渲染器；具体渲染器由插件提供（安卓端是数据化插件包）。
// 桌面端将来接入同一契约时，页面代码不用改。

namespace Starcloud.Stellaria.Kernel.Contracts;

/// <summary>一个渲染器的对外描述（UI 展示用）。</summary>
/// <param name="Id">渲染器 id</param>
/// <param name="Name">显示名</param>
/// <param name="Summary">一句话说明</param>
/// <param name="Component">需要的运行时组件（空 = 随包或不需要）</param>
/// <param name="RequiresVulkan">是否需要原生 Vulkan</param>
/// <param name="MinVersion">适用版本下限（空 = 不限）</param>
/// <param name="MaxVersion">适用版本上限（空 = 不限）</param>
public sealed record RendererDescriptorInfo(
    string Id,
    string Name,
    string Summary,
    string Component,
    bool RequiresVulkan,
    string? MinVersion,
    string? MaxVersion);

/// <summary>渲染器目录。</summary>
public interface IRendererCatalog
{
    /// <summary>全部渲染器。</summary>
    IReadOnlyList<RendererDescriptorInfo> Renderers { get; }

    /// <summary>当前选中的渲染器 id（版本级覆盖优先，其次全局偏好）。</summary>
    string? CurrentRendererId { get; }

    /// <summary>按 id 取渲染器；不存在返回 null。</summary>
    RendererDescriptorInfo? Find(string? id);
}
