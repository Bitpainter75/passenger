using Passenger.App.Sql;
using Passenger.Core;
using A = Passenger.App.AppActions;

namespace Passenger.App;

/// <summary>The SQL Server window: the servers the person connects to (kept in the store, never a password), what each
/// holds, a script run on one and its results, a table's rows opened and written, and a table or view made, changed and
/// dropped, a database backed up and restored (<see cref="SqlServerView"/>). Its view is built as it is first shown or as one of its actions is asked for;
/// a connection lasts while the window does.</summary>
public partial class MainWindow
{
    private SqlServerView? sqlView;

    /// <summary>The SQL Server window's view, built as it is first shown or asked for.</summary>
    public SqlServerView SqlServerWindow => sqlView ?? (SqlServerView)Dock[ToolWindowIds.SqlServer].Content;

    private void AddSqlServer()
    {
        Dock.Add(new Docking.ToolWindow(ToolWindowIds.SqlServer, SqlWindowWords.SqlServer, IconKeys.SqlServer, () =>
        {
            SqlServerView view = sqlView = new SqlServerView(
                () => state?.SqlServers.Value ?? new SqlServersState(),
                change =>
                {
                    if (state is { } store)
                    {
                        store.SqlServers.Set(change(store.SqlServers.Value));
                    }
                },
                action => Request(action), said => Say(said), work, this);
            ActionButtons.ShowMarked(view, actions!);
            return view;
        }, Docking.ToolAnchor.BottomLeft)
        {
            Action = A.ShowSqlServer,
            Serves = ToolWindowServes.EveryFolder,
            Menus = [new MenuPlace("Tools", 0, 11)],
        });
        Sql(A.SqlConnect, SqlWindowWords.Connect, view => view.ConnectAsync(), 0, 0, shows: true);
        Sql(A.SqlDisconnect, SqlWindowWords.Disconnect, view =>
        {
            view.Disconnect();
            return Task.CompletedTask;
        }, 0, 1);
        Sql(A.SqlForget, SqlWindowWords.Forget, view =>
        {
            view.Forget();
            return Task.CompletedTask;
        }, 0, 2);
        Sql(A.SqlRefresh, SqlWindowWords.Refresh, view => view.RefreshAsync(), 0, 3);
        Sql(A.SqlExecute, SqlWindowWords.Execute, view => view.ExecuteAsync(), 1, 0);
        Sql(A.SqlStop, SqlWindowWords.StopScript, view =>
        {
            view.Stop();
            return Task.CompletedTask;
        }, 1, 1);
        Sql(A.SqlOpenData, SqlWindowWords.OpenRows, view => view.OpenDataAsync(), 2, 0);
        Sql(A.SqlNewTable, SqlWindowWords.NewTable, view => view.DesignAsync(isNew: true), 2, 1);
        Sql(A.SqlNewView, SqlWindowWords.NewView, view =>
        {
            view.NewView();
            return Task.CompletedTask;
        }, 2, 2);
        Sql(A.SqlDesign, SqlWindowWords.Design, view => view.DesignAsync(isNew: false), 2, 3);
        Sql(A.SqlDrop, SqlWindowWords.Drop, view => view.DropAsync(), 2, 4);
        Sql(A.SqlBackup, SqlWindowWords.Backup, view => view.BackupAsync(), 3, 0);
        Sql(A.SqlRestore, SqlWindowWords.Restore, view => view.RestoreAsync(), 3, 1);
        Sql(A.SqlExport, SqlWindowWords.Export, view => view.ExportAsync(), 3, 2);
        Sql(A.SqlImport, SqlWindowWords.Import, view => view.ImportAsync(), 3, 3);
    }

    /// <summary>One of the SQL Server window's actions: run on its view, refused in the view's words, listed under Tools.</summary>
    private void Sql(string id, Words title, Func<SqlServerView, Task> run, int group, int order, bool shows = false) =>
        actions!.Add(new IdeAction(id, title, SqlWindowWords.SqlServer, _ =>
        {
            if (shows && !Dock.IsShown(ToolWindowIds.SqlServer))
            {
                ShowToolWindow(ToolWindowIds.SqlServer);
            }
            IdeErrors.Observe(run(SqlServerWindow));
        })
        {
            WhyNot = _ => shows ? null : sqlView is null ? SqlWindowWords.NotOpened : sqlView.WhyNot(id),
            Menus = [new MenuPlace("Tools/SQL Server", group, order)],
            Words = ["Database", "T-SQL", "MSSQL"],
        });
}
