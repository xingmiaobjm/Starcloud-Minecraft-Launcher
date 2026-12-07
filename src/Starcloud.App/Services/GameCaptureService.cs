using System.Threading.Tasks;

namespace Starcloud.App.Services;

public class GameCaptureService
{
    public async Task<byte[]?> CaptureAsync() => await Task.FromResult<byte[]?>(null);
}
