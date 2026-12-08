using Starcloud.App.Services.Contracts;
using Starcloud.Stellaria.Kernel.Contracts;
using Starcloud.Core.Services;

namespace Starcloud.App.Services;

/// <summary>把运行状态页的契约接到内核初始化与共享 GameRuntimeMonitor；具体实现只在这里出现。</summary>
internal sealed class AppRunningStatusServices(AppServices services) : IRunningStatusServices
{
    private readonly GameRuntimeMonitor _monitor = GameRuntimeMonitor.Instance;

    public Task EnsureInitializedAsync() => services.Runtime.EnsureInitializedAsync();
    public string DotMinecraft => services.Settings.DotMinecraft;
    public event Action<GameRunInfo?>? Changed
    {
        add => _monitor.Changed += value;
        remove => _monitor.Changed -= value;
    }
    public GameRunInfo? Current => _monitor.Current;
    public IReadOnlyList<GameRunInfo> Instances => _monitor.Instances;
    public GameLaunchContext? LaunchContext => _monitor.LaunchContext;
    public bool SamplingPaused => _monitor.SamplingPaused;
    public bool CollectGpu { get => _monitor.CollectGpu; set => _monitor.CollectGpu = value; }
    public int IntervalMs { get => _monitor.IntervalMs; set => _monitor.IntervalMs = value; }
    public void Configure(Func<string> dotMcProvider) => _monitor.Configure(dotMcProvider);
    public void Start() => _monitor.Start();
    public IReadOnlyList<GameRunSample> Samples(int last) => _monitor.Samples(last);
    public IReadOnlyList<string> TailLog(int count) => _monitor.TailLog(count);
    public bool Select(int pid) => _monitor.Select(pid);
    public void Kill(int pid) => _monitor.Kill(pid);
}

/// <summary>实验室页契约实现：设置读取复用 ISettingsStore，引擎经组合根延迟解析。</summary>
internal sealed class AppLabServices(AppServices services) : ILabServices
{
    public Task<LauncherSettings> ReadSettingsAsync() => services.SettingsStore.ReadAsync();
    public IProjectionEngine Engine => services.Projections;
}

/// <summary>工具箱窗口契约实现：实时设置与设置持久化都转发给组合根。</summary>
internal sealed class AppToolboxWindowServices(AppServices services) : IToolboxWindowServices
{
    public LauncherSettings Settings => services.Settings;
    public Task UpdateAsync(Action<LauncherSettings> update) => services.SettingsStore.UpdateAsync(update);
}
