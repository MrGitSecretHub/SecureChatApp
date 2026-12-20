using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using SecureChat.Core.Contracts;
using SecureChat.Server.Controllers;
using SecureChat.Server.Data;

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

    private UsersController NewController(string userId) => new(_repository, new PresenceTracker())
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
