using System.ComponentModel;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;

namespace Ate;

internal sealed partial class StudioDock
{
    private readonly TextBox _finder, _replacement;
    private readonly ScriptEditor _generatedSdk;
    private Flyout? _completion;
    private void UpdateBreakpoint(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConsoleViewModel.ReviewTab)) FitReview();
        if (e.PropertyName == nameof(ConsoleViewModel.InspectionRows)) _resetInspection();
        if (e.PropertyName == nameof(ConsoleViewModel.ManagedOutputRows)) _resetOutput();
        if (e.PropertyName == nameof(ConsoleViewModel.ShowOutputLog) && _model.ShowManagedOutput) _focusOutput();
        if (e.PropertyName is nameof(ConsoleViewModel.Busy) or nameof(ConsoleViewModel.SequenceOpen))
            for (int i = 4; i < _editors.Length; i++)
            {
                _editors[i].IsReadOnly = _model.Busy;
                _documents[i].IsEnabled = !_model.SequenceOpen;
            }
        if (e.PropertyName is nameof(ConsoleViewModel.BreakLine) or nameof(ConsoleViewModel.ActiveFile) or nameof(ConsoleViewModel.DebugRows))
            DisplayBreakpoint();
    }

    private void DisplayBreakpoint()
    {
        for (int i = 0; i < Math.Min(_editors.Length, _model.FileCount); i++)
            _editors[i].ShowBreakpoints(_model.BreakpointAt(i), _model.Markers(i));
    }

    private void ToggleLine(int line) => _model.ToggleLine(line);

    private void SelectRange(int start, int length)
    {
        _editors[_model.ActiveFile].GoTo(start, length);
    }

    private void HandleEditor(string command)
    {
        var editor = _editors[_model.ActiveFile];
        switch (command)
        {
            case "definition":
            case "signature":
                if (_model.Busy || _model.SequenceOpen || !_model.ManagedProject) return;
                try
                {
                    var target = _model.InspectManaged(editor.CaretIndex);
                    if (target == null) { Message("请把光标放在 C# 类型、成员或变量名上。"); return; }
                    if (command == "definition" && target.File != null)
                    {
                        if (target.File == "BenchSdk.g.cs")
                        {
                            Request("@sdk");
                            editor = _generatedSdk;
                        }
                        else if (_model.FileIndex(target.File) is var index && index >= 0)
                        {
                            _model.OpenDocument(index);
                            editor = _editors[index];
                        }
                        editor.GoTo(target.Offset, target.Length);
                    }
                    _model.ScriptHelp = target.Signature;
                    Message(target.Signature);
                }
                catch (Exception error) when (error is not OutOfMemoryException) { Message(error.Message); }
                return;
            case "find":
                if (editor.SelectionLength is > 0 and <= 256)
                {
                    string query = editor.Text.Substring(editor.SelectionStart, editor.SelectionLength);
                    if (!query.Contains('\n')) _model.FindText = query;
                }
                _window.Application.Dispatcher.TryPost(() =>
                {
                    if (_disposed) return;
                    _finder.Context?.TryFocus(_finder);
                    _finder.Select(0, _finder.Text.Length);
                });
                return;
            case "complete": Complete(); return;
            case "break": ToggleLine(editor.ActiveLine); return;
            default: _model.FindFrom(editor.SelectionStart, editor.SelectionLength, command == "replace"); return;
        }
    }

    private void SearchKey(object? sender, KeyEventArgs e)
    {
        if (!e.IsDown || e.Handled) return;
        if (e.Key == (int)Key.Enter) HandleEditor(ReferenceEquals(sender, _finder) ? "next" : "replace");
        else if (e.Key == (int)Key.Escape) _model.CloseSearch();
        else return;
        e.Handled = true;
    }

    private void Complete()
    {
        if (_model.Busy || _model.SequenceOpen) return;
        var index = _model.ActiveFile;
        var editor = _editors[index];
        int start = editor.CaretIndex;
        string source = editor.Text;
        while (start > 0 && SourceSyntax.NameChar(source[start - 1])) start--;
        string prefix = source[start..editor.CaretIndex];
        string[] candidates;
        try
        {
            candidates = editor.CSharp ? _model.CompleteManaged(index, prefix, start)
                : SourceSyntax.Suggest(source, index, prefix, start);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { _model.ScriptStatus = e.Message; return; }
        if (candidates.Length == 0) { _model.ScriptStatus = "没有匹配的补全项。"; return; }
        void Apply(string word)
        {
            if (_model.Busy || _model.ActiveFile != index || source != editor.Text) return;
            editor.GoTo(start, prefix.Length);
            Insert(word);
        }
        if (candidates.Length == 1) { Apply(candidates[0]); return; }
        _completion?.Hide();
        var list = new Panel { Spacing = 2 };
        var popup = _completion = new Flyout
        {
            Content = new ScrollViewer { Content = list, Height = Math.Min(224, 32 * candidates.Length) },
            Width = 230, Padding = new Thickness(4), BackgroundColor = Color.White
        };
        foreach (var word in candidates)
        {
            var button = new Button { Text = word, Height = 30, HorizontalContentAlignment = Alignment.Start };
            button.Click += (_, _) => { popup.Hide(); Apply(word); };
            button.KeyDown += (_, e) =>
            {
                if (!e.IsDown || e.Handled || (Key)e.Key is not (Key.Up or Key.Down)) return;
                button.Context?.MoveFocus(e.Key == (int)Key.Down);
                e.Handled = true;
            };
            list.Add(button);
        }
        if (!popup.ShowAt(editor, editor.CaretRect())) _model.ScriptStatus = "请先激活编辑器。";
    }
}
