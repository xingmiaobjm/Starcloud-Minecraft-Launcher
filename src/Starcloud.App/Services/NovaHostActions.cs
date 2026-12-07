using System;
using System.Threading.Tasks;

namespace Starcloud.App.Services;

public class NovaHostActions
{
    public async Task<object?> InvokeAsync(string method, params object?[] args) => await Task.FromResult<object?>(null);
}
