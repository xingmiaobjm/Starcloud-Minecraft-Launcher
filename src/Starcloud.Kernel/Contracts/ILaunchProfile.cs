// 启动档案契约：把 ZL2 / FCL 的“启动语义预设”映射成插件（GC/内存/渲染偏好）。
//
// 内核只认调整结果；具体参数由插件声明。默认 core.starcloud 为空（保持现有行为）。

namespace Starcloud.Stellaria.Kernel.Contracts;

public sealed record LaunchProfileContext(
    string VersionId,
    int JavaMajor,
    int DeviceMemoryMb);

public sealed record LaunchProfileAdjustments(
    IReadOnlyList<string> ExtraJvmArgs,
    int? SuggestedMaxHeapMb = null,
    string? PreferredRendererId = null);

public interface ILaunchProfile
{
    string Id { get; }
    string Name { get; }

    LaunchProfileAdjustments Adjust(LaunchProfileContext context);
}
