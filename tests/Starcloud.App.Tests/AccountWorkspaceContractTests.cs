using Avalonia.Headless.XUnit;
using Starcloud.App.Services.Contracts;
using Starcloud.App.ViewModels;
using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.App.Tests;

/// <summary>账户工作区 ViewModel 的契约 seam：不启动 AppServices，也不读写真实账户文件。</summary>
public class AccountWorkspaceContractTests
{
    [AvaloniaFact]
    public async Task 账户列表只依赖契约()
    {
        var account = new StoredAccount
        {
            Uuid = "00000000-0000-0000-0000-000000000002",
            Username = "ContractTester",
            Type = "offline",
            IsDefault = true,
        };
        var model = new StarcloudAccountWorkspaceViewModel(new FakeAccountWorkspace([account]));
        try
        {
            await model.RefreshAsync();

            var row = Assert.Single(model.Rows);
            Assert.Equal("ContractTester", row.Username);
            Assert.Equal("1 个账户", model.AccountCountText);
            Assert.False(model.HasError);
            Assert.False(model.IsStarcloudLoggedIn);
        }
        finally { model.Dispose(); }
    }

    private sealed class FakeAccountWorkspace(IReadOnlyList<StoredAccount> accounts) : IAccountWorkspaceService
    {
        public Task EnsureInitializedAsync() => Task.CompletedTask;
        public IReadOnlyList<StoredAccount> Accounts { get; } = accounts;
        public StoredAccount? Find(string uuid) => Accounts.FirstOrDefault(a => a.Uuid == uuid);
        public AccountSession? GetSession(string uuid) => null;
        public StarcloudSession? CurrentSession => null;
        public event Action? SessionChanged { add { } remove { } }
        public event Action? Changed { add { } remove { } }

        public Task LoginStarcloudAsync(string id, string password, CancellationToken ct) => Task.CompletedTask;
        public Task<DeviceCodeTicket> RequestStarcloudDeviceCodeAsync(string? clientVersion, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<StarcloudSession> PollStarcloudDeviceLoginAsync(DeviceCodeTicket ticket, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> SendStarcloudEmailCodeAsync(string email, CancellationToken ct = default) => throw new NotSupportedException();
        public Task RegisterStarcloudAsync(string id, string password, string email, string code, CancellationToken ct = default) => throw new NotSupportedException();
        public void LogoutStarcloud() { }
        public Task<StoredAccount> AddOfflineAsync(string username) => throw new NotSupportedException();
        public Task<StoredAccount> SaveMicrosoftLoginAsync(MicrosoftAuthService.LoginResult login) => throw new NotSupportedException();
        public Task<StoredAccount> SaveExternalLoginAsync(YggServer server, string alias, YggAuthResult login) => throw new NotSupportedException();
        public Task<bool> SetDefaultAsync(string uuid) => throw new NotSupportedException();
        public Task<bool> RemoveAsync(string uuid) => throw new NotSupportedException();
        public Task<bool> SetSkinAsync(string uuid, string? skinId, string? model) => throw new NotSupportedException();
    }
}
