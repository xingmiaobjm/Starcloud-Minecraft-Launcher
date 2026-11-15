namespace Starcloud.App.Services;

/// <summary>
/// 界面动画速度：把设置里的倍率换算成动画时长。
/// 倍率 1 = 默认速度，5 = 时长 ×5（更慢）。
/// <para>速度由 <see cref="Configure"/> 在设置加载/保存时写入，动画调用点只读缓存值，
/// 避免每帧去碰设置对象。</para>
/// </summary>
internal static class UiMotion
{
    public const int MinSpeed = 1;
    public const int MaxSpeed = 5;

    private static int _speed = MinSpeed;

    public static int Speed => System.Threading.Volatile.Read(ref _speed);

    public static void Configure(int speed)
        => System.Threading.Volatile.Write(ref _speed, Math.Clamp(speed, MinSpeed, MaxSpeed));

    /// <summary>按设置倍率拉长动画时长。</summary>
    public static TimeSpan Scale(TimeSpan duration) => TimeSpan.FromTicks(duration.Ticks * Speed);
}
