using System.Reflection;
using Npgsql;

namespace Kitroom.Data;

/// <summary>One result row. Column names become the JSON property names.</summary>
public sealed class Row : Dictionary<string, object?>
{
    public T Get<T>(string column) => (T)this[column]!;
    public bool Has(string column) => this[column] is not null;
}

/// <summary>Opens sessions. All SQL in the app goes through <see cref="Session"/> with named parameters.</summary>
public sealed class Database(NpgsqlDataSource source)
{
    public async Task<T> Read<T>(Func<Session, Task<T>> work)
    {
        await using var connection = await source.OpenConnectionAsync();
        return await work(new Session(connection));
    }

    /// <summary>Runs the work in a transaction. Any exception rolls everything back.</summary>
    public async Task<T> Write<T>(Func<Session, Task<T>> work)
    {
        await using var connection = await source.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        var result = await work(new Session(connection));
        await transaction.CommitAsync();
        return result;
    }

    public Task Write(Func<Session, Task> work) => Write(async s => { await work(s); return true; });

    public static string ConnectionString(string value)
    {
        // Hosts such as Render and Neon give a postgres:// address. Npgsql wants key=value pairs.
        var builder = value.StartsWith("postgres", StringComparison.Ordinal) && Uri.TryCreate(value, UriKind.Absolute, out var uri)
            ? FromUri(uri)
            : new NpgsqlConnectionStringBuilder(value);
        builder.Timezone = "Europe/London";
        builder.MaxPoolSize = Math.Min(builder.MaxPoolSize, 20);
        return builder.ConnectionString;
    }

    private static NpgsqlConnectionStringBuilder FromUri(Uri uri)
    {
        var login = uri.UserInfo.Split(':', 2).Select(Uri.UnescapeDataString).ToArray();
        return new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.Port > 0 ? uri.Port : 5432,
            Database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')),
            Username = login[0],
            Password = login.ElementAtOrDefault(1),
            SslMode = uri.Query.Contains("sslmode=require") ? SslMode.Require
                : uri.Query.Contains("sslmode=verify-full") ? SslMode.VerifyFull : SslMode.Prefer,
        };
    }
}

public sealed class Session(NpgsqlConnection connection)
{
    public async Task<List<Row>> All(string sql, object? args = null)
    {
        await using var command = Command(sql, args);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<Row>();
        while (await reader.ReadAsync())
        {
            var row = new Row();
            for (var i = 0; i < reader.FieldCount; i++)
                row[reader.GetName(i)] = await reader.IsDBNullAsync(i) ? null : reader.GetValue(i);
            rows.Add(row);
        }
        return rows;
    }

    public async Task<Row?> One(string sql, object? args = null) => (await All(sql, args)).FirstOrDefault();

    /// <summary>Returns one row or answers 404 with the given message.</summary>
    public async Task<Row> Need(string sql, object args, string missing) => await One(sql, args) ?? throw new ApiError(404, missing);

    public async Task<int> Run(string sql, object? args = null)
    {
        await using var command = Command(sql, args);
        return await command.ExecuteNonQueryAsync();
    }

    public async Task<T> Value<T>(string sql, object? args = null)
    {
        await using var command = Command(sql, args);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    public Task Log(int? actor, string text, int? asset = null, int? user = null, int? request = null) =>
        Run("INSERT INTO events (actor_id, text, asset_id, user_id, request_id) VALUES (@actor::int, @text, @asset::int, @user::int, @request::int)",
            new { actor, text, asset, user, request });

    private NpgsqlCommand Command(string sql, object? args)
    {
        var command = new NpgsqlCommand(sql, connection);
        foreach (var p in args?.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance) ?? [])
            command.Parameters.AddWithValue(p.Name, p.GetValue(args) ?? DBNull.Value);
        return command;
    }
}
