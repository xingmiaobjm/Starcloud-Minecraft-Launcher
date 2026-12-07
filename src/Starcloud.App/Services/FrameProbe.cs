using System;
using System.Threading.Tasks;

namespace Starcloud.App.Services;

public class FrameProbe
{
    public int CurrentFPS { get; set; }
    
    public async Task StartAsync() => await Task.CompletedTask;
}
