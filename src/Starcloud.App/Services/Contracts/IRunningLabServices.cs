using Starcloud.Stellaria.Kernel.Contracts;
using Starcloud.Core.Services;

namespace Starcloud.App.Services.Contracts;

/// <summary>
/// 运行状态页用例：内核初始化 + 共享游戏会话观测。
/// 会话观测包装 Core 的 GameRuntimeMonitor 单例（Bridge/Nova 启动路径共用同一实例），
/// 页面只依赖本契约，不持有 AppServices；测试注入自用 fake，不碰真实进程。
/// </summary>
public interface IRunningStatusServices
{
    Task EnsureInitializedAsync();

    /// <summary>实时游戏目录；会话发现与实例注册扫描都以此为根。</summary>
    string DotMinecraft { get; }

    /// <summary>当前展示的这局快照变化（后台线程触发；null = 已无游戏在跑）。</summary>
    event Action<GameRunInfo?>? Changed;

    /// <summary>当前展示的这局快照（没有游戏在跑时为 null）。</summary>
    GameRunInfo? Current { get; }

    /// <summary>正在跑的全部实例（按启动时刻升序；下拉切换用）。</summary>
    IReadOnlyList<GameRunInfo> Instances { get; }

    /// <summary>选中实例生效的启动上下文；缺失（跨启动器重启且无落盘）时为 null。</summary>
    GameLaunchContext? LaunchContext { get; }

    /// <summary>选中实例的连续采样失败暂停。</summary>
    bool SamplingPaused { get; }

    /// <summary>是否采集 GPU 占用（默认开；关掉可省 PDH 开销）。</summary>
    bool CollectGpu { get; set; }

    /// <summary>采样间隔（毫秒）。</summary>
    int IntervalMs { get; set; }

    /// <summary>注入游戏目录来源（页面装载时调用一次；回调会反复读取）。</summary>
    void Configure(Func<string> dotMcProvider);

    /// <summary>开始心跳（幂等）。</summary>
    void Start();

    /// <summary>选中实例最近若干个采样点（sparkline 用）。</summary>
    IReadOnlyList<GameRunSample> Samples(int last);

    /// <summary>选中实例的日志尾若干行。</summary>
    IReadOnlyList<string> TailLog(int count);

    /// <summary>切换要展示的实例；pid 不存在返回 false。</summary>
    bool Select(int pid);

    /// <summary>结束指定实例的游戏进程。</summary>
    void Kill(int pid);
}

/// <summary>
/// 实验室页用例：设置读取与投影引擎。引擎由组合根按需解析，
/// 页面不在构造期触碰内核；本机文件操作仍由页面经 Core 类型完成。
/// </summary>
public interface ILabServices
{
    Task<LauncherSettings> ReadSettingsAsync();

    /// <summary>投影引擎（导出体素等）；由组合根延迟解析。</summary>
    IProjectionEngine Engine { get; }
}

/// <summary>工具箱独立窗口用例：读取实时设置与持久化窗口位置；窗口不持有 AppServices。</summary>
public interface IToolboxWindowServices
{
    /// <summary>与组合根共享的实时设置对象。</summary>
    LauncherSettings Settings { get; }

    Task UpdateAsync(Action<LauncherSettings> update);
}
