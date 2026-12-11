// 皮肤库的手动排序（界面上的长按拖拽）落盘行为。
//
// 钉住三件事：新导入的排最前；拖拽后的顺序重启仍然有效；
// 被界面隐藏的条目（默认皮肤载体）不会因为重排而被挤到别处或丢失。

using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.Core.Tests;

[Collection("进程内单例")]
public class SkinLibraryOrderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(),
        "starcloud-skin-order-" + Guid.NewGuid().ToString("N")[..8]);

    private readonly SkinLibraryService _library;

    public SkinLibraryOrderTests()
    {
        Directory.CreateDirectory(_dir);
        _library = new SkinLibraryService(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* 占用忽略 */ }
    }

    [Fact]
    public void 新导入的排在最前()
    {
        Import("第一张");
        Import("第二张");
        Import("第三张");

        Assert.Equal(["第三张", "第二张", "第一张"], _library.List().Select(e => e.Name));
    }

    [Fact]
    public void 拖拽后的顺序落盘且重启仍在()
    {
        Import("A");
        Import("B");
        Import("C");   // 列表顺序：C B A

        var a = _library.List().Single(e => e.Name == "A");
        Assert.True(_library.Move(a.Id, 0));

        Assert.Equal(["A", "C", "B"], _library.List().Select(e => e.Name));

        // 换一个服务实例重新读索引（模拟重启）
        var reopened = new SkinLibraryService(_dir);
        Assert.Equal(["A", "C", "B"], reopened.List().Select(e => e.Name));
    }

    [Fact]
    public void 重排只动可见条目_隐藏条目保持原槽位()
    {
        Import("A");
        Import("B");
        // 模拟默认皮肤载体：来源标成预设，界面据此把它从「我的皮肤」排除
        var (preset, presetError) = _library.ImportBytes(SkinPng(), "Alex", SkinPresetMigration.PresetSource);
        Assert.Null(presetError);

        bool Visible(SkinEntry e) => e.Source != "preset";
        var visible = _library.List().Where(Visible).Select(e => e.Name).ToList();
        Assert.Equal(["B", "A"], visible);   // 预设条目已被排除在可见列表外

        var a = _library.List().Single(e => e.Name == "A");
        Assert.True(_library.Move(a.Id, 0, Visible));

        Assert.Equal(["A", "B"], _library.List().Where(Visible).Select(e => e.Name));
        // 预设条目还在，只是按槽位留在索引里（不参与可见序号但不会丢）
        Assert.Contains(_library.List(), e => e.Name == "Alex");
    }

    private SkinEntry Import(string name)
    {
        var (entry, error) = _library.ImportBytes(SkinPng(), name);
        Assert.Null(error);
        return entry!;
    }

    /// <summary>找一张现成的合法皮肤 PNG 当素材</summary>
    private static byte[] SkinPng()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName,
                "src", "Starcloud.App", "Assets", "steve.png");
            if (File.Exists(candidate)) return File.ReadAllBytes(candidate);
            dir = dir.Parent;
        }
        throw new FileNotFoundException("找不到测试用皮肤 steve.png");
    }
}
