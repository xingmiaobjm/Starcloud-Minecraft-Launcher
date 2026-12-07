using System.Threading.Tasks;

namespace Starcloud.App.Services;

public static class NoticeFx
{
    public static async Task ShowAsync(string message) => await Task.CompletedTask;
}
