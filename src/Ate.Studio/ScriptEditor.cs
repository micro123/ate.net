using SimpleSharp.Gui.Editing;

namespace Ate;

// The host owns the release-format byte limit and language services. Document storage,
// layout, input, diagnostics and navigation are shared with other SimpleSharp consumers.
public sealed class ScriptEditor : CodeEditor
{
    private bool _json, _csharp;

    internal bool CSharp
    {
        get => _csharp;
        set { if (_csharp != value) { _csharp = value; Highlight(); } }
    }

    internal bool Json
    {
        get => _json;
        set
        {
            if (_json == value) return;
            _json = value;
            BreakpointsEnabled = !value;
            Highlight();
        }
    }

    internal event Action<string>? EditorMessage;
    protected override void OnDocumentChanged() => Highlight();

    private void Highlight()
    {
        if (Document.Length > 65536) return;
        var spans = CSharp ? SourceSyntax.ScanCSharp(Text) : SourceSyntax.Scan(Text, Json);
        SetStyles(Version, spans.Select(s => new CodeStyle(s.Start, s.End - s.Start, SourceSyntax.Ink(s.Kind))));
    }

    protected override bool AcceptEdit(int start, int length, Insertion replacement)
    {
        var utf8 = System.Text.Encoding.UTF8;
        if ((long)Document.Length - length + replacement.Length <= 65536 &&
            utf8.GetByteCount(replacement.ToString()) + utf8.GetByteCount(Document.GetText(0, start)) +
            utf8.GetByteCount(Document.GetText(start + length, Document.Length - start - length)) <= 65536)
            return true;
        EditorMessage?.Invoke("文件不能超过 64 KiB，已取消本次输入。");
        return false;
    }
}
