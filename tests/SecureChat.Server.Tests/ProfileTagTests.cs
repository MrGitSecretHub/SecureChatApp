using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using SecureChat.Core.Contracts;
using SecureChat.Server.Controllers;
using SecureChat.Server.Data;
using SecureChat.Server.Hubs;

namespace SecureChat.Server.Tests;

/// <summary>
/// Публичные теги профиля (@username для упоминаний и поиска):
/// уникальность, смена тега и сохранение неизменного логина аккаунта.
/// </summary>
public sealed class ProfileTagTests : IAsyncLifetime
{
    private readonly string _directory = Path.Combine(
        AppContext.BaseDirectory,
        "profile-tag-tests-" + Guid.NewGuid().ToString("N"));

    private ChatRepository _repository = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_directory);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Chat"] = $"Data Source={Path.Combine(_directory, "test.db")}"
            })
            .Build();

        _repository = new ChatRepository(
            configuration,
            new TestHostEnvironment { ContentRootPath = _directory },
            NullLogger<ChatRepository>.Instance);
        await _repository.InitializeAsync();
    }

    public Task DisposeAsync()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch
        {
            // Каталог может быть занят SQLite — ОС почистит позже.
        }

        return Task.CompletedTask;
    }

    [Fact]
    public async Task CreateUser_InitializesPublicTagFromLogin()
    {
        var user = await CreateUserAsync("alice");

        Assert.Equal("alice", user.Tag);

        var found = await _repository.GetUserByUsernameAsync("@alice");
        Assert.NotNull(found);
        Assert.Equal(user.Id, found!.Id);
        Assert.Equal("alice", found.Tag);
    }

    [Fact]
    public async Task UpdateProfile_ChangesTagAndNickname_AndResolvesByTag()
    {
        var alice = await CreateUserAsync("alice");

        await _repository.UpdateProfileAsync(
            alice.Id,
            "Алиса",
            string.Empty,
            string.Empty,
            "Онлайн",
            tag: "alice_new");

        var updated = await _repository.GetUserByIdAsync(alice.Id);
        Assert.NotNull(updated);
        Assert.Equal("alice_new", updated!.Tag);
        Assert.Equal("Алиса", updated.Nickname);
        Assert.Equal("alice", updated.Username);

        var byTag = await _repository.GetUserByUsernameAsync("@ALICE_NEW");
        Assert.NotNull(byTag);
        Assert.Equal(alice.Id, byTag!.Id);

        // Логин остаётся ключом аккаунта и тоже продолжает находить профиль.
        var byLogin = await _repository.GetUserByUsernameAsync("alice");
        Assert.NotNull(byLogin);
        Assert.Equal(alice.Id, byLogin!.Id);
    }

    [Fact]
    public async Task TagAvailability_IsCaseInsensitiveAndCrossChecksLogins()
    {
        var alice = await CreateUserAsync("alice");
        var bob = await CreateUserAsync("bob");

        await _repository.UpdateProfileAsync(
            alice.Id, "Алиса", string.Empty, string.Empty, "Онлайн", tag: "AliceTag");

        Assert.False(await _repository.IsUsernameOrTagAvailableAsync("alicetag", bob.Id));
        Assert.False(await _repository.IsUsernameOrTagAvailableAsync("ALICE", bob.Id));
        Assert.True(await _repository.IsUsernameOrTagAvailableAsync("alicetag", alice.Id));
        Assert.True(await _repository.IsUsernameOrTagAvailableAsync("bob_new", alice.Id));
    }

    [Fact]
    public async Task UsersController_UpdatesTag_AndRejectsInvalidOrTakenTag()
    {
        var alice = await CreateUserAsync("alice");
        var bob = await CreateUserAsync("bob");
        var controller = NewController(alice.Id);

        var ok = await controller.UpdateProfile(
            new UpdateProfileRequest
            {
                Nickname = "Алиса",
                Tag = "@alice_public"
            },
            CancellationToken.None);
        var result = Assert.IsType<OkObjectResult>(ok);
        var profile = Assert.IsType<UserProfileDto>(result.Value);
        Assert.Equal("alice_public", profile.Tag);
        Assert.Equal("alice", profile.Username);

        var invalid = await controller.UpdateProfile(
            new UpdateProfileRequest { Nickname = "Алиса", Tag = "all" },
            CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(invalid);

        var taken = await controller.UpdateProfile(
            new UpdateProfileRequest { Nickname = "Алиса", Tag = "bob" },
            CancellationToken.None);
        Assert.IsType<ConflictObjectResult>(taken);
    }

    [Fact]
    public async Task UsersController_BroadcastsProfileUpdated_OnlyWhenPublicProfileChanges()
    {
        var alice = await CreateUserAsync("alice");
        var hub = new FakeHubContext();
        var controller = NewController(alice.Id, hub);
        var request = new UpdateProfileRequest { Nickname = "Алиса", Tag = "alice_live" };

        var ok = await controller.UpdateProfile(request, CancellationToken.None);
        Assert.IsType<OkObjectResult>(ok);

        var call = Assert.Single(hub.Proxy.Calls);
        Assert.Equal("ProfileUpdated", call.Method);
        var payload = Assert.IsType<UserProfileDto>(Assert.Single(call.Args));
        Assert.Equal("alice", payload.Username);
        Assert.Equal("alice_live", payload.Tag);
        Assert.Equal("Алиса", payload.Nickname);
        // Аватар не менялся — тяжёлый base64 в событие не попадает.
        Assert.Null(payload.AvatarBase64);

        // Повторное сохранение без изменений не создаёт лишнюю рассылку.
        var repeated = await controller.UpdateProfile(request, CancellationToken.None);
        Assert.IsType<OkObjectResult>(repeated);
        Assert.Single(hub.Proxy.Calls);
    }

    [Fact]
    public async Task AvatarHistory_EntriesHaveIds_AndOnlyOldOnesCanBeDeleted()
    {
        var alice = await CreateUserAsync("alice");
        await _repository.UpdateProfileAsync(
            alice.Id, "Алиса", string.Empty, "avatar-old", "Онлайн");
        await _repository.UpdateProfileAsync(
            alice.Id, "Алиса", string.Empty, "avatar-new", "Онлайн");

        var entries = await _repository.GetAvatarHistoryEntriesAsync(alice.Id);
        Assert.Equal(2, entries.Count);
        Assert.All(entries, entry =>
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Id));
            Assert.True(entry.CreatedAtUnixMs > 0);
        });

        var current = entries.Single(entry => entry.Base64 == "avatar-new");
        Assert.False(await _repository.DeleteAvatarHistoryEntryAsync(alice.Id, current.Id));

        var old = entries.Single(entry => entry.Base64 == "avatar-old");
        Assert.True(await _repository.DeleteAvatarHistoryEntryAsync(alice.Id, old.Id));

        var remaining = await _repository.GetAvatarHistoryEntriesAsync(alice.Id);
        var only = Assert.Single(remaining);
        Assert.Equal("avatar-new", only.Base64);
    }

    [Fact]
    public async Task UsersController_DeletesOwnHistoryEntry_ButRejectsCurrentAndForeign()
    {
        var alice = await CreateUserAsync("alice");
        var bob = await CreateUserAsync("bob");
        await _repository.UpdateProfileAsync(
            alice.Id, "Алиса", string.Empty, "avatar-old", "Онлайн");
        await _repository.UpdateProfileAsync(
            alice.Id, "Алиса", string.Empty, "avatar-new", "Онлайн");

        var entries = await _repository.GetAvatarHistoryEntriesAsync(alice.Id);
        var old = entries.Single(entry => entry.Base64 == "avatar-old");
        var current = entries.Single(entry => entry.Base64 == "avatar-new");

        var bobController = NewController(bob.Id);
        Assert.IsType<NotFoundObjectResult>(
            await bobController.DeleteAvatarHistoryEntry(old.Id, CancellationToken.None));

        var aliceController = NewController(alice.Id);
        Assert.IsType<NotFoundObjectResult>(
            await aliceController.DeleteAvatarHistoryEntry(current.Id, CancellationToken.None));
        Assert.IsType<NoContentResult>(
            await aliceController.DeleteAvatarHistoryEntry(old.Id, CancellationToken.None));

        var remaining = await _repository.GetAvatarHistoryEntriesAsync(alice.Id);
        Assert.Equal(current.Id, Assert.Single(remaining).Id);
    }

    /// <summary>Фейковый IHubContext для проверки широковещательных событий без сети.</summary>
    private sealed class FakeHubContext : IHubContext<ChatHub>
    {
        public FakeClientProxy Proxy { get; } = new();
        public IHubClients Clients => new FakeHubClients(Proxy);
        public IGroupManager Groups => new FakeGroupManager();
    }

    private sealed class FakeHubClients : IHubClients
    {
        private readonly FakeClientProxy _proxy;
        public FakeHubClients(FakeClientProxy proxy) => _proxy = proxy;
        public IClientProxy All => _proxy;
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => _proxy;
        public IClientProxy Client(string connectionId) => _proxy;
        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => _proxy;
        public IClientProxy Group(string groupName) => _proxy;
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => _proxy;
        public IClientProxy Groups(IReadOnlyList<string> groupNames) => _proxy;
        public IClientProxy User(string userId) => _proxy;
        public IClientProxy Users(IReadOnlyList<string> userIds) => _proxy;
    }

    private sealed class FakeClientProxy : IClientProxy
    {
        public List<(string Method, object?[] Args)> Calls { get; } = new();
        public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
        {
            Calls.Add((method, args));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeGroupManager : IGroupManager
    {
        public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private async Task<UserRecord> CreateUserAsync(string username)
    {
        var key = Convert.ToBase64String(Encoding.UTF8.GetBytes(new string('k', 32)));
        var user = new UserRecord
        {
            Id = Guid.NewGuid().ToString("N"),
            Username = username,
            Tag = username,
            AuthHash = new byte[32],
            AuthSalt = new byte[16],
            EncryptionPublicKey = key,
            SigningPublicKey = key,
            CreatedAt = DateTimeOffset.UtcNow
        };
        Assert.True(await _repository.CreateUserAsync(user));
        return (await _repository.GetUserByIdAsync(user.Id))!;
    }

    private UsersController NewController(string userId, IHubContext<ChatHub>? hub = null) =>
        new(_repository, new PresenceTracker(), hub)
    {
        ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    new[] { new Claim(ClaimTypes.NameIdentifier, userId) },
                    "Test"))
            }
        }
    };

    private sealed class TestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "SecureChat.Server.Tests";
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
