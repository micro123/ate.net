using System.Text;
using Ate.Scripts;
using SimpleSharp.Gui.Mvvm;

namespace Ate;

public sealed partial class ConsoleViewModel
{
    [Observable] private bool _searchOpen;
    [Observable] private bool _replaceOpen;
    [Observable] private string _findText = "";
    [Observable] private string _replacement = "";
    [Observable] private string _searchScope = "当前文件";
    internal event Action<string>? EditorRequested;
    internal event Action<int, int>? SelectRange;
    private bool _wholeProject;

    [Command] private void OpenFind() => StartFind(false);
    [Command] private void OpenReplace() => StartFind(true);
    [Command] private void SelectScope()
    {
        _wholeProject = !_wholeProject;
        SearchScope = _wholeProject ? "整个工程" : "当前文件";
    }
    [Command] private void FindNext() => EditorRequested?.Invoke("next");
    [Command] private void ReplaceHere() => EditorRequested?.Invoke("replace");
    [Command] internal void CloseSearch()
    {
        SearchOpen = ReplaceOpen = false;
        FocusRequested?.Invoke();
    }
    [Command] private void CompleteWord() => EditorRequested?.Invoke("complete");
    [Command] private void ToggleBreakpoint() => EditorRequested?.Invoke("break");
    private void StartFind(bool replace)
    {
        SearchOpen = true;
        ReplaceOpen = replace;
        EditorRequested?.Invoke("find");
    }

    internal void FindFrom(int start, int length, bool replace)
    {
        if (_scripts == null || Busy) return;
        if (FindText.Length == 0) { StartFind(replace); ScriptStatus = "请输入查找文本。"; return; }
        if (replace && length == FindText.Length && ScriptSource.AsSpan(start, length).SequenceEqual(FindText))
        {
            if (Replacement.Length > 65536) { ScriptStatus = "替换文本过长。"; return; }
            var value = ScriptSource.Remove(start, length).Insert(start, Replacement);
            if (Encoding.UTF8.GetByteCount(value) > 65536) { ScriptStatus = "替换后超出 64 KiB。"; return; }
            ScriptSource = value;
            SelectRange?.Invoke(start, Replacement.Length);
            start += Replacement.Length;
            length = 0;
        }
        int offset = start + length;
        int count = _wholeProject ? ScriptProject.Names.Count : 1;
        for (int step = 0; step <= count; step++)
        {
            int index = (_scriptIndex + step) % ScriptProject.Names.Count;
            if (index == 3 && _scripts.Lab == null) continue;
            string source = _scripts.Source(index);
            int pos = source.IndexOf(FindText, step == 0 ? offset : 0, StringComparison.Ordinal);
            if (pos < 0) continue;
            EditScript(index);
            SelectRange?.Invoke(pos, FindText.Length);
            ScriptStatus = $"{DocumentName}    第 {source.AsSpan(0, pos).Count('\n') + 1} 行" + (step == count ? "    已回到开头" : "");
            return;
        }
        ScriptStatus = $"在{SearchScope}中未找到匹配项。";
    }

    [Command] private void ReplaceAll() => StudioAction(() =>
    {
        if (FindText.Length == 0) throw new InvalidDataException("查找文本不能为空。");
        var draft = _scripts!;
        int changes = 0, files = 0;
        for (int i = 0; i < ScriptProject.Names.Count; i++)
        {
            if ((!_wholeProject && i != _scriptIndex) || (i == 3 && draft.Lab == null)) continue;
            var text = draft.Source(i);
            int matches = text.AsSpan().Count(FindText.AsSpan());
            if (matches == 0 || FindText == Replacement) continue;
            if (text.Length + (long)(Replacement.Length - FindText.Length) * matches > 65536)
                throw new InvalidDataException($"{ScriptProject.Names[i]} 将超过 64 KiB，已取消全部替换。");
            draft = draft.WithSource(i, text.Replace(FindText, Replacement, StringComparison.Ordinal));
            files++;
            changes += matches;
        }
        draft.CheckSize();
        if (changes > 0)
        {
            PushUndo();
            _scripts = draft;
            EditScript(_scriptIndex);
        }
        ScriptStatus = $"已替换 {changes} 处，共 {files} 个文件。";
    });
}
