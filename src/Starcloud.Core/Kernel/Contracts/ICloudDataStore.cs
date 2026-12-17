// 云数据领域契约：账号云配置、实例云备份等由插件提供实现。
//
// 桌面默认没有实现；同一领域允许多个提供者，在「设置 → 服务与后端」里切换。

namespace Starcloud.Stellaria.Kernel.Contracts;

public interface ICloudDataStore
{
    /// <summary>实现名（设置 / 插件页展示）</summary>
    string DisplayName { get; }

    /// <summary>云数据是否已登录 / 可用</summary>
    bool IsAvailable { get; }
}
