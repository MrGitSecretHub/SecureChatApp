using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using SecureChat.Server.Data;

namespace SecureChat.Server.Tests;

/// <summary>
/// Серверная часть одноразовых сообщений: удаление доступно обеим сторонам
/// переписки и недоступно посторонним. Используется и SignalR, и TCP.
/// </summary>
public sealed class ViewOnceMessageTests : IAsyncLifetime
{
    private const string SenderId = "sender";
    private const string RecipientId = "recipient";
    private const string StrangerId = "stranger";

    private readonly string _directory = Path.Combine(
        AppContext.BaseDirectory,
        "view-once-tests-" + Guid.NewGuid().ToString("N"));

    private string _connectionString = string.Empty;
    private ChatRepository _repository = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_directory);
        var database = Path.Combine(_directory, "test.db");
        _connectionString = $"Data Source={database}";

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Chat"] = _connectionString
            })
            .Build();
        var environment = new TestHostEnvironment { ContentRootPath = _directory };
        _repository = new ChatRepository(
            configuration,
            environment,
            NullLogger<ChatRepository>.Instance);

        await _repository.InitializeAsync();

        foreach (var id in new[] { SenderId, RecipientId, StrangerId })
        {
            await _repository.CreateUserAsync(new UserRecord
            {
                Id = id,
                Username = id,
                AuthHash = new byte[32],
                AuthSalt = new byte[16],
                EncryptionPublicKey = "key",
                SigningPublicKey = "key",
                CreatedAt = DateTimeOffset.UtcNow
            });
        }
    }

    public Task DisposeAsync()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch
        {
            // Тестовые файлы могли быть заняты — это не влияет на результат.
        }

        return Task.CompletedTask;
    }

    [Theory]
    [InlineData(SenderId)]
    [InlineData(RecipientId)]
    public async Task Participant_CanConsumeViewOnceMessage(string userId)
    {
        var messageId = "m-" + Guid.NewGuid().ToString("N");
        await InsertMessageAsync(messageId);

        var participants = await _repository.GetPrivateMessageAsync(messageId);
        Assert.NotNull(participants);
        Assert.Equal(SenderId, participants!.Value.SenderId);
        Assert.Equal(RecipientId, participants.Value.RecipientId);

        var deleted = await _repository.DeletePrivateMessageByParticipantAsync(messageId, userId);

        Assert.True(deleted);
        Assert.Null(await _repository.GetPrivateMessageAsync(messageId));
    }

    [Fact]
    public async Task Stranger_CannotConsumeViewOnceMessage()
    {
        var messageId = "m-" + Guid.NewGuid().ToString("N");
        await InsertMessageAsync(messageId);

        var deleted = await _repository.DeletePrivateMessageByParticipantAsync(messageId, StrangerId);

        Assert.False(deleted);
        Assert.NotNull(await _repository.GetPrivateMessageAsync(messageId));
    }

    [Fact]
    public async Task Consume_IsIdempotent()
    {
        var messageId = "m-" + Guid.NewGuid().ToString("N");
        await InsertMessageAsync(messageId);

        Assert.True(await _repository.DeletePrivateMessageByParticipantAsync(messageId, RecipientId));
        Assert.False(await _repository.DeletePrivateMessageByParticipantAsync(messageId, RecipientId));
    }

    [Fact]
    public async Task PendingDeletions_DeliveredPerUser_UntilAcknowledged()
    {
        var messageId = "m-" + Guid.NewGuid().ToString("N");

        await _repository.QueuePendingMessageDeletionsAsync(
            new[] { SenderId, RecipientId },
            messageId);

        Assert.Contains(messageId, await _repository.GetPendingMessageDeletionsAsync(SenderId));
        Assert.Contains(messageId, await _repository.GetPendingMessageDeletionsAsync(RecipientId));

        await _repository.RemovePendingMessageDeletionsAsync(SenderId, new[] { messageId });

        Assert.Empty(await _repository.GetPendingMessageDeletionsAsync(SenderId));
        Assert.Contains(messageId, await _repository.GetPendingMessageDeletionsAsync(RecipientId));
    }

    [Fact]
    public async Task DeleteMediaWithFile_RemovesRecordAndFile()
    {
        var mediaId = Guid.NewGuid().ToString();
        await using (var connection = new SqliteConnection(_connectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO Media (Id, SenderId, RecipientId, Size, CreatedAt)
                VALUES ($id, $sender, $recipient, 4, '2026-12-17T00:00:00Z');
                """;
            command.Parameters.AddWithValue("$id", mediaId);
            command.Parameters.AddWithValue("$sender", SenderId);
            command.Parameters.AddWithValue("$recipient", RecipientId);
            await command.ExecuteNonQueryAsync();
        }

        var path = _repository.GetMediaPath(mediaId);
        await File.WriteAllBytesAsync(path, new byte[] { 1, 2, 3, 4 });
        Assert.True(File.Exists(path));

        Assert.True(await _repository.DeleteMediaWithFileAsync(mediaId));
        Assert.Null(await _repository.GetMediaAsync(mediaId));
        Assert.False(File.Exists(path));
    }

    private async Task InsertMessageAsync(string messageId)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO Messages (Id, SenderId, RecipientId, Envelope, CreatedAt)
            VALUES ($id, $sender, $recipient, '{}', '2026-12-17T00:00:00Z');
            """;
        command.Parameters.AddWithValue("$id", messageId);
        command.Parameters.AddWithValue("$sender", SenderId);
        command.Parameters.AddWithValue("$recipient", RecipientId);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class TestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Tests";
        public string ApplicationName { get; set; } = "SecureChat.Server.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
