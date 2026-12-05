using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Passenger.App;
using Passenger.App.Workspace;
using Passenger.Editor;
using Passenger.Text;

namespace Passenger.Tests;

/// <summary>Visual Basic through the window, on a console project of two files with Passenger's own language server for
/// it (src/Passenger.VisualBasic), which the project host's design-time builds feed: what the compiler says of a file, its
/// completion, Go to Declaration, Rename and Reformat Code, and the types Class/Interface makes in such a project. It needs
/// no Node.js and no C# language server.</summary>
public sealed class VisualBasicTests : IClassFixture<VisualBasicTests.Project>
{
    private readonly Project project;

    public VisualBasicTests(Project project)
    {
        this.project = project;
        project.Reset();
    }

    /// <summary>A Visual Basic file folds by its blocks to their Ends, its region, imports and comments, and typing keeps
    /// its folds: Passenger's Visual Basic server reads it, so it stands apart from FoldingTests, which runs on one system.</summary>
    [AvaloniaFact]
    public void A_Visual_Basic_file_folds_by_its_blocks_to_their_Ends_its_region_imports_and_comments_and_typing_keeps_its_folds()
    {
        string folder = TestFolders.Create("fold-vb-");
        try
        {
            string code = Path.Combine(folder, "Shapes.vb");
            File.WriteAllText(code, """
                ' Shapes.
                ' MIT licence.
                Imports System
                Imports System.Linq

                Namespace Sample
                    ''' <summary>
                    ''' Shapes.
                    ''' </summary>
                    Public Class Shapes
                        Private size As Integer
                        Public Property Name As String
                #Region "Sizes"
                        <Obsolete("a > b")> Public Function Area(w As Integer, h As Integer) As Integer
                            Dim twice = Function(x As Integer)
                                            Return x * 2 ' End Function
                                        End Function
                            If w > 0 Then
                                Return twice(w * h)
                            End If
                            Return 0
                        End Function
                #End Region
                        Public Property Size As Integer
                            Get
                                Return size
                            End Get
                            Set(value As Integer)
                                size = value
                            End Set
                        End Property
                    End Class

                    Public Interface IShape
                        Function Area() As Integer
                        Sub Draw()
                    End Interface
                End Namespace

                """);
            MainWindow window = Ui.OpenFolder(folder, width: 1000, height: 700, languageServer: false);
            window.OpenFile(code);
            Ui.Settle();
            CodeEditor editor = window.EditorArea.CodeEditor;
            OpenDocument document = window.EditorArea.Active!;
            Ui.WaitFor(() => document.FoldsFound, "the Visual Basic file's regions");
            // An auto-property and an interface's members open nothing; a lambda over several lines folds to its own End.
            (int, string)[] regions = [(0, "…"), (2, "…"), (5, "…End Namespace"), (6, "…"), (9, "…End Class"), (12, "…"), (13, "…End Function"),
                (14, "…End Function"), (23, "…End Property"), (24, "…End Get"), (27, "…End Set"), (33, "…End Interface")];
            Assert.Equal(regions, Regions(editor));
            Assert.All(editor.FoldRegions, r => Assert.Equal(editor.Document.Snapshot.GetLine(editor.Document.Snapshot.GetLineFromOffset(r.Start)).End, r.Start));
            FoldKind[] kinds = [.. editor.FoldRegions.Select(r => r.Kind)];
            Assert.Equal([FoldKind.FileHeader, FoldKind.Imports, FoldKind.Code, FoldKind.DocComment, FoldKind.Code, FoldKind.Region, FoldKind.Body, FoldKind.Body,
                FoldKind.Body, FoldKind.Body, FoldKind.Body, FoldKind.Code], kinds);

            editor.Focus();
            Assert.DoesNotContain(editor.FoldRegions, r => r.Folded && r.Kind is FoldKind.Body or FoldKind.Code);
            int foldedAtFirst = editor.FoldRegions.Count(r => r.Folded);
            editor.GoTo(new TextPosition(25, 16));
            Ui.Press(window, "control M , control S");
            Assert.Equal("…End Get", Assert.Single(editor.FoldRegions, r => r.Folded && r.Kind == FoldKind.Body).Placeholder);
            editor.GoTo(new TextPosition(35, editor.Document.Snapshot.GetLine(35).Length));
            Ui.Press(window, "ENTER");
            window.KeyTextInput("Sub Scale()");
            Ui.Settle();
            Assert.Equal(regions, Regions(editor));
            Assert.Equal("…End Get", Assert.Single(editor.FoldRegions, r => r.Folded && r.Kind == FoldKind.Body).Placeholder);
            Assert.Equal(foldedAtFirst + 1, editor.FoldRegions.Count(r => r.Folded));
            window.Close();
        }
        finally
        {
            TestFolders.Delete(folder);
        }
    }

    private static (int Line, string Placeholder)[] Regions(CodeEditor editor) =>
        [.. editor.FoldRegions.Select(r => (editor.Document.Snapshot.GetLineFromOffset(r.Start), r.Placeholder))];

    [AvaloniaFact]
    public void A_Visual_Basic_file_marks_the_compilers_error_completes_a_member_shows_its_signature_goes_to_a_declaration_renames_a_local_and_reformats()
    {
        MainWindow window = project.Open("Program.vb", languageServer: false);
        CodeEditor editor = window.EditorArea.CodeEditor;
        OpenDocument document = window.EditorArea.Active!;
        // One error alone: the other file's module and the project's imports are known, so the file is read in its project.
        Ui.WaitFor(() => document.Markers.Any(m => m.Kind == MarkerKind.Error), "the error under the member String has not");
        Marker error = Assert.Single(document.Markers, m => m.Kind == MarkerKind.Error);
        Assert.Contains("'Lenght' is not a member of 'String'", error.Message, StringComparison.Ordinal);
        Assert.Equal(13, editor.Document.Snapshot.GetLineFromOffset(error.Range.Start));

        Ui.PlaceAfter(editor, "Console.WriteLine(Total({1, 2, 3}) + Orders.Count())");
        Ui.Press(window, "ENTER");
        foreach (char typed in "Console")
        {
            window.KeyTextInput(typed.ToString());
        }
        window.KeyTextInput(".");
        Ui.WaitFor(() => window.Assist.CompletionLabels.Contains("WriteLine"), "Console's members after its dot");
        window.KeyTextInput("WriteL");
        Ui.WaitFor(() => window.Assist.CompletionLabels.FirstOrDefault() == "WriteLine", "the list narrowed to WriteLine");
        Ui.Press(window, "ENTER");
        Assert.Equal("Console.WriteLine", editor.Document.Snapshot.GetLineText(editor.CaretPosition.Line).Trim());
        window.KeyTextInput("(");
        Ui.WaitFor(() => window.Assist.SignatureText?.Contains("Console.WriteLine(", StringComparison.Ordinal) == true, "WriteLine's signature after its bracket");
        window.KeyTextInput(")");

        Ui.PlaceAfter(editor, "Console.WriteLine(Tot");
        Ui.Press(window, Ui.Shortcut(AppActions.GoToDeclaration));
        Ui.WaitFor(() => editor.CaretPosition.Line == 4, "the caret at the function's declaration");
        Assert.Equal(new TextPosition(4, 13), editor.CaretPosition);

        Ui.PlaceAfter(editor, "Dim su");
        Ui.Run(window, AppActions.Rename);
        Ui.WaitFor(() => window.Assist.Renaming == "sum", "the rename box on the local's name");
        window.KeyTextInput("total");
        Ui.Press(window, "ENTER");
        Ui.WaitFor(() => editor.Document.Snapshot.ToString().Contains("Return total", StringComparison.Ordinal), "the local's uses renamed with it");
        Assert.Contains("total += row", editor.Document.Snapshot.ToString(), StringComparison.Ordinal);
        Assert.Contains("Dim total As Integer = 0", editor.Document.Snapshot.ToString(), StringComparison.Ordinal);

        editor.ApplyEdits([new TextEdit(editor.Document.Snapshot.ToString().IndexOf("        Return total", StringComparison.Ordinal), 8, "  ")]);
        Ui.Run(window, AppActions.Reformat);
        Ui.WaitFor(() => editor.Document.Snapshot.ToString().Contains("\n        Return total\n", StringComparison.Ordinal),
            "the statement indented again by Visual Basic's formatter");
        window.Close();
    }

    [AvaloniaFact]
    public void A_Visual_Basic_file_takes_the_compilers_colours_says_its_analyzers_notes_and_a_quick_fix_writes_the_member_meant()
    {
        MainWindow window = project.Open("Program.vb", languageServer: false);
        CodeEditor editor = window.EditorArea.CodeEditor;
        OpenDocument document = window.EditorArea.Active!;
        Ui.WaitFor(() => document.Markers.Any(m => m.Kind == MarkerKind.Error), "the error under the member String has not");
        // What the grammar cannot know: a call is a method, the name before its dot a type, a parameter a parameter.
        Ui.WaitFor(() => KindOf(editor, "WriteLine") == TokenKind.Method, () => $"WriteLine coloured as a method, not {KindOf(editor, "WriteLine")}");
        Assert.Equal(TokenKind.Class, KindOf(editor, "Console"));
        Assert.Equal(TokenKind.Parameter, KindOf(editor, "rows\n"));
        Assert.Equal(TokenKind.Class, KindOf(editor, "Orders"));
        // An analyzer's note beside the compiler's error, and the unused parameter greyed.
        Ui.WaitFor(() => document.Markers.Any(m => m.Message.Contains("Remove unused parameter 'args'", StringComparison.Ordinal)),
            () => $"the analyzer's note on the unused parameter; markers: {string.Join("; ", document.Markers.Select(m => $"{m.Kind} {m.Message}"))}");

        Ui.PlaceAfter(editor, "\"abc\".Len");
        Ui.Run(window, AppActions.QuickFix);
        Ui.WaitFor(() => window.Assist.Offered.Contains("Change 'Lenght' to 'Length'."),
            () => $"the fix among the actions offered: {string.Join("; ", window.Assist.Offered)}; the status bar said: {window.Status}");
        for (int down = window.Assist.Offered.ToList().IndexOf("Change 'Lenght' to 'Length'."); down > 0; down--)
        {
            Ui.Press(window, "DOWN");
        }
        Ui.Press(window, "ENTER");
        Ui.WaitFor(() => editor.Document.Snapshot.ToString().Contains("\"abc\".Length\n", StringComparison.Ordinal), () => $"the member written as meant; the status bar said: {window.Status}");
        Ui.WaitFor(() => !document.Markers.Any(m => m.Kind == MarkerKind.Error), "the error gone with its fix");
        window.Close();
    }

    /// <summary>The one kind a stretch of the text is coloured as, its spaces aside; null when its parts differ.</summary>
    private static TokenKind? KindOf(CodeEditor editor, string stretch)
    {
        TextSnapshot text = editor.Document.Snapshot;
        int start = text.ToString().IndexOf(stretch, StringComparison.Ordinal);
        Assert.True(start >= 0, $"'{stretch}' is not in the text");
        TokenKind?[] kinds = new TokenKind?[stretch.Length];
        Array.Fill(kinds, TokenKind.Text);
        foreach (SyntaxSpan span in editor.Highlighter!.GetSpans(text, start, stretch.Length))
        {
            for (int i = Math.Max(span.Start, start); i < Math.Min(span.End, start + stretch.Length); i++)
            {
                kinds[i - start] = span.Kind;
            }
        }
        TokenKind?[] seen = [.. kinds.Where((_, i) => !char.IsWhiteSpace(stretch[i])).Distinct()];
        return seen.Length == 1 ? seen[0] : null;
    }

    [AvaloniaFact]
    public void Class_Interface_in_a_Visual_Basic_project_makes_a_Visual_Basic_type_and_New_Item_offers_Visual_Basics_kinds()
    {
        MainWindow window = project.Open("Program.vb", languageServer: false);
        string made = project.PathOf("Basket.vb");
        try
        {
            Assert.Null(window.CreateType(project.Folder, "Basket", "Module"));
            Assert.Equal("Public Module Basket\n\nEnd Module\n", File.ReadAllText(made));
            Assert.Equal(made, window.EditorArea.Active?.Path);
            Assert.Equal("1 is not a Visual Basic name", window.CreateType(project.Folder, "1", "Class")?.English);
            Assert.Equal(["Class", "Module", "Interface", "Structure", "Enum"],
                Passenger.App.Templates.OwnTemplates.All.Where(t => t.Variants.Any(v => v.Language == "VB")).Select(t => t.Name));
            Assert.All(Passenger.App.Templates.OwnTemplates.All.Where(t => t.Variants.Any(v => v.Language == "VB")),
                t => Assert.True(t.Own is { Extension: ".vb", DeclaresType: false, VisualBasic: true }, $"{t.Name} is no Visual Basic file of its project's root namespace"));
        }
        finally
        {
            window.Close();
            File.Delete(made);
        }
    }

    /// <summary>A Visual Basic console project of two files, restored once for the class's tests.</summary>
    public sealed class Project : SharedProject
    {
        public Project()
            : base("visualbasic-")
        {
            File.WriteAllText(PathOf("Shop.vbproj"), TestProjects.Console("<RootNamespace>Shop</RootNamespace>"));
            File.WriteAllText(PathOf("Orders.vb"), "Module Orders\n    Function Count() As Integer\n        Return 3\n    End Function\nEnd Module\n");
            File.WriteAllText(PathOf("Program.vb"), "Imports System\n\nModule Program\n    ''' <summary>Sums the orders.</summary>\n"
                + "    Function Total(rows As Integer()) As Integer\n        Dim sum As Integer = 0\n        For Each row In rows\n            sum += row\n        Next\n"
                + "        Return sum\n    End Function\n\n    Sub Main(args As String())\n        Dim count As Integer = \"abc\".Lenght\n"
                + "        Console.WriteLine(Total({1, 2, 3}) + Orders.Count())\n    End Sub\nEnd Module\n");
        }
    }
}
