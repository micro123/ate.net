using System.ComponentModel;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Editing;
using Ate.Scripts;

namespace Ate;

internal sealed partial class StudioDock
{
    private readonly TextBox _finder, _replacement;
    private readonly ScriptEditor _generatedSdk;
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
        if (e.PropertyName is nameof(ConsoleViewModel.BreakLine) or nameof(ConsoleViewModel.ActiveFile) or
            nameof(ConsoleViewModel.DebugRows) or nameof(ConsoleViewModel.ScriptPaused))
            DisplayBreakpoint();
        if (e.PropertyName == nameof(ConsoleViewModel.ManagedDiagnostics))
            for (int i = 0; i < Math.Min(_editors.Length, _model.FileCount); i++) DisplayDiagnostics(i);
    }

    private void DisplayBreakpoint()
    {
        var pause = _model.ScriptPaused ? _model.LastPause : null;
        for (int i = 0; i < Math.Min(_editors.Length, _model.FileCount); i++)
        {
            _editors[i].ShowBreakpoints(_model.BreakpointAt(i), _model.Markers(i));
            _editors[i].ExecutionLine = pause != null && _model.FileIndex(pause.File) == i ? pause.Line : 0;
        }
    }

    private void DisplayDiagnostics(int index)
    {
        var editor = _editors[index];
        long version = editor.Version;
        var document = editor.Document;
        if (_model.ManagedDiagnostics.Length == 0 || editor.Text != _model.DocumentSource(index))
        {
            if (editor.Diagnostics.Count > 0) editor.SetDiagnostics(version, []);
            return;
        }
        CodeDiagnostic Convert(ManagedDiagnostic error)
        {
            var row = document.GetLine(Math.Clamp(error.Line, 1, document.LineCount));
            int start = error.SourceStart is int offset && (uint)offset <= document.Length ? offset
                : row.Start + Math.Clamp(error.Column - 1, 0, row.Length);
            return new(start, Math.Min(error.SourceLength, document.Length - start), error.Code + " " + error.Message);
        }
        editor.SetDiagnostics(version, _model.ManagedDiagnostics.Where(d => _model.FileIndex(d.File) == index).Select(Convert));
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
        var request = new CodeRequest(editor.Document, editor.Version, editor.CaretIndex);
        CodeCompletion Item(string word) => new(word, word, start, prefix.Length);
        if (candidates.Length == 1)
        {
            if (editor.AcceptCompletion(request, Item(candidates[0]))) FocusDocument();
            return;
        }
        if (!editor.ShowCompletions(request, candidates.Select(Item))) _model.ScriptStatus = "请先激活编辑器。";
    }
}
