// .netplug 适配器：把一个解开的程序集插件包接到内核 IPlugin 生命周期上。
//
// 纪律：
//   ① 入口类型必须实现 IPlugin 且有公共无参构造；
//   ② 宿主程序集从默认上下文共享（见 DotnetPluginLoadContext），版本不兼容时抛
//      KernelException 并写明「插件与当前启动器版本不兼容」；
//   ③ 停用=先调插件 ShutdownAsync，再 Unload 上下文（可回收），不残留类型。

using System.Reflection;
using System.Runtime.Loader;
using Starcloud.Core.Services;
using Starcloud.Stellaria.Kernel;

namespace Starcloud.Core.Plugins.Dotnet;

/// <summary>外部 .netplug 程序集插件的内核适配器。</summary>
public sealed class DotnetPluginAdapter : PluginBase
{
    private readonly PluginManifest _manifest;
    private readonly string _directory;
    private DotnetPluginLoadContext? _loadContext;
    private IPlugin? _entry;

    public DotnetPluginAdapter(PluginManifest manifest, string directory)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        _manifest = manifest;
        _directory = directory;
    }

    /// <summary>入口实例（诊断/测试用；未激活时为 null）。</summary>
    public IPlugin? Entry => _entry;

    public override async Task InitializeAsync(IPluginContext context, CancellationToken ct = default)
    {
        await base.InitializeAsync(context, ct).ConfigureAwait(false);

        if (!DotnetPluginPackage.TryOpen(_directory, _manifest, out var package, out var error))
            throw new KernelException(error ?? $"插件包不可用：{_manifest.Id}");

        _loadContext = new DotnetPluginLoadContext(package!.EntryAssemblyPath);
        try
        {
            var assembly = _loadContext.LoadFromAssemblyPath(package.EntryAssemblyPath);
            var type = ResolveEntryType(assembly, package.EntryTypeName);
            if (!typeof(IPlugin).IsAssignableFrom(type))
                throw new KernelException(
                    $"插件入口类型未实现 IPlugin：{package.EntryTypeName}（{_manifest.Id}）");
            if (type.GetConstructor(Type.EmptyTypes) is null)
                throw new KernelException(
                    $"插件入口类型缺少公共无参构造：{package.EntryTypeName}（{_manifest.Id}）");

            _entry = (IPlugin)Activator.CreateInstance(type)!;
        }
        catch (Exception ex) when (ex is not KernelException)
        {
            ReleaseLoadContext();
            throw new KernelException(
                $"插件与当前启动器版本不兼容：{_manifest.Id}（{ex.GetType().Name}: {ex.Message}）", ex);
        }
        catch
        {
            ReleaseLoadContext();
            throw;
        }

        await _entry.InitializeAsync(context, ct).ConfigureAwait(false);
        LauncherLog.Write("plugin", $"程序集插件已加载：{_manifest.Name}（{_manifest.Id}）");
    }

    public override async Task ShutdownAsync(CancellationToken ct = default)
    {
        var entry = _entry;
        _entry = null;
        Exception? failure = null;
        if (entry is not null)
        {
            try
            {
                await entry.ShutdownAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                failure = ex;
                LauncherLog.Write("plugin", $"程序集插件停用出错：{_manifest.Id}（{ex.Message}）");
            }
        }

        ReleaseLoadContext();
        if (failure is not null) throw failure;
    }

    private static Type ResolveEntryType(Assembly assembly, string typeName)
    {
        var type = assembly.GetType(typeName, throwOnError: false);
        if (type is not null) return type;

        // GetType 失败时把反射加载错误拆出来，避免只报「找不到类型」。
        try
        {
            _ = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            var detail = ex.LoaderExceptions
                .Where(e => e is not null)
                .Select(e => e!.Message)
                .Distinct()
                .FirstOrDefault();
            if (detail is not null)
                throw new KernelException($"插件入口程序集加载失败：{detail}", ex);
        }
        throw new KernelException($"插件入口类型不存在：{typeName}");
    }

    private void ReleaseLoadContext()
    {
        var context = _loadContext;
        _loadContext = null;
        if (context is null) return;
        try
        {
            context.Unload();
        }
        catch (Exception ex)
        {
            // 仍有引用时 Unload 会抛 InvalidOperationException；记录后可回收性丢失但不影响停用。
            LauncherLog.Write("plugin", $"程序集插件卸载失败：{_manifest.Id}（{ex.Message}）");
        }
    }
}
