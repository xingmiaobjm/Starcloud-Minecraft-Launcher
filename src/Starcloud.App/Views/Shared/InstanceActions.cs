using System;
using System.Threading.Tasks;
using Avalonia.Controls;

namespace Starcloud.App.Views.Shared;

public static class InstanceActions
{
    public static Task<object?> ShowAsync(Window owner, string action)
    {
        // TODO: 实现实例操作对话框
        return Task.FromResult<object?>(null);
    }
}
