using Avalonia.Headless.XUnit;
using Microsoft.Data.SqlClient;
using Passenger.App;
using Passenger.App.Database;
using Passenger.App.Sql;
using Passenger.Sql;

namespace Passenger.Tests;

/// <summary>DB Deck's SQL Server tools, driven through their actions and dialogs as a person drives them: refused in words
/// off a SQL Server's row and on one marked read-only; and against a server a table made and changed in its designer, the
/// database exported to a .bacpac and imported, backed up and restored. The server's step pulls no image, so it skips
/// saying so where none is named: MSSQL_TEST_SERVER its address ("127.0.0.1,14333") and MSSQL_SA_PASSWORD its sa login's
/// password. The T-SQL itself is held by the unit tests (SqlScriptsTests).</summary>
public class DatabaseSqlServerTests
{
    private const string NoServer = "Needs a SQL Server to talk to, which no test pulls or starts: name one in MSSQL_TEST_SERVER (its address) and MSSQL_SA_PASSWORD (its sa password)";

    private static readonly string[] Tools = [AppActions.SqlNewTable, AppActions.SqlDesign, AppActions.SqlBackup, AppActions.SqlRestore, AppActions.SqlExport, AppActions.SqlImport];

    [AvaloniaFact]
    public void A_SQL_Servers_tools_run_only_on_its_rows_and_change_nothing_on_a_read_only_one() => InFolder((window, folder) =>
    {
        DatabaseServersTests.MadeByHand(window, DatabaseKind.Sqlite, "Lite", $"Data Source={Path.Combine(folder, "shop.db")}");
        DatabaseServersTests.MadeByHand(window, DatabaseKind.SqlServer, "Server", "Server=127.0.0.1,1;User ID=sa;Encrypt=False;Connect Timeout=1");
        Choose(window, DatabaseNodeKind.Connection, "Lite");
        Assert.All(Tools, tool => Assert.Equal(Refusals.NotSqlServer.English, Why(window, tool)));

        Choose(window, DatabaseNodeKind.Connection, "Server");
        Assert.All((string[])[AppActions.SqlNewTable, AppActions.SqlBackup, AppActions.SqlExport], tool => Assert.Equal(Refusals.NoSqlDatabase.English, Why(window, tool)));
        Assert.Null(Why(window, AppActions.SqlRestore));
        window.Database.SetMark(window.Database.Sources.Single(s => s.Name == "Server"), DatabaseMark.ReadOnly);
        Assert.All((string[])[AppActions.SqlRestore, AppActions.SqlImport], tool => Assert.Equal(Refusals.ReadOnlyConnection("Server").English, Why(window, tool)));
    });

    [AvaloniaFact]
    public void A_table_is_designed_and_its_database_packaged_backed_up_and_restored_on_a_server()
    {
        string? address = Environment.GetEnvironmentVariable("MSSQL_TEST_SERVER");
        string? password = Environment.GetEnvironmentVariable("MSSQL_SA_PASSWORD");
        Assert.SkipWhen(string.IsNullOrEmpty(address) || string.IsNullOrEmpty(password), NoServer);
        string database = $"PassengerTest{Guid.NewGuid():N}";
        string connection = new SqlConnectionStringBuilder { DataSource = address, UserID = "sa", Password = password, TrustServerCertificate = true, Pooling = false }.ConnectionString;
        Execute(connection, $"CREATE DATABASE [{database}]");
        try
        {
            InFolder((window, folder) =>
            {
                DatabaseServersTests.MadeByHand(window, DatabaseKind.SqlServer, "Server", connection);
                Open(window, DatabaseNodeKind.Connection, "Server");

                Choose(window, DatabaseNodeKind.Database, database);
                SqlTableDialog made = Asked<SqlTableDialog>(window, AppActions.SqlNewTable);
                made.TableName = "Customer";
                made.Design([new(null, new SqlColumn("Id", "int", Nullable: false, Identity: true, PrimaryKey: true)), new(null, new SqlColumn("Name", "nvarchar(50)", Nullable: false))]);
                Assert.Contains("CREATE TABLE [dbo].[Customer]", made.Script);
                Apply(window, made);
                Execute(connection, $"INSERT INTO [{database}].dbo.Customer (Name) VALUES (N'Ada')");

                Open(window, DatabaseNodeKind.Database, database);
                Open(window, DatabaseNodeKind.Schema, "dbo");
                Open(window, DatabaseNodeKind.Group, "Tables");
                Choose(window, DatabaseNodeKind.Table, "Customer");
                SqlTableDialog changed = Asked<SqlTableDialog>(window, AppActions.SqlDesign);
                Assert.Equal(["Id", "Name"], changed.Edits.Select(e => e.Was));
                changed.Design([.. changed.Edits.Select(e => e.Was == "Name" ? e with { Now = e.Now with { Name = "FullName", Type = "nvarchar(80)" } } : e)]);
                Apply(window, changed);
                Assert.Equal("Ada", Said(connection, $"SELECT FullName FROM [{database}].dbo.Customer"));

                // A design the server refuses is said in the designer, which stays open, and changes nothing.
                Choose(window, DatabaseNodeKind.Table, "Customer");
                SqlTableDialog refused = Asked<SqlTableDialog>(window, AppActions.SqlDesign);
                refused.Design([.. refused.Edits, new(null, new SqlColumn("Extra", "int")), new(null, new SqlColumn("Bad", "nosuchtype"))]);
                Ui.Await(refused.ApplyAsync(), "the design refused");
                Assert.True(refused.IsVisible, "The designer closed on a design the server refused");
                Assert.Contains("nosuchtype", refused.Problem);
                refused.Close(false);
                Assert.Equal("", Said(connection, $"SELECT COL_LENGTH('[{database}].dbo.Customer', 'Extra')"));

                string package = Path.Combine(folder, "shop.bacpac");
                Choose(window, DatabaseNodeKind.Database, database);
                RunOnFile(window, AppActions.SqlExport, "Export", null, package);
                Assert.True(File.Exists(package), "Export to BACPAC wrote no file");
                RunOnFile(window, AppActions.SqlImport, "Import", database + "Imported", package);
                Assert.Equal("Ada", Said(connection, $"SELECT FullName FROM [{database}Imported].dbo.Customer"));

                Choose(window, DatabaseNodeKind.Database, database);
                RunOnFile(window, AppActions.SqlBackup, "Back Up", null, null);
                Execute(connection, $"DELETE FROM [{database}].dbo.Customer");
                Choose(window, DatabaseNodeKind.Database, database);
                RunOnFile(window, AppActions.SqlRestore, "Restore", null, null);
                Assert.Equal("Ada", Said(connection, $"SELECT FullName FROM [{database}].dbo.Customer"));
                Assert.Equal("MULTI_USER", Said(connection, $"SELECT user_access_desc FROM sys.databases WHERE name = '{database}'"));
                Choose(window, DatabaseNodeKind.Database, database);
                RunOnFile(window, AppActions.SqlRestore, "Restore", database + "Restored", null);
                Choose(window, DatabaseNodeKind.Database, database + "Restored");
            });
        }
        finally
        {
            foreach (string made in (string[])[database, database + "Imported", database + "Restored"])
            {
                Execute(connection, $"IF DB_ID('{made}') IS NOT NULL BEGIN ALTER DATABASE [{made}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{made}] END");
            }
        }
    }

    private static void InFolder(Action<MainWindow, string> test)
    {
        string folder = TestFolders.Create("sql-");
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "no code here\n");
        MainWindow window = Ui.OpenFolder(folder, languageServer: false);
        try
        {
            window.ShowToolWindow(ToolWindowIds.Database);
            Ui.WaitFor(() => window.Database is { Discovered: true, Busy: false }, "the folder's connections found");
            test(window, folder);
        }
        finally
        {
            window.Close();
            TestFolders.Delete(folder);
        }
    }

    private static string? Why(MainWindow window, string action) => window.Actions.WhyNot(action, window.Actions.Context())?.English;

    private static DatabaseNode Row(MainWindow window, DatabaseNodeKind kind, string title)
    {
        Ui.WaitFor(() => !window.Database.Busy && window.DatabaseExplorer.Rows.Any(r => r.Kind == kind && r.Title == title),
            () => $"the {kind} {title} in DB Deck, which lists [{string.Join(" | ", window.DatabaseExplorer.Rows.Select(r => r.Title))}] and says: {window.Database.Said.English}", TimeSpan.FromMinutes(1));
        return window.DatabaseExplorer.Rows.First(r => r.Kind == kind && r.Title == title);
    }

    private static void Choose(MainWindow window, DatabaseNodeKind kind, string title) => window.DatabaseExplorer.Choose(Row(window, kind, title));

    private static void Open(MainWindow window, DatabaseNodeKind kind, string title)
    {
        DatabaseNode row = Row(window, kind, title);
        if (!row.IsExpanded)
        {
            Ui.Await(window.DatabaseExplorer.ToggleAsync(row), $"{title} opened");
        }
    }

    /// <summary>Runs an action on the chosen row and answers the dialog it opens.</summary>
    private static T Asked<T>(MainWindow window, string action)
        where T : IdeWindow
    {
        Assert.True(window.Perform(action), $"{action} did not run: {Why(window, action)}");
        Ui.WaitFor(() => window.OwnedWindows.OfType<T>().Any(d => d.IsVisible), () => $"the dialog of {action}; DB Deck says: {window.Database.Said.English}", TimeSpan.FromMinutes(1));
        return window.OwnedWindows.OfType<T>().Single(d => d.IsVisible);
    }

    private static void Apply(MainWindow window, SqlTableDialog dialog)
    {
        Ui.Await(dialog.ApplyAsync(), "the design run");
        Ui.WaitFor(() => !dialog.IsVisible && !window.Database.Busy, () => $"the design taken, where the designer says: {dialog.Problem}", TimeSpan.FromMinutes(1));
    }

    /// <summary>Runs a tool to its end through its file dialog, the database and file given written in it, else as offered.</summary>
    private static void RunOnFile(MainWindow window, string action, string button, string? database, string? file)
    {
        SqlFileDialog dialog = Asked<SqlFileDialog>(window, action);
        dialog.Database = database ?? dialog.Database;
        dialog.File = file ?? dialog.File;
        (bool Succeeded, string Said)? came = null;
        void Hear(object? _, (bool Succeeded, Passenger.Core.Words Said) told) => came ??= (told.Succeeded, told.Said.English);
        window.Actions.Work.Told += Hear;
        Ui.ClickButton(dialog, button);
        Ui.WaitFor(() => came is not null && !window.Database.Busy, () => $"{action} to end; it is at: {window.Actions.Work.Of(action)?.Stage.English}", TimeSpan.FromMinutes(3));
        window.Actions.Work.Told -= Hear;
        Assert.True(came!.Value.Succeeded, $"{action} failed: {came.Value.Said}");
    }

    private static void Execute(string connection, string statement) => Said(connection, statement);

    private static string Said(string connection, string query)
    {
        using SqlConnection open = new(connection);
        open.Open();
        using SqlCommand command = new(query, open) { CommandTimeout = 120 };
        return command.ExecuteScalar()?.ToString() ?? string.Empty;
    }
}
