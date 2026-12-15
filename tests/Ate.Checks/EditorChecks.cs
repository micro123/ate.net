using System.Diagnostics;
using Ate;
using Ate.Views;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Automation;
using SimpleSharp.Gui.Controls;

internal static class EditorChecks
{
    public static void Run(TestSession session, StudioShell shell, Action<string> click, Action<string> capture)
    {
        void Check(bool ok, string what)
        {
            if (!ok) throw new InvalidOperationException($"Editor: {what}. {shell.ViewModel.ScriptStatus}");
        }
        var project = shell.ViewModel;
        var editor = shell.Find<ScriptEditor>("Source0");
        var tree = shell.Find<TreeView<int>>("Explorer");
        var scroll = shell.Find<ScrollViewer>("CodeScroll0");
        var baseline = editor.Text;
        var syntax = SourceSyntax.Scan("const 变量 = 0.01; /* 一\n二 */ 's\\'s'; // hi", false).ToArray();
        Check(syntax.Select(s => s.Kind).SequenceEqual([SyntaxKind.Keyword, SyntaxKind.Number,
            SyntaxKind.Comment, SyntaxKind.String, SyntaxKind.Comment]), "syntax");
        Check(SourceSyntax.Scan("{\"A\": 3}", true).First().Kind == SyntaxKind.Property, "json key");
        editor.GoTo(0, 0);
        session.WaitForIdle();
        var row = editor.CaretRect();
        var origin = editor.WindowBounds;
        session.ClickAt(origin.X + 11, origin.Y + row.Y + 2.5 * row.Height);
        Check(project.BreakLine == "3" && editor.Breakpoint == 3, "gutter click");
        session.PressKey(Key.F9);
        Check(project.BreakLine == "", "F9 clear");
        project.BreakLine = "5";

        editor.GoTo(0, 0);
        session.CommitText("functi");
        session.PressKey(Key.Space, KeyModifiers.Ctrl);
        session.WaitForIdle();
        Check(editor.Text.StartsWith("functionfunction"), "unique completion: " + editor.Text[..18]);
        session.PressKey(Key.Z, KeyModifiers.Ctrl);
        Check(editor.Text.StartsWith("functifunction"), "keyboard undo");
        session.PressKey(Key.Z, KeyModifiers.Ctrl);
        Check(editor.Text == baseline, "undo input");
        editor.GoTo(0, 0);
        session.PressKey(Key.H, KeyModifiers.Ctrl);
        session.WaitForIdle();
        Check(project.SearchOpen && project.ReplaceOpen, "search shortcut");
        project.FindText = "";
        click("ReplaceAllKey");
        Check(!project.ScriptDirty && project.ScriptStatus.Contains("不能为空"), "empty search");
        project.FindText = "missing string";
        click("FindKey");
        Check(project.ScriptStatus.Contains("未找到"), "search miss");
        project.FindText = "command";
        project.Replacement = "指令";
        click("FindKey");
        Check(editor.SelectionLength == 7, "search highlight");
        click("ReplaceKey");
        Check(editor.Text.Contains("指令"), "replace");
        click("UndoKey");
        Check(editor.Text == baseline, "undo replace");
        click("ScopeKey");
        project.FindText = "function";
        project.Replacement = "新的函数";
        click("ReplaceAllKey");
        Check(Enumerable.Range(0, 3).All(i => project.DocumentSource(i).Contains("新的函数")), "replace project");
        click("UndoKey");
        Check(!project.ScriptDirty && editor.Text == baseline, "single cross-file undo");
        project.FindText = "function";
        project.Replacement = new string('x', 65536);
        click("ReplaceAllKey");
        Check(!project.ScriptDirty && project.ScriptStatus.Contains("64 KiB"), "reject oversize");
        project.Replacement = "";
        project.FindText = "evaluate";
        click("FindKey");
        Check(project.ActiveFile == 1 && shell.Find<ScriptEditor>("Source1").SelectionLength == 8, "next document");
        Check(editor.Breakpoint == 5 && shell.Find<ScriptEditor>("Source1").Breakpoint == 0, "breakpoint stays with driver");
        capture("source-find");
        click("EndSearch");
        var item = shell.Find<ScriptEditor>("Source1");
        item.Text = "function evaluate() {\n    const bad = ;\n}";
        tree.SelectedKey = 1;
        click("CheckKey");
        var parse = Stopwatch.StartNew();
        while (project.Busy && parse.Elapsed.TotalSeconds < 15) session.Pump(5);
        session.WaitForIdle();
        Check(!project.Busy, "parse timeout");
        Check(project.ScriptOutput.Contains("items.js:2:"), project.ScriptOutput);
        click("LocateKey");
        Check(project.ActiveFile == 1 && item.ActiveLine == 2 && item.SelectionLength > 0, "locate syntax");
        Check(!item.SelectLine(int.MaxValue), "reject out of bounds");
        click("UndoKey");
        tree.SelectedKey = 1;
        session.WaitForIdle();
        var elapsed = Stopwatch.StartNew();
        editor.Text = string.Concat(Enumerable.Repeat("// 采样位置\nconst x = 123;\n", 500));
        session.WaitForIdle();
        Check(editor.SelectLine(1000), "last line");
        session.WaitForIdle();
        Check(editor.ActiveLine == 1000 && scroll.VerticalOffset > 1000 &&
            editor.CaretRect().Bottom <= scroll.VerticalOffset + scroll.ViewportHeight + 1, $"reveal L1000: {scroll.VerticalOffset}, {editor.CaretRect().Bottom}");
        Check(elapsed.Elapsed.TotalSeconds < 5, "large file");
        Console.WriteLine($"Editor 1000 lines rendered and located in {elapsed.ElapsedMilliseconds} ms");
        var bounds = scroll.WindowBounds;
        session.ClickAt(bounds.X + 10, bounds.Y + 20);
        Check(editor.Breakpoint > 960 && editor.ActiveLine == editor.Breakpoint, "scrolled gutter");
        session.PressKey(Key.F9); // Remove the temporary point before shrinking the file.
        click("UndoKey");
        editor.GoTo(0, 0);
        project.BreakLine = "5";
        session.WaitForIdle();
        Check(!project.ScriptDirty && editor.Text == baseline, "restore baseline");
    }
}
