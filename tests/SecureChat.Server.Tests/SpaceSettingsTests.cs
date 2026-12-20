using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using SecureChat.Core.Contracts;
using SecureChat.Server.Data;

namespace SecureChat.Server.Tests;

/// <summary>
/// Расширенные настройки пространства: аватар, звонки, публичность и
/// сохранение значений при частичном обновлении.
/// </summary>
public sealed class SpaceSettingsTests : IAsyncLifetime
{
    private readonly string _directory = Path.Combine(
        AppContext.BaseDirectory,
        "space-settings-tests-" + Guid.NewGuid().ToString("N"));

    private SpaceRepository _spaces = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_directory);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Chat"] = $"Data Source={Path.Combine(_directory, "test.db")}"
            })
            .Build();

        _spaces = new SpaceRepository(
            configuration,
            new TestHostEnvironment { ContentRootPath = _directory },
            NullLogger<SpaceRepository>.Instance);
        var chats = new ChatRepository(
            configuration,
            new TestHostEnvironment { ContentRootPath = _directory },
            NullLogger<ChatRepository>.Instance);
        await chats.InitializeAsync();
        await _spaces.InitializeAsync();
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
    public async Task CreateSpace_DefaultsToCallsEnabledWithoutAvatar()
    {
        var space = await CreateSpaceAsync();

        Assert.True(space.CallsEnabled);
        Assert.Equal(string.Empty, space.AvatarBase64);
        Assert.Equal("Описание", space.Description);
    }

    [Fact]
    public async Task UpdateSpace_ChangesAvatarAndCalls_AndPreservesThemOnPartialUpdate()
    {
        var space = await CreateSpaceAsync();

        Assert.True(await _spaces.UpdateAsync(
            space.Id,
            "Новое имя",
            "Новое описание",
            isPublic: true,
            isHidden: true,
            signMessages: false,
            avatarBase64: "AQID",
            callsEnabled: false));

        var updated = await _spaces.GetAsync(space.Id, "owner");
        Assert.NotNull(updated);
        Assert.Equal("Новое имя", updated!.Name);
        Assert.Equal("Новое описание", updated.Description);
        Assert.True(updated.IsPublic);
        Assert.True(updated.IsHidden);
        Assert.Equal("AQID", updated.AvatarBase64);
        Assert.False(updated.CallsEnabled);

        // Частичное обновление без аватара/звонков сохраняет прежние значения.
        Assert.True(await _spaces.UpdateAsync(space.Id, "Ещё имя", "Описание 2"));
        var preserved = await _spaces.GetAsync(space.Id, "owner");
        Assert.NotNull(preserved);
        Assert.Equal("AQID", preserved!.AvatarBase64);
        Assert.False(preserved.CallsEnabled);

        // Пустая строка явно убирает аватар.
        Assert.True(await _spaces.UpdateAsync(space.Id, "Ещё имя", "Описание 2", avatarBase64: ""));
        var cleared = await _spaces.GetAsync(space.Id, "owner");
        Assert.NotNull(cleared);
        Assert.Equal(string.Empty, cleared!.AvatarBase64);
    }

    private Task<SpaceDto> CreateSpaceAsync() => _spaces.CreateAsync(
        "owner",
        "owner",
        new CreateSpaceRequest
        {
            SpaceId = Guid.NewGuid().ToString("N"),
            Name = "Группа",
            Type = SpaceTypes.Group,
            Description = "Описание"
        });

    private sealed class TestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "SecureChat.Server.Tests";
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
