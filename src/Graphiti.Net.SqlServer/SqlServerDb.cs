namespace Graphiti.SqlServer;

using System.Data;
using System.Globalization;
using System.Text;
using Graphiti.Core.Driver;
using Graphiti.PyCompat;
using Microsoft.Data.SqlClient;

/// <summary>
/// The connection layer of the driver. A call with a <see cref="SqlServerTransaction"/> uses its connection and its
/// transaction. A call with no transaction opens a connection of the pool and runs one statement in its own transaction.
/// </summary>
internal sealed class SqlServerDb(string connectionString)
{
    /// <summary>The collation of each text column, so that a comparison is exact, as in Neo4j.</summary>
    internal const string Collation = "Latin1_General_100_BIN2";

    /// <summary>The error number of a full-text search whose index did not hold each change in the time limit.</summary>
    internal const int FullTextWaitError = 50010;

    private const int DeadlockVictim = 1205;
    private const int MaxAttempts = 4;

    internal string ConnectionString { get; } = connectionString;

    /// <summary>The first line of a statement that waits for a full-text index before its query.</summary>
    internal const string FullTextWaitMark = "/* wait for the full-text index */";

    /// <summary>Gets or sets the time limit of one command in seconds. Null keeps the default of the client.</summary>
    internal int? CommandTimeoutSeconds { get; set; }

    /// <summary>
    /// Gets or sets the limit of the wait for a full-text index in milliseconds. A statement that waits gets this time
    /// on top of the time limit of a command, so that the wait ends with its own error and not with the error of
    /// the client.
    /// </summary>
    internal int FullTextWaitMilliseconds { get; set; } = 30_000;

    internal async Task<SqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqlConnection(ConnectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    /// <summary>Runs a statement that returns no rows. The result is the count of changed rows.</summary>
    internal Task<int> ExecuteAsync(
        Transaction? tx,
        string sql,
        IReadOnlyList<SqlParameter> parameters,
        CancellationToken cancellationToken) =>
        RunAsync(tx, sql, parameters, static (command, token) => command.ExecuteNonQueryAsync(token), cancellationToken);

    /// <summary>
    /// Runs a query and reads each row into a record of the value model. A column name that ends in <c>$json</c> holds
    /// JSON text: the record has the parsed value under the name without that end.
    /// </summary>
    internal Task<List<OrderedDictionary<string, object?>>> QueryAsync(
        Transaction? tx,
        string sql,
        IReadOnlyList<SqlParameter> parameters,
        CancellationToken cancellationToken) =>
        RunAsync(
            tx,
            sql,
            parameters,
            static async (command, token) =>
            {
                var records = new List<OrderedDictionary<string, object?>>();
                await using var reader = await command.ExecuteReaderAsync(token);
                var names = new string[reader.FieldCount];
                var json = new bool[reader.FieldCount];
                for (var i = 0; i < names.Length; i++)
                {
                    var name = reader.GetName(i);
                    json[i] = name.EndsWith("$json", StringComparison.Ordinal);
                    names[i] = json[i] ? name[..^5] : name;
                }

                while (await reader.ReadAsync(token))
                {
                    var record = new OrderedDictionary<string, object?>();
                    for (var i = 0; i < names.Length; i++)
                    {
                        record[names[i]] = FromDb(reader.GetValue(i), json[i]);
                    }

                    records.Add(record);
                }

                return records;
            },
            cancellationToken);

    private async Task<T> RunAsync<T>(
        Transaction? tx,
        string sql,
        IReadOnlyList<SqlParameter> parameters,
        Func<SqlCommand, CancellationToken, Task<T>> body,
        CancellationToken cancellationToken)
    {
        try
        {
            return await RunCoreAsync(tx, sql, parameters, body, cancellationToken);
        }
        catch (SqlException e) when (e.Number == FullTextWaitError)
        {
            throw new TimeoutException(e.Message, e);
        }
    }

    private async Task<T> RunCoreAsync<T>(
        Transaction? tx,
        string sql,
        IReadOnlyList<SqlParameter> parameters,
        Func<SqlCommand, CancellationToken, Task<T>> body,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (tx is not null)
        {
            var own = tx as SqlServerTransaction
                ?? throw new InvalidOperationException("The transaction does not belong to the SQL Server driver.");
            await using var command = Command(own.Connection, own.Native, sql, parameters);
            if (!own.Limit.CanBeCanceled)
            {
                return await body(command, cancellationToken);
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, own.Limit);
            return await body(command, linked.Token);
        }

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var connection = await OpenAsync(cancellationToken);
                await using var command = Command(connection, null, sql, parameters);
                return await body(command, cancellationToken);
            }
            catch (SqlException e) when (e.Number == DeadlockVictim && attempt < MaxAttempts)
            {
                // The server ended this statement to free a deadlock, and the statement changed nothing. Run it again.
                await Task.Delay(TimeSpan.FromMilliseconds(20 * attempt), cancellationToken);
            }
        }
    }

    /// <summary>
    /// The time limit in seconds of a statement that waits for the full-text index. The command has the time limit
    /// of the connection string ("Command Timeout") or of <see cref="CommandTimeoutSeconds"/>, and the wait comes on
    /// top of it. A time limit of 0 is no limit and stays 0. A sum above the largest value is the largest value.
    /// </summary>
    internal static int WithWait(int commandTimeout, int waitMilliseconds) =>
        commandTimeout <= 0 || waitMilliseconds <= 0
            ? commandTimeout
            : (int)Math.Min(int.MaxValue, commandTimeout + (((long)waitMilliseconds + 999) / 1000));

    internal SqlCommand Command(SqlConnection connection, SqlTransaction? transaction, string sql, IReadOnlyList<SqlParameter> parameters)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        if (CommandTimeoutSeconds is { } seconds)
        {
            command.CommandTimeout = seconds;
        }

        if (sql.StartsWith(FullTextWaitMark, StringComparison.Ordinal))
        {
            command.CommandTimeout = WithWait(command.CommandTimeout, FullTextWaitMilliseconds);
        }

        foreach (var parameter in parameters)
        {
            // A parameter object belongs to one command. A second attempt after a deadlock needs a copy.
            command.Parameters.Add(parameter.ParameterName is { } && parameter.Direction == ParameterDirection.Input
                ? Clone(parameter)
                : parameter);
        }

        return command;
    }

    private static SqlParameter Clone(SqlParameter p) => new(p.ParameterName, p.SqlDbType, p.Size) { Value = p.Value, Scale = p.Scale };

    // --- parameters ---

    internal static SqlParameter Text(string name, string? value) =>
        new("@" + name, SqlDbType.NVarChar, -1) { Value = (object?)value ?? DBNull.Value };

    /// <summary>A text of at most 4,000 characters. A full-text function takes no <c>nvarchar(max)</c> argument.</summary>
    internal static SqlParameter ShortText(string name, string value) =>
        new("@" + name, SqlDbType.NVarChar, 4000) { Value = value.Length > 4000 ? value[..4000] : value };

    internal static SqlParameter Number(string name, long value) =>
        new("@" + name, SqlDbType.BigInt) { Value = value };

    internal static SqlParameter Real(string name, double value) =>
        new("@" + name, SqlDbType.Float) { Value = value };

    internal static SqlParameter Time(string name, PyDateTime? value) =>
        new("@" + name, SqlDbType.DateTimeOffset) { Scale = 7, Value = value is { } v ? v.ToDateTimeOffset() : DBNull.Value };

    /// <summary>A list or a dictionary of the value model as JSON text.</summary>
    internal static SqlParameter Json(string name, object? value) =>
        new("@" + name, SqlDbType.NVarChar, -1) { Value = value is null ? DBNull.Value : ToJson(value) };

    // --- values ---

    /// <summary>
    /// The JSON text of a value of the value model. A date becomes its ISO text. A number that JSON cannot hold
    /// (<c>NaN</c> or an infinity) throws <see cref="ArgumentException"/>.
    /// </summary>
    internal static string ToJson(object? value) =>
        PyJson.Dumps(Plain(value), ensureAscii: false, compact: true, allowNan: false);

    /// <summary>The ISO text of a date for a JSON parameter. <c>datetimeoffset</c> reads this form.</summary>
    internal static string? Iso(PyDateTime? value) =>
        value is { } v ? v.ToDateTimeOffset().ToString("yyyy-MM-ddTHH:mm:ss.fffffffzzz", CultureInfo.InvariantCulture) : null;

    // PyJson has no rule for a date, a set, or a typed list. This gives it the value model only.
    private static object? Plain(object? value) => value switch
    {
        null or string or bool or long or double => value,
        int i => (long)i,
        float f => (double)f,
        PyDateTime d => d.IsoFormat(),
        OrderedDictionary<string, object?> map => PlainMap(map),
        System.Collections.IDictionary map => PlainMap(map),
        System.Collections.IEnumerable items => PlainList(items),
        _ => value,
    };

    private static OrderedDictionary<string, object?> PlainMap(OrderedDictionary<string, object?> map)
    {
        var result = new OrderedDictionary<string, object?>();
        foreach (var (key, item) in map)
        {
            result[key] = Plain(item);
        }

        return result;
    }

    private static OrderedDictionary<string, object?> PlainMap(System.Collections.IDictionary map)
    {
        var result = new OrderedDictionary<string, object?>();
        foreach (System.Collections.DictionaryEntry entry in map)
        {
            result[Py.Str(entry.Key)] = Plain(entry.Value);
        }

        return result;
    }

    private static List<object?> PlainList(System.Collections.IEnumerable items)
    {
        var result = new List<object?>();
        foreach (var item in items)
        {
            result.Add(Plain(item));
        }

        return result;
    }

    /// <summary>The value of a column that the schema declares as not null.</summary>
    internal static T Required<T>(OrderedDictionary<string, object?> record, string key) =>
        record[key] is T value ? value : throw new InvalidOperationException("The column " + key + " holds no value of the type " + typeof(T).Name);

    private static object? FromDb(object value, bool json) => value switch
    {
        DBNull => null,
        string text when json => PyJson.Loads(text),
        string text => text,
        DateTimeOffset time => PyDateTime.FromDateTimeOffset(time),
        long or double or bool => value,
        int number => (long)number,
        short number => (long)number,
        byte number => (long)number,
        float number => (double)number,
        decimal number => (double)number,
        _ => throw new NotSupportedException("The column type " + value.GetType().FullName + " has no place in the value model"),
    };

    /// <summary>
    /// The JSON text of a vector for a <c>vector</c> column. The column holds 32-bit numbers, so a value is rounded
    /// to a 32-bit number here, where an overflow is visible.
    /// </summary>
    internal static SqlParameter Vector(string name, IReadOnlyList<double>? values)
    {
        if (values is null)
        {
            return new("@" + name, SqlDbType.NVarChar, -1) { Value = DBNull.Value };
        }

        return new("@" + name, SqlDbType.NVarChar, -1) { Value = VectorText(values) };
    }

    internal static string VectorText(IReadOnlyList<double> values)
    {
        var text = new StringBuilder(values.Count * 14);
        text.Append('[');
        for (var i = 0; i < values.Count; i++)
        {
            var single = (float)values[i];
            if (!float.IsFinite(single))
            {
                throw new ArgumentException("An embedding holds a number that a 32-bit vector cannot hold.");
            }

            if (i > 0)
            {
                text.Append(',');
            }

            text.Append(single.ToString("R", CultureInfo.InvariantCulture));
        }

        return text.Append(']').ToString();
    }
}
