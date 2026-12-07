using System.Threading.Tasks;

namespace Starcloud.App.Services;

public class PluginHostActions
{
    public async Task<object?> InvokeAsync(string method, params object?[] args) => await Task.FromResult<object?>(null);
}
