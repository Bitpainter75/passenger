using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Passenger.Core;
using Passenger.Editor;

namespace Passenger.App.Sql;

/// <summary>Where a database's backup or package is, and of which database: the server's own path for a .bak, which
/// BACKUP and RESTORE read on the server's disk and no panel of this machine can pick, or a .bacpac here, picked in the
/// system's panel. Its button closes with the two; the work itself is the window's.</summary>
public sealed class SqlFileDialog : IdeWindow
{
    private readonly TextBox database = new();
    private readonly TextBox file = new();
    private readonly Button ok;

    /// <param name="names">Whether the database's name is the person's to give (a restore's, an import's target).</param>
    /// <param name="local">For a file on this machine: true to pick one to read, false one to write; null for a server's path.</param>
    public SqlFileDialog(Words title, Words about, Words does, string databaseName, bool names, string path, bool? local)
    {
        FormRows.Scope(this);
        ShownWords.SetTitle(this, title);
        DialogWidths.Fix(this, DialogWidths.Form);
        ok = DialogFooter.Default(does);
        ok.Name = "SqlFileOk";
        ok.Click += (_, _) => Close(true);
        TypedText.Set(database, databaseName);
        database.IsReadOnly = !names;
        TypedText.Set(file, path);
        TypedText.Hear(database, Paint);
        TypedText.Hear(file, Paint);
        Control field = file;
        if (local is { } reads)
        {
            field = BrowseRow.Of(file, () => BrowseAsync(reads));
        }
        StackPanel fields = new() { Spacing = Gaps.Wide, Children = { FormRows.Of(SqlServerWords.Database, database), FormRows.Of(local is null ? SqlServerWords.FileOnServer : SqlServerWords.File, field) } };
        Content = DialogFooter.Headed(title, new WrappingWords { Classes = { StyleClasses.Muted, StyleClasses.Caption }, [ShownWords.TextProperty] = about }, fields,
            DialogFooter.OkCancel(ok, () => Close(false)));
        Opened += (_, _) => (names ? database : file).Focus();
        Paint();
    }

    /// <summary>The database named.</summary>
    public string Database
    {
        get => (database.Text ?? string.Empty).Trim();
        set => database.Text = value;
    }

    /// <summary>The file named.</summary>
    public string File
    {
        get => (file.Text ?? string.Empty).Trim();
        set => file.Text = value;
    }

    private void Paint() => ToolButtons.Grey(ok, Database.Length == 0 ? SqlServerWords.NoDatabaseNamed : File.Length == 0 ? SqlServerWords.NoFileNamed : null);

    private async Task BrowseAsync(bool reads)
    {
        FilePickerFileType packages = Pickers.Type(SqlServerWords.Packages, ["*.bacpac"]);
        Words title = ShownWords.Of(this, TitleProperty) ?? SqlServerWords.File;
        string? picked = reads ? await Pickers.FileAsync(this, title, types: [packages, FilePickerFileTypes.All]) : await Pickers.SaveAsync(this, title, Database, "bacpac", packages);
        if (picked is not null)
        {
            TypedText.Set(file, picked);
        }
    }
}
