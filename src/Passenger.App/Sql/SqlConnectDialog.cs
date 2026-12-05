using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Sql;

namespace Passenger.App.Sql;

/// <summary>Connect to SQL Server: the server's address as its tools take one, a name for it in the window, how to
/// sign in, the login's user and password, and whether a certificate no authority signed is trusted, as a development
/// server's needs. Connect tries it while the dialog stays, saying the server's own words where it fails, and closes
/// once connected. The password goes to the connection alone and is kept in no file.</summary>
public sealed class SqlConnectDialog : IdeWindow
{
    private readonly Func<SqlConnectionInfo, string?, Task<Words?>> connect;
    private readonly TextBox server = new() { [ShownWords.PlaceholderTextProperty] = SqlWindowWords.ServerPlaceholder };
    private readonly TextBox name = new() { [ShownWords.PlaceholderTextProperty] = SqlWindowWords.NamePlaceholder };
    private readonly FormDropDown signIn = new() { ItemsSource = DropDown.Choices([SqlWindowWords.Login, SqlWindowWords.Integrated]) };
    private readonly TextBox user = new();
    private readonly TextBox password = new() { PasswordChar = '•' };
    private readonly CheckBox trust = new() { [ShownWords.ContentProperty] = SqlWindowWords.TrustCertificate };
    private readonly WrappingWords problem = new() { Classes = { StyleClasses.Error }, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button ok = DialogFooter.Default(SqlWindowWords.ConnectButton);
    private bool connecting;

    /// <param name="before">The server to connect to again, its password alone to give; null for a new one.</param>
    /// <param name="connect">Connects, answering null once connected, else why not.</param>
    public SqlConnectDialog(SqlConnectionInfo? before, Func<SqlConnectionInfo, string?, Task<Words?>> connect)
    {
        this.connect = connect;
        ok.Name = "SqlConnectOk";
        trust.Name = "SqlTrust";
        FormRows.Scope(this);
        ShownWords.SetTitle(this, SqlWindowWords.ConnectTitle);
        DialogWidths.Fix(this, DialogWidths.Question);
        TypedText.Set(server, before?.Server ?? string.Empty);
        TypedText.Set(name, before?.Name ?? string.Empty);
        TypedText.Set(user, before?.User ?? string.Empty);
        trust.IsChecked = before?.TrustCertificate ?? false;
        signIn.SelectedIndex = before?.SignIn == SqlSignIn.Integrated ? 1 : 0;
        Grid userRow = FormRows.Of(SqlWindowWords.User, user);
        Grid passwordRow = FormRows.Of(SqlWindowWords.Password, password);
        signIn.SelectionChanged += (_, _) => Paint();
        TypedText.Hear(server, Paint);
        TypedText.Hear(user, Paint);
        ok.Click += (_, _) => IdeErrors.Observe(ConnectAsync());
        StackPanel fields = new()
        {
            Spacing = Gaps.Wide,
            Children = { FormRows.Of(SqlWindowWords.Server, server), FormRows.Of(SqlWindowWords.Name, name), FormRows.Of(SqlWindowWords.SignIn, signIn), userRow, passwordRow, FormRows.Of(null, trust) },
        };
        Content = DialogFooter.Page(fields, DialogFooter.OkCancel(ok, () => Close(false), problem));
        Opened += (_, _) => (before is null ? server : before.SignIn == SqlSignIn.Login ? password : (Control)ok).Focus();
        Paint();

        void Paint()
        {
            bool login = signIn.SelectedIndex == 0;
            userRow.IsVisible = login;
            passwordRow.IsVisible = login;
            ToolButtons.Grey(ok, connecting ? SqlWindowWords.Connecting : string.IsNullOrWhiteSpace(server.Text) ? SqlWindowWords.NoServerNamed
                : login && string.IsNullOrWhiteSpace(user.Text) ? SqlWindowWords.NoUserNamed : null);
        }
    }

    /// <summary>The server as the dialog has it.</summary>
    public SqlConnectionInfo Info => new((name.Text ?? string.Empty).Trim(), (server.Text ?? string.Empty).Trim(),
        signIn.SelectedIndex == 1 ? SqlSignIn.Integrated : SqlSignIn.Login, (user.Text ?? string.Empty).Trim(), trust.IsChecked == true);

    /// <summary>Why the last try did not connect, null while it says nothing.</summary>
    public string? Problem => problem.Text is { Length: > 0 } said ? said : null;

    /// <summary>Fills the dialog as a person would, then connects as Connect does.</summary>
    public Task FillAsync(SqlConnectionInfo info, string? secret)
    {
        TypedText.Set(server, info.Server);
        TypedText.Set(name, info.Name);
        TypedText.Set(user, info.User);
        password.Text = secret;
        trust.IsChecked = info.TrustCertificate;
        signIn.SelectedIndex = info.SignIn == SqlSignIn.Integrated ? 1 : 0;
        return ConnectAsync();
    }

    private async Task ConnectAsync()
    {
        if (connecting)
        {
            return;
        }
        connecting = true;
        ToolButtons.Grey(ok, SqlWindowWords.Connecting);
        ShownWords.SetText(problem, null);
        Words? refused = await connect(Info, signIn.SelectedIndex == 0 ? password.Text ?? string.Empty : null);
        connecting = false;
        if (refused is null)
        {
            Close(true);
            return;
        }
        ShownWords.SetText(problem, refused);
        ToolButtons.Grey(ok, null);
    }
}
