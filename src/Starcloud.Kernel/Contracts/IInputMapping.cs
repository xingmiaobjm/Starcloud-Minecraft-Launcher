// 输入映射契约：FCL 风格的键位布局是数据，谁来提供由插件决定。
//
// 布局本体仍是一段 JSON（归一化坐标 + 动作名），宿主只认这个契约：
//   input.android → 读 <data>/input/layout.json（+ 版本覆盖）
//   input.desktop → 将来可以是纯键盘映射
// 这样"游戏控制映射"就是一个可替换模块，而不是写死在 Activity 里。

namespace Starcloud.Stellaria.Kernel.Contracts;

/// <summary>动作描述（动作名 → GLFW 键或鼠标键；toggle = 按一下保持）。</summary>
public sealed record InputActionDescriptor(string Id, string Kind, int Code, bool Toggle);

public interface IInputMapping
{
    /// <summary>当前插件认识的全部动作（键位编辑器/诊断用）。</summary>
    IReadOnlyList<InputActionDescriptor> Actions { get; }

    /// <summary>读取布局 JSON：版本覆盖 → 全局 → 出厂默认。</summary>
    string GetLayoutJson(string? versionId = null);

    /// <summary>写入布局 JSON（校验失败抛 FormatException）。</summary>
    void SetLayoutJson(string json, string? versionId = null);

    /// <summary>最近一次读取失败的原因（损坏文件回退出厂布局时）。</summary>
    string? LastError { get; }
}
