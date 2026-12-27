using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.Sqlite;
using SecureChat.Server.Data;

namespace SecureChat.Server.Controllers;

/// <summary>
/// Админский редактор базы данных SQLite сервера. Защищён отдельным паролем
/// из конфигурации (Admin:Password) — доступен только владельцу сервера.
/// Позволяет просматривать таблицы, выполнять SELECT и менять отдельные записи.
/// </summary>
[ApiController]
[EnableRateLimiting("auth")]
[Route("api/admin/db")]
public sealed class AdminDbController : ControllerBase
{
    private readonly IConfiguration _configuration;
    private readonly IWebHostEnvironment _environment;
    private readonly ILogger<AdminDbController> _logger;

    public AdminDbController(
        IConfiguration configuration,
        IWebHostEnvironment environment,
        ILogger<AdminDbController> logger)
    {
        _configuration = configuration;
        _environment = environment;
        _logger = logger;
    }

    /// <summary>Проверяет пароль администратора из заголовка X-Admin-Password.</summary>
    private bool IsAuthorized()
    {
        var expected = _configuration["Admin:Password"];
        if (string.IsNullOrWhiteSpace(expected))
        {
            return false;
        }

        var provided = Request.Headers["X-Admin-Password"].ToString();
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var providedBytes = Encoding.UTF8.GetBytes(provided);
        // Выравниваем длины, чтобы не утекать информацию через время сравнения.
        if (providedBytes.Length != expectedBytes.Length)
        {
            return false;
        }
        return CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }

    private string DatabasePath
    {
        get
        {
            var raw = _configuration.GetConnectionString("Chat")
                ?? "Data Source=App_Data/securechat.db";
            var builder = new SqliteConnectionStringBuilder(raw);
            if (!Path.IsPathRooted(builder.DataSource))
            {
                builder.DataSource = ServerDataPaths.ResolveDatabasePath(
                    builder.DataSource, _environment);
            }
            return builder.DataSource;
        }
    }

    [HttpGet("tables")]
    public async Task<IActionResult> Tables(CancellationToken cancellationToken)
    {
        if (!IsAuthorized())
        {
            return Unauthorized();
        }

        await using var connection = new SqliteConnection($"Data Source={DatabasePath}");
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT name FROM sqlite_master
            WHERE type = 'table' AND name NOT LIKE 'sqlite_%'
            ORDER BY name;
            """;

        var tables = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            tables.Add(reader.GetString(0));
        }

        return Ok(tables);
    }

    /// <summary>Возвращает первые 200 строк таблицы и её колонки.</summary>
    [HttpGet("rows")]
    public async Task<IActionResult> Rows([FromQuery] string table, CancellationToken cancellationToken)
    {
        if (!IsAuthorized())
        {
            return Unauthorized();
        }

        await using var connection = new SqliteConnection($"Data Source={DatabasePath}");
        await connection.OpenAsync(cancellationToken);

        var safeTable = ResolveIdentifier(table, await GetTableNamesAsync(connection, cancellationToken));
        if (safeTable is null)
        {
            return BadRequest("Некорректное имя таблицы.");
        }

        var columns = await GetColumnNamesAsync(connection, safeTable, cancellationToken);

        var rows = new List<Dictionary<string, object?>>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = $"SELECT * FROM \"{EscapeIdentifier(safeTable)}\" LIMIT 200;";
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var row = new Dictionary<string, object?>();
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i).ToString();
                }
                rows.Add(row);
            }
        }

        return Ok(new { table = safeTable, columns, rows });
    }

    /// <summary>Выполняет SELECT-запрос только для чтения.</summary>
    [HttpPost("query")]
    public async Task<IActionResult> Query([FromBody] QueryRequest request, CancellationToken cancellationToken)
    {
        if (!IsAuthorized())
        {
            return Unauthorized();
        }

        var sql = request.Sql?.Trim() ?? string.Empty;
        if (sql.Length == 0 || sql.Length > 512)
        {
            return BadRequest("Пустой или слишком длинный запрос.");
        }

        var selectMatch = System.Text.RegularExpressions.Regex.Match(
            sql,
            @"^SELECT\s+\*\s+FROM\s+""?([A-Za-z0-9_]+)""?(?:\s+LIMIT\s+(\d+))?\s*;?$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var pragmaMatch = System.Text.RegularExpressions.Regex.Match(
            sql,
            @"^PRAGMA\s+table_info\(\s*""?([A-Za-z0-9_]+)""?\s*\)\s*;?$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        if (!selectMatch.Success && !pragmaMatch.Success)
        {
            return BadRequest("Разрешены только SELECT * FROM <таблица> [LIMIT N] и PRAGMA table_info(<таблица>).");
        }

        try
        {
            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = DatabasePath,
                Mode = SqliteOpenMode.ReadOnly
            }.ToString();
            await using var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync(cancellationToken);

            await using (var readOnly = connection.CreateCommand())
            {
                readOnly.CommandText = "PRAGMA query_only = ON;";
                await readOnly.ExecuteNonQueryAsync(cancellationToken);
            }

            var tables = await GetTableNamesAsync(connection, cancellationToken);
            var requestedTable = selectMatch.Success ? selectMatch.Groups[1].Value : pragmaMatch.Groups[1].Value;
            var safeTable = ResolveIdentifier(requestedTable, tables);
            if (safeTable is null)
            {
                return BadRequest("Таблица не найдена.");
            }

            await using var command = connection.CreateCommand();
            if (selectMatch.Success)
            {
                var limit = 500;
                if (selectMatch.Groups[2].Success &&
                    int.TryParse(selectMatch.Groups[2].Value, out var requestedLimit) &&
                    requestedLimit > 0)
                {
                    limit = Math.Min(500, requestedLimit);
                }
                command.CommandText = $"SELECT * FROM \"{EscapeIdentifier(safeTable)}\" LIMIT {limit};";
            }
            else
            {
                command.CommandText = $"PRAGMA table_info(\"{EscapeIdentifier(safeTable)}\");";
            }
            command.CommandTimeout = 15;

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var columns = Enumerable.Range(0, reader.FieldCount)
                .Select(reader.GetName)
                .ToList();
            var rows = new List<Dictionary<string, object?>>();

            while (await reader.ReadAsync(cancellationToken))
            {
                var row = new Dictionary<string, object?>();
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i).ToString();
                }
                rows.Add(row);
                if (rows.Count >= 500)
                {
                    break;
                }
            }

            return Ok(new { columns, rows });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Ошибка админского SQL-запроса");
            return BadRequest(ex.Message);
        }
    }

    /// <summary>Обновляет одно поле одной записи по первичному ключу.</summary>
    [HttpPost("update")]
    public async Task<IActionResult> Update([FromBody] UpdateRequest request, CancellationToken cancellationToken)
    {
        if (!IsAuthorized())
        {
            return Unauthorized();
        }

        await using var connection = new SqliteConnection($"Data Source={DatabasePath}");
        await connection.OpenAsync(cancellationToken);

        var safeTable = ResolveIdentifier(request.Table, await GetTableNamesAsync(connection, cancellationToken));
        var safeColumns = safeTable is null
            ? new List<string>()
            : await GetColumnNamesAsync(connection, safeTable, cancellationToken);
        var safeColumn = ResolveIdentifier(request.Column, safeColumns);
        var safeKeyColumn = ResolveIdentifier(request.KeyColumn, safeColumns);
        if (safeTable is null || safeColumn is null || safeKeyColumn is null)
        {
            return BadRequest("Некорректное имя таблицы или колонки.");
        }

        await using var command = connection.CreateCommand();
        command.CommandText =
            $"UPDATE \"{EscapeIdentifier(safeTable)}\" SET \"{EscapeIdentifier(safeColumn)}\" = $value WHERE \"{EscapeIdentifier(safeKeyColumn)}\" = $key;";
        command.Parameters.AddWithValue("$value", (object?)request.Value ?? DBNull.Value);
        command.Parameters.AddWithValue("$key", (object?)request.KeyValue ?? DBNull.Value);

        var changed = await command.ExecuteNonQueryAsync(cancellationToken);
        return Ok(new { changed });
    }

    private static string? ResolveIdentifier(string? requested, IReadOnlyCollection<string> allowed) =>
        allowed.FirstOrDefault(name => string.Equals(name, requested, StringComparison.Ordinal));

    private static string EscapeIdentifier(string name) => name.Replace("\"", "\"\"");

    private static async Task<List<string>> GetTableNamesAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        var tables = new List<string>();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT name FROM sqlite_master
            WHERE type = 'table' AND name NOT LIKE 'sqlite_%'
            ORDER BY name;
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            tables.Add(reader.GetString(0));
        }
        return tables;
    }

    private static async Task<List<string>> GetColumnNamesAsync(
        SqliteConnection connection,
        string safeTable,
        CancellationToken cancellationToken)
    {
        var columns = new List<string>();
        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info(\"{EscapeIdentifier(safeTable)}\");";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            columns.Add(reader.GetString(1));
        }
        return columns;
    }

    public sealed class QueryRequest
    {
        public string? Sql { get; set; }
    }

    public sealed class UpdateRequest
    {
        public string Table { get; set; } = string.Empty;
        public string Column { get; set; } = string.Empty;
        public string KeyColumn { get; set; } = string.Empty;
        public string? KeyValue { get; set; }
        public string? Value { get; set; }
    }
}
