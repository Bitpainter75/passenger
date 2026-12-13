using System.Data.Common;
using Passenger.App.Database;
using Passenger.App.Sql;
using Passenger.App.Workspace;
using Passenger.Core;
using Passenger.Sql;
using A = Passenger.App.AppActions;

namespace Passenger.App;

/// <summary>DB Deck's SQL Server tools, beyond what it does for every database, each on the explorer's chosen row through
/// its connection as DB Deck opens it (its tunnel, its sign-in): a table made and changed in a designer, a database
/// backed up to and restored from a file on the server's own disk, and written to and made of a .bacpac here.</summary>
public partial class MainWindow
{
    /// <summary>The database a server's own work runs in where it may not be in the one it works on.</summary>
    private const string SqlMaster = "master";

    private void AddDatabaseSqlServer()
    {
        Sql(A.SqlNewTable, SqlServerWords.NewTable, () => DesignSqlTableAsync(isNew: true), 0, node => SchemaOf(node).Database.Length == 0 ? Refusals.NoSqlDatabase : null, writes: true);
        Sql(A.SqlDesign, SqlServerWords.Design, () => DesignSqlTableAsync(isNew: false), 1, node => node.Kind == DatabaseNodeKind.Table ? null : Refusals.NoDatabaseTable, writes: true);
        Sql(A.SqlBackup, SqlServerWords.Backup, BackUpSqlAsync, 2, node => SchemaOf(node).Database.Length == 0 ? Refusals.NoSqlDatabase : null, writes: false);
        Sql(A.SqlRestore, SqlServerWords.Restore, RestoreSqlAsync, 3, _ => null, writes: true);
        Sql(A.SqlExport, SqlServerWords.Export, ExportBacpacAsync, 4, node => SchemaOf(node).Database.Length == 0 ? Refusals.NoSqlDatabase : null, writes: false);
        Sql(A.SqlImport, SqlServerWords.Import, ImportBacpacAsync, 5, _ => null, writes: true);
    }

    /// <summary>One of the tools, the person's alone, greyed but on a SQL Server's row <paramref name="why"/> lets it run on,
    /// and one that <paramref name="writes"/> on a connection marked read-only.</summary>
    private void Sql(string id, Words title, Func<Task> run, int order, Func<DatabaseNode, Words?> why, bool writes) =>
        actions!.Add(new IdeAction(id, title, ActionGroups.Database, _ => IdeErrors.Observe(run()))
        {
            WhyNot = _ => database?.Busy == true ? Refusals.DatabaseBusy
                : databaseExplorer?.Chosen is not { Source.Kind: DatabaseKind.SqlServer } node ? Refusals.NotSqlServer
                : why(node) ?? (writes && node.Source.Mark == DatabaseMark.ReadOnly ? Refusals.ReadOnlyConnection(node.Source.Named) : null)
                ?? WhyNotOpened(node.Source) ?? (actions!.Work.Of(id) is { } under ? ActionWork.Busy(under) : null)
                ?? (AgentsOwn || Mcp.AgentCall.Current is not null ? Refusals.AsksThePerson : null),
            Menus = [new MenuPlace("Tools/Database", 8, order)],
            Words = ["SQL Server", "T-SQL", "MSSQL", "bak", "bacpac"],
        });

    /// <summary>Opens a connection as DB Deck does for one piece of work on it, closed after.</summary>
    private static async Task<T> OnSqlServerAsync<T>(DatabaseSource source, Func<DbConnection, Task<T>> run, CancellationToken cancel)
    {
        await using DbConnection connection = await DatabaseClient.OpenAsync(source, cancel);
        return await run(connection);
    }

    private static Task OnSqlServerAsync(DatabaseSource source, Func<DbConnection, Task> run, CancellationToken cancel) =>
        OnSqlServerAsync(source, async connection =>
        {
            await run(connection);
            return true;
        }, cancel);

    /// <summary>Asks over a window before a change on a connection marked production, Cancel taking Enter; none to ask elsewhere.</summary>
    private static async Task<bool> MayChangeSqlAsync(Avalonia.Controls.Window over, DatabaseSource source, Words asked, Words yes) =>
        source.Mark != DatabaseMark.Production || await new ConfirmDialog(SqlServerWords.OnProduction, asked, yes) { EnterAgrees = false }.ShowDialog<bool>(over);

    /// <summary>New SQL Table… and Design SQL Table…: the chosen table as read in its designer, or a new one in the chosen
    /// schema, its script run as one change as the dialog's button is pressed; the tree and the table's tabs read it again.</summary>
    private async Task DesignSqlTableAsync(bool isNew)
    {
        if (databaseExplorer?.Chosen is not { } node || database is not { } controller)
        {
            return;
        }
        (string within, string schema) = SchemaOf(node);
        DatabaseSource source = node.Source;
        DatabaseSource opened = source.In(within);
        SqlTableDesign? before = null;
        if (!isNew)
        {
            DatabaseTable table = node.Table!;
            before = await controller.ReadAsync(source, SqlServerWords.ReadingTable(table.ToString()),
                cancel => OnSqlServerAsync(opened, connection => SqlServerTools.DesignAsync(connection, table.Schema, table.Name, cancel), cancel));
            if (before is null)
            {
                return;
            }
        }
        SqlTableDialog dialog = new(before, schema, async (designer, statements) =>
        {
            string named = $"{schema}.{designer.TableName.Trim()}";
            if (!await MayChangeSqlAsync(designer, source, SqlServerWords.DesignOnProduction(source.Named, named), isNew ? SqlServerWords.Create : SqlServerWords.Apply))
            {
                return DatabaseWords.OperationStopped;
            }
            return await controller.WorkAsync(isNew ? A.SqlNewTable : A.SqlDesign, opened, SqlServerWords.Changing(named),
                (_, cancel) => OnSqlServerAsync(opened, connection => SqlServerTools.ChangeAsync(connection, statements, cancel), cancel),
                isNew ? SqlServerWords.TableMade(named) : SqlServerWords.TableChanged(named));
        });
        if (!await dialog.ShowDialog<bool>(this))
        {
            return;
        }
        await DatabaseExplorer.ReadAgainAsync(source, within);
        foreach (DatabaseTableTab tab in Editors.TabDocuments.Select(d => d.DatabaseTable).OfType<DatabaseTableTab>()
            .Where(t => node.Table is { } shown && t.Matches(source, within, shown) && t.Edits.IsEmpty).ToList())
        {
            await tab.ReadAgainAsync();
        }
    }

    /// <summary>The database and the file the person names in a dialog; null where they cancelled.</summary>
    private async Task<(string Database, string File)?> AskSqlFileAsync(SqlFileDialog dialog) =>
        await dialog.ShowDialog<bool>(this) ? (dialog.Database, dialog.File) : null;

    /// <summary>The folder a server keeps its backups in, offered in the file dialogs; null where the read failed, said.</summary>
    private static Task<string?> BackupFolderAsync(DatabaseController controller, DatabaseSource source) =>
        controller.ReadAsync(source, SqlServerWords.ReadingBackupFolder, cancel =>
            OnSqlServerAsync(source.In(SqlMaster), connection => SqlServerTools.BackupFolderAsync(connection, cancel), cancel));

    private async Task BackUpSqlAsync()
    {
        if (databaseExplorer?.Chosen is not { } node || database is not { } controller)
        {
            return;
        }
        DatabaseSource source = node.Source;
        string within = SchemaOf(node).Database;
        if (await BackupFolderAsync(controller, source) is { } folder
            && await AskSqlFileAsync(new SqlFileDialog(SqlServerWords.BackUpTitle(within), SqlServerWords.BackUpAbout, SqlServerWords.BackUpButton,
                within, names: false, $"{folder}{within}.bak", local: null)) is { } asked)
        {
            SayRefused(await controller.WorkAsync(A.SqlBackup, source, SqlServerWords.BackingUp, (said, cancel) =>
                OnSqlServerAsync(source.In(SqlMaster), connection => SqlServerTools.BackupAsync(connection, within, asked.File, said, cancel), cancel),
                SqlServerWords.BackedUp(within, asked.File)));
        }
    }

    private async Task RestoreSqlAsync()
    {
        if (databaseExplorer?.Chosen is not { } node || database is not { } controller)
        {
            return;
        }
        DatabaseSource source = node.Source;
        string named = node.Database;
        if (await BackupFolderAsync(controller, source) is { } folder
            && await AskSqlFileAsync(new SqlFileDialog(SqlServerWords.RestoreTitle, SqlServerWords.RestoreAbout, SqlServerWords.RestoreButton,
                named, names: true, $"{folder}{(named.Length > 0 ? named : "Database")}.bak", local: null)) is { } asked
            && await MayChangeSqlAsync(this, source, SqlServerWords.RestoreOnProduction(source.Named, asked.Database), SqlServerWords.RestoreButton))
        {
            await MakeSqlDatabaseAsync(controller, source, await controller.WorkAsync(A.SqlRestore, source, SqlServerWords.Restoring, (said, cancel) =>
                OnSqlServerAsync(source.In(SqlMaster), connection => SqlServerTools.RestoreAsync(connection, asked.Database, asked.File, said, cancel), cancel),
                SqlServerWords.Restored(asked.Database)));
        }
    }

    private async Task ExportBacpacAsync()
    {
        if (databaseExplorer?.Chosen is not { } node || database is not { } controller)
        {
            return;
        }
        string within = SchemaOf(node).Database;
        DatabaseSource source = node.Source.In(within);
        string offered = Path.Combine(session.Folder ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), $"{FileNames.Safe(within)}.bacpac");
        if (await AskSqlFileAsync(new SqlFileDialog(SqlServerWords.ExportTitle(within), SqlServerWords.ExportAbout, SqlServerWords.ExportButton,
            within, names: false, offered, local: false)) is { } asked)
        {
            SayRefused(await controller.WorkAsync(A.SqlExport, source, SqlServerWords.Exporting, async (said, cancel) =>
            {
                (string connection, string? token) = await DatabaseClient.SqlServerReachedAsync(source, cancel);
                SqlServerTools.Export(connection, token, within, asked.File, said, cancel);
            }, SqlServerWords.Exported(within, Path.GetFileName(asked.File))));
        }
    }

    private async Task ImportBacpacAsync()
    {
        if (databaseExplorer?.Chosen is not { } node || database is not { } controller)
        {
            return;
        }
        DatabaseSource source = node.Source;
        if (await AskSqlFileAsync(new SqlFileDialog(SqlServerWords.ImportTitle, SqlServerWords.ImportAbout, SqlServerWords.ImportButton,
                string.Empty, names: true, string.Empty, local: true)) is { } asked
            && await MayChangeSqlAsync(this, source, SqlServerWords.RestoreOnProduction(source.Named, asked.Database), SqlServerWords.ImportButton))
        {
            await MakeSqlDatabaseAsync(controller, source, await controller.WorkAsync(A.SqlImport, source, SqlServerWords.Importing, async (said, cancel) =>
            {
                (string connection, string? token) = await DatabaseClient.SqlServerReachedAsync(source.In(SqlMaster), cancel);
                SqlServerTools.Import(connection, token, asked.Database, asked.File, said, cancel);
            }, SqlServerWords.Imported(Path.GetFileName(asked.File), asked.Database)));
        }
    }

    /// <summary>A database made or replaced on a server: why it was not said, else the server's databases read again.</summary>
    private async Task MakeSqlDatabaseAsync(DatabaseController controller, DatabaseSource source, Words? refused)
    {
        if (refused is not null)
        {
            Refuse(refused);
            return;
        }
        DatabaseExplorer.Forget(source);
        if (DatabaseExplorer.Rows.FirstOrDefault(r => r.Kind == DatabaseNodeKind.Connection && r.Source.Id == source.Id) is { } root && !controller.Busy)
        {
            await DatabaseExplorer.ToggleAsync(root);
        }
    }

    private void SayRefused(Words? refused)
    {
        if (refused is not null)
        {
            Refuse(refused);
        }
    }
}
