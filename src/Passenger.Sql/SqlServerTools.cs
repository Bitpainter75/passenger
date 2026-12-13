using System.Data.Common;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.SqlServer.Dac;
using Passenger.Core;

namespace Passenger.Sql;

/// <summary>What DB Deck does on a SQL Server beyond what it does on every database: a table's design read and changed, a
/// database backed up to and restored from a file on the server's own disk, and written to and made of a .bacpac on this
/// machine. Each works on a connection DB Deck opened, or for a package on its connection string, and tells what the
/// server says as it goes. What the server refuses is its own exception; what Passenger or the package's framework
/// refuses a <see cref="RefusedOperationException"/>. Any thread.</summary>
public static class SqlServerTools
{
    /// <summary>On Windows the client's managed networking, as on every other system: its native one is a library under
    /// Microsoft's own terms, which Passenger does not carry. Before the client's first use.</summary>
    static SqlServerTools() => AppContext.SetSwitch("Switch.Microsoft.Data.SqlClient.UseManagedNetworkingOnWindows", true);

    private static async Task<List<T>> ReadAsync<T>(DbConnection connection, string query, Func<DbDataReader, T> row, CancellationToken cancel, params (string Name, string Value)[] given)
    {
        await using DbCommand command = connection.CreateCommand();
        command.CommandText = query;
        foreach ((string name, string value) in given)
        {
            command.Parameters.Add(new SqlParameter(name, value));
        }
        List<T> rows = [];
        await using DbDataReader reader = await command.ExecuteReaderAsync(cancel).ConfigureAwait(false);
        while (await reader.ReadAsync(cancel).ConfigureAwait(false))
        {
            rows.Add(row(reader));
        }
        return rows;
    }

    /// <summary>Runs a statement however long it takes.</summary>
    private static async Task RunAsync(DbConnection connection, string statement, CancellationToken cancel, DbTransaction? within = null)
    {
        await using DbCommand command = connection.CreateCommand();
        command.CommandText = statement;
        command.CommandTimeout = 0;
        command.Transaction = within;
        await command.ExecuteNonQueryAsync(cancel).ConfigureAwait(false);
    }

    /// <summary>A table's columns as its designer takes them, with its key and their constraints' names.</summary>
    public static async Task<SqlTableDesign> DesignAsync(DbConnection connection, string schema, string table, CancellationToken cancel)
    {
        const string Query = """
            SELECT c.name, t.name, c.max_length, c.precision, c.scale, c.is_nullable, c.is_identity, c.is_computed, d.definition, d.name,
                   CASE WHEN ic.column_id IS NULL THEN 0 ELSE 1 END, k.name
            FROM sys.columns c
            JOIN sys.types t ON t.user_type_id = c.user_type_id
            LEFT JOIN sys.default_constraints d ON d.parent_object_id = c.object_id AND d.parent_column_id = c.column_id
            LEFT JOIN sys.key_constraints k ON k.parent_object_id = c.object_id AND k.type = 'PK'
            LEFT JOIN sys.index_columns ic ON ic.object_id = c.object_id AND ic.index_id = k.unique_index_id AND ic.column_id = c.column_id
            WHERE c.object_id = OBJECT_ID(@name)
            ORDER BY c.column_id
            """;
        string? key = null;
        List<SqlColumn> columns = await ReadAsync(connection, Query, r =>
        {
            key ??= r.IsDBNull(11) ? null : r.GetString(11);
            return new SqlColumn(r.GetString(0), SqlTypes.Written(r.GetString(1), r.GetInt16(2), r.GetByte(3), r.GetByte(4)), r.GetBoolean(5), r.GetBoolean(6), r.GetInt32(10) == 1,
                r.IsDBNull(8) ? null : SqlScripts.Bare(r.GetString(8)))
            {
                DefaultConstraint = r.IsDBNull(9) ? null : r.GetString(9),
            };
        }, cancel, ("@name", SqlScripts.Name(schema, table))).ConfigureAwait(false);
        return new SqlTableDesign(schema, table, columns) { KeyConstraint = key };
    }

    /// <summary>Runs a design's statements as one change: all of them, or on a failure none.</summary>
    public static async Task ChangeAsync(DbConnection connection, IReadOnlyList<string> statements, CancellationToken cancel)
    {
        await using DbTransaction change = await connection.BeginTransactionAsync(cancel).ConfigureAwait(false);
        foreach (string statement in statements)
        {
            await RunAsync(connection, statement, cancel, change).ConfigureAwait(false);
        }
        await change.CommitAsync(cancel).ConfigureAwait(false);
    }

    private static async Task<string> SettingAsync(DbConnection connection, string property, CancellationToken cancel) =>
        (await ReadAsync(connection, "SELECT CAST(SERVERPROPERTY(@property) AS nvarchar(4000))", r => r.IsDBNull(0) ? string.Empty : r.GetString(0), cancel, ("@property", property))
            .ConfigureAwait(false)).FirstOrDefault() ?? string.Empty;

    /// <summary>The folder on the server's own disk where it keeps backups, ending in its separator; empty where it says none.</summary>
    public static async Task<string> BackupFolderAsync(DbConnection connection, CancellationToken cancel) =>
        SqlScripts.In(await SettingAsync(connection, "InstanceDefaultBackupPath", cancel).ConfigureAwait(false));

    /// <summary>Tells each thing the server says beside its rows, a backup's progress, while the connection is open.</summary>
    private static void Hear(DbConnection connection, Action<string> said)
    {
        if (connection is SqlConnection sql)
        {
            sql.InfoMessage += (_, told) => said(told.Message);
        }
    }

    /// <summary>Backs a database up to a file on the server's own disk (<see cref="SqlScripts.Backup"/>).</summary>
    public static Task BackupAsync(DbConnection connection, string database, string file, Action<string> said, CancellationToken cancel)
    {
        Hear(connection, said);
        return RunAsync(connection, SqlScripts.Backup(database, file), cancel);
    }

    /// <summary>Restores a database from a backup on the server's own disk (<see cref="SqlScripts.Restore"/>), over the one
    /// of its name, on a connection to another database: the backup's files are read first and each given a place in the
    /// server's folders. Everyone is let in again whatever became of it, a failed or stopped restore told all the same.</summary>
    public static async Task RestoreAsync(DbConnection connection, string database, string file, Action<string> said, CancellationToken cancel)
    {
        Hear(connection, said);
        List<(string Logical, bool IsLog)> files = await ReadAsync(connection, $"RESTORE FILELISTONLY FROM DISK = {SqlScripts.Literal(file)}",
            r => (r.GetString(0), r.GetString(2).Trim() == "L"), cancel).ConfigureAwait(false);
        string data = await SettingAsync(connection, "InstanceDefaultDataPath", cancel).ConfigureAwait(false);
        string log = await SettingAsync(connection, "InstanceDefaultLogPath", cancel).ConfigureAwait(false);
        SqlRestore script = SqlScripts.Restore(database, file, files, data, log.Length > 0 ? log : data);
        await RunAsync(connection, script.Alone, cancel).ConfigureAwait(false);
        try
        {
            await RunAsync(connection, script.Restored, cancel).ConfigureAwait(false);
        }
        catch (Exception failed) when (failed is DbException or InvalidOperationException or OperationCanceledException)
        {
            try
            {
                await RunAsync(connection, script.Everyone, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception shut) when (shut is DbException or InvalidOperationException)
            {
                said(shut.Message);
            }
            throw;
        }
        await RunAsync(connection, script.Everyone, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>Writes a database, its schema and its rows, to a .bacpac on this machine.</summary>
    /// <param name="token">An Entra ID access token the connection signs in with, or null where its string does.</param>
    public static void Export(string connection, string? token, string database, string file, Action<string> said, CancellationToken cancel) =>
        Package(connection, token, said, services => services.ExportBacpac(file, database, cancellationToken: cancel), cancel);

    /// <summary>Makes a new database of a .bacpac on this machine.</summary>
    /// <inheritdoc cref="Export" path="/param"/>
    public static void Import(string connection, string? token, string database, string file, Action<string> said, CancellationToken cancel) =>
        Package(connection, token, said, services =>
        {
            using BacPackage package = BacPackage.Load(file);
            services.ImportBacpac(package, database, cancel);
        }, cancel);

    /// <summary>A step of Microsoft's own framework for packages (DacFx), which works on the calling thread, a failure
    /// refused in the framework's words: its own, then each error it told beneath.</summary>
    private static void Package(string connection, string? token, Action<string> said, Action<DacServices> work, CancellationToken cancel)
    {
        List<string> errors = [];
        // The framework speaks the machine's language unless told: English, as the server's own messages are.
        CultureInfo spoken = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
        try
        {
            // The framework sends its maker usage data unless this is in the environment.
            OwnEnvironment.Set("DACFX_TELEMETRY_OPTOUT", "1");
            DacServices services = token is null ? new DacServices(connection) : new DacServices(connection, new Token(token));
            services.Message += (_, told) =>
            {
                if (told.Message.MessageType == DacMessageType.Error)
                {
                    lock (errors)
                    {
                        errors.Add(told.Message.Message);
                    }
                }
                said(told.Message.Message);
            };
            work(services);
        }
        catch (DacServicesException) when (cancel.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancel);
        }
        catch (DacServicesException failed)
        {
            lock (errors)
            {
                // What the framework told as it failed is not said twice.
                for (Exception? why = failed; why is not null; why = why.InnerException)
                {
                    if (!errors.Any(e => why.Message.Contains(e, StringComparison.Ordinal)))
                    {
                        errors.Insert(0, why.Message.Trim());
                    }
                }
                throw new RefusedOperationException(Words.Verbatim(string.Join(' ', errors)), failed);
            }
        }
        finally
        {
            CultureInfo.CurrentUICulture = spoken;
        }
    }

    /// <summary>The access token a connection signs in with, as the framework asks for one.</summary>
    private sealed class Token(string token) : IUniversalAuthProvider
    {
        public string GetValidAccessToken() => token;
    }
}
