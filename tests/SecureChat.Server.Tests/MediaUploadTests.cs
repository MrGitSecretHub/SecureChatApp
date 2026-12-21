using System.Security.Claims;
using System.Text;
using System.Text.Json;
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

/// <summary>Идемпотентность чанковой докачки медиа и очистка брошенных загрузок.</summary>
public sealed class MediaUploadTests : IAsyncLifetime
{
    private readonly string _directory = Path.Combine(
        AppContext.BaseDirectory,
        "media-upload-tests-" + Guid.NewGuid().ToString("N"));

    private ChatRepository _chats = null!;
    private SpaceRepository _spaces = null!;
    private MediaController _controller = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_directory);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Chat"] = $"Data Source={Path.Combine(_directory, "test.db")}"
            })
            .Build();

        var environment = new UploadTestHostEnvironment { ContentRootPath = _directory };
        _chats = new ChatRepository(
            configuration, environment, NullLogger<ChatRepository>.Instance);
        _spaces = new SpaceRepository(
            configuration, environment, NullLogger<SpaceRepository>.Instance);
        await _chats.InitializeAsync();
        await _spaces.InitializeAsync();
        await _chats.CreateUserAsync(new UserRecord
        {
            Id = "recipient",
            Username = "recipient",
            Tag = "recipient",
            AuthHash = new byte[32],
            AuthSalt = new byte[16],
            EncryptionPublicKey = Convert.ToBase64String(Encoding.UTF8.GetBytes(new string('k', 32))),
            SigningPublicKey = Convert.ToBase64String(Encoding.UTF8.GetBytes(new string('k', 32))),
            CreatedAt = DateTimeOffset.UtcNow
        });

        _controller = new MediaController(
            _chats,
            _spaces,
            NullLogger<MediaController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        new[] { new Claim(ClaimTypes.NameIdentifier, "sender") },
                        "Test"))
                }
            }
        };
    }

    public Task DisposeAsync()
    {
        try { Directory.Delete(_directory, recursive: true); } catch { }
        return Task.CompletedTask;
    }

    [Fact]
    public async Task RepeatedChunk_OverwritesPart_AndLeavesNoTempFiles()
    {
        var mediaId = Guid.NewGuid().ToString("N");
        Assert.IsType<OkObjectResult>(await _controller.InitUpload(
            mediaId,
            NewRequest(),
            CancellationToken.None));

        var dir = Path.Combine(_chats.MediaRoot, ".uploads", mediaId);
        var part = Path.Combine(dir, "0.part");

        foreach (var payload in new[] { "first!", "second" })
        {
            _controller.HttpContext.Request.Body =
                new MemoryStream(Encoding.UTF8.GetBytes(payload));
            Assert.IsType<OkObjectResult>(await _controller.UploadChunk(
                mediaId, 0, CancellationToken.None));
        }

        Assert.Equal("second", await File.ReadAllTextAsync(part));
        Assert.Empty(Directory.EnumerateFiles(dir, "*.tmp"));
    }

    [Fact]
    public async Task InitUpload_RemovesExpiredUploadDirectories()
    {
        var staleId = Guid.NewGuid().ToString("N");
        var staleDir = Path.Combine(_chats.MediaRoot, ".uploads", staleId);
        Directory.CreateDirectory(staleDir);
        await File.WriteAllTextAsync(
            Path.Combine(staleDir, "upload.json"),
            JsonSerializer.Serialize(new MediaUploadMeta
            {
                MediaId = staleId,
                SenderId = "sender",
                RecipientId = "recipient",
                Size = 8,
                TotalChunks = 1,
                Hash = new string('A', 64),
                ExpiresAt = DateTimeOffset.UtcNow.AddHours(-1).ToString("O")
            }));
        await File.WriteAllTextAsync(Path.Combine(staleDir, "0.part"), "stale");

        Assert.IsType<OkObjectResult>(await _controller.InitUpload(
            Guid.NewGuid().ToString("N"),
            NewRequest(),
            CancellationToken.None));

        Assert.False(Directory.Exists(staleDir));
    }

    private static MediaUploadInitRequest NewRequest() => new()
    {
        Size = 8,
        TotalChunks = 1,
        Hash = new string('A', 64),
        RecipientId = "recipient"
    };

    private sealed class UploadTestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "SecureChat.Server.Tests";
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
