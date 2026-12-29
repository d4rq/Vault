using System.Net.Sockets;
using Npgsql;

namespace WebDemo;

/// <summary>Документ, хранящийся в PostgreSQL.</summary>
public sealed record DocumentRecord(long Id, string Title, string Content, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>Состояние подключения к PostgreSQL по параметрам из секрета Vault (без пароля).</summary>
public sealed record DatabaseStatusView(
    string Path,
    long? SecretVersion,
    DateTimeOffset? SecretCreatedAt,
    string Host,
    int Port,
    string Database,
    string Username,
    string SslMode,
    bool PasswordSet,
    bool Connected,
    string? ServerVersion,
    string? ErrorProblemType,
    string? ErrorDetail);

/// <summary>Ошибка работы с PostgreSQL или секретом подключения; преобразуется в JSON-ответ демо.</summary>
public sealed class DatabaseProblemException(string problemType, int statusCode, string detail) : Exception(detail)
{
    public string ProblemType { get; } = problemType;
    public int StatusCode { get; } = statusCode;
    public string Detail { get; } = detail;
}

/// <summary>
/// Прикладная часть демо: документы в PostgreSQL. Перед каждым обращением к базе
/// приложение читает секрет подключения из Vault и открывает соединение с его логином и паролем.
/// </summary>
public sealed class DocumentStore(VaultGateway gateway)
{
    private const string EnsureSchemaSql = """
        CREATE TABLE IF NOT EXISTS documents (
            id BIGSERIAL PRIMARY KEY,
            title TEXT NOT NULL CHECK (char_length(title) BETWEEN 1 AND 200),
            content TEXT NOT NULL DEFAULT '',
            created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
            updated_at TIMESTAMPTZ NOT NULL DEFAULT now()
        );
        """;

    private const string Columns = "id, title, content, created_at, updated_at";

    /// <summary>Проверяет подключение к PostgreSQL по текущей версии секрета и возвращает его состояние.</summary>
    public async Task<DatabaseStatusView> GetDatabaseStatusAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = await gateway.ReadSecretAsync(cancellationToken);
        var secret = snapshot.Data;
        var view = new DatabaseStatusView(
            snapshot.Path, snapshot.Version, snapshot.CreatedAt,
            secret.Host, secret.Port, secret.Database, secret.Username,
            DatabaseSecretRules.EffectiveSslMode(secret),
            !string.IsNullOrEmpty(secret.Password),
            Connected: false, ServerVersion: null, ErrorProblemType: null, ErrorDetail: null);

        if (DatabaseSecretRules.Validate(secret) is { } invalid)
            return view with { ErrorProblemType = "database-secret-invalid", ErrorDetail = invalid };

        try
        {
            await using var connection = await OpenAsync(secret, cancellationToken);
            await using var command = new NpgsqlCommand("SELECT version()", connection);
            var version = (string?)await command.ExecuteScalarAsync(cancellationToken);
            return view with { Connected = true, ServerVersion = version };
        }
        catch (DatabaseProblemException error)
        {
            return view with { ErrorProblemType = error.ProblemType, ErrorDetail = error.Detail };
        }
    }

    /// <summary>Список последних документов из PostgreSQL.</summary>
    public Task<IReadOnlyList<DocumentRecord>> ListAsync(CancellationToken cancellationToken = default) =>
        WithConnectionAsync(async (connection, _) =>
        {
            await EnsureSchemaAsync(connection, cancellationToken);
            var documents = new List<DocumentRecord>();
            await using var command = new NpgsqlCommand(
                $"SELECT {Columns} FROM documents ORDER BY updated_at DESC, id DESC LIMIT 200", connection);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken)) documents.Add(ReadDocument(reader));
            return (IReadOnlyList<DocumentRecord>)documents;
        }, cancellationToken);

    /// <summary>Создаёт документ и возвращает его вместе с id и датами.</summary>
    public Task<DocumentRecord> CreateAsync(string title, string content, CancellationToken cancellationToken = default) =>
        WithConnectionAsync(async (connection, _) =>
        {
            await EnsureSchemaAsync(connection, cancellationToken);
            await using var command = new NpgsqlCommand(
                $"INSERT INTO documents (title, content) VALUES (@title, @content) RETURNING {Columns}", connection);
            command.Parameters.AddWithValue("title", title);
            command.Parameters.AddWithValue("content", content);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new DatabaseProblemException("database-error", 500, "PostgreSQL не вернул созданный документ.");
            return ReadDocument(reader);
        }, cancellationToken);

    /// <summary>Обновляет документ; null — документа с таким id нет.</summary>
    public Task<DocumentRecord?> UpdateAsync(long id, string title, string content, CancellationToken cancellationToken = default) =>
        WithConnectionAsync(async (connection, _) =>
        {
            await EnsureSchemaAsync(connection, cancellationToken);
            await using var command = new NpgsqlCommand(
                $"UPDATE documents SET title = @title, content = @content, updated_at = now() WHERE id = @id RETURNING {Columns}", connection);
            command.Parameters.AddWithValue("id", id);
            command.Parameters.AddWithValue("title", title);
            command.Parameters.AddWithValue("content", content);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            return await reader.ReadAsync(cancellationToken) ? ReadDocument(reader) : null;
        }, cancellationToken);

    /// <summary>Удаляет документ; false — документа с таким id нет.</summary>
    public Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default) =>
        WithConnectionAsync(async (connection, _) =>
        {
            await EnsureSchemaAsync(connection, cancellationToken);
            await using var command = new NpgsqlCommand("DELETE FROM documents WHERE id = @id", connection);
            command.Parameters.AddWithValue("id", id);
            return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
        }, cancellationToken);

    private async Task<T> WithConnectionAsync<T>(Func<NpgsqlConnection, DatabaseSecret, Task<T>> action, CancellationToken cancellationToken)
    {
        var snapshot = await gateway.ReadSecretAsync(cancellationToken);
        var secret = DatabaseSecretRules.Normalize(snapshot.Data);
        if (DatabaseSecretRules.Validate(secret) is { } invalid)
            throw new DatabaseProblemException("database-secret-invalid", 503, invalid);

        await using var connection = await OpenAsync(secret, cancellationToken);
        try
        {
            return await action(connection, secret);
        }
        catch (DatabaseProblemException)
        {
            throw;
        }
        catch (Exception error)
        {
            throw Translate(error, secret, cancellationToken);
        }
    }

    private static async Task<NpgsqlConnection> OpenAsync(DatabaseSecret secret, CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(BuildConnectionString(secret));
        try
        {
            await connection.OpenAsync(cancellationToken);
            return connection;
        }
        catch (Exception error)
        {
            await connection.DisposeAsync();
            throw Translate(error, secret, cancellationToken);
        }
    }

    private static string BuildConnectionString(DatabaseSecret secret)
    {
        var mode = Enum.Parse<Npgsql.SslMode>(DatabaseSecretRules.EffectiveSslMode(secret), ignoreCase: true);
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = secret.Host,
            Port = secret.Port,
            Database = secret.Database,
            Username = secret.Username,
            Password = secret.Password,
            SslMode = mode,
            ApplicationName = "webdemo-demo",
            Timeout = 5,
            CommandTimeout = 5,
        };
        return builder.ConnectionString;
    }

    private static async Task EnsureSchemaAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(EnsureSchemaSql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static DocumentRecord ReadDocument(NpgsqlDataReader reader) => new(
        reader.GetInt64(0),
        reader.GetString(1),
        reader.GetString(2),
        ReadTimestamp(reader, 3),
        ReadTimestamp(reader, 4));

    private static DateTimeOffset ReadTimestamp(NpgsqlDataReader reader, int ordinal) =>
        new(DateTime.SpecifyKind(reader.GetDateTime(ordinal), DateTimeKind.Utc));

    private static Exception Translate(Exception error, DatabaseSecret secret, CancellationToken cancellationToken)
    {
        if (error is OperationCanceledException && cancellationToken.IsCancellationRequested) return error;
        if (error is PostgresException postgres)
        {
            return postgres.SqlState is "28P01" or "28000"
                ? new DatabaseProblemException("database-auth-failed", 503,
                    $"PostgreSQL отклонил логин или пароль из секрета Vault для пользователя «{secret.Username}» (код {postgres.SqlState}).")
                : new DatabaseProblemException("database-error", 500,
                    $"PostgreSQL вернул ошибку {postgres.SqlState}: {postgres.MessageText}");
        }
        if (error is NpgsqlException or SocketException or TimeoutException or OperationCanceledException)
        {
            return new DatabaseProblemException("database-unavailable", 503,
                $"Не удалось подключиться к PostgreSQL {secret.Host}:{secret.Port}/{secret.Database}: {error.Message}");
        }
        return error;
    }
}
