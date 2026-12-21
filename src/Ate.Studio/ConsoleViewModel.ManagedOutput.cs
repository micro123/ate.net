using System.Text;
using Ate.Scripts;
using SimpleSharp.Gui;
using SimpleSharp.Gui.Mvvm;
using SimpleSharp.TestEngine;

namespace Ate;

public sealed record ManagedOutputRow(int Id, string Module, string File, string Entry, string Result, bool Passed)
{
    public Color Ink => Passed ? StudioUi.Good : StudioUi.Danger;
}

// Keep the concise view and the selectable transcript tied to one completed command.
// Editing or switching the project must never leave a green status on a different draft.
public sealed partial class ConsoleViewModel
{
    [Observable] private bool _showManagedOutput;
    [Observable] private bool _showOutputLog;
    [Observable] private bool _outputIsRun;
    [Observable] private bool _outputPass;
    [Observable] private string _outputHeading = "";
    [Observable] private string _outputSummary = "";
    [Observable] private string _outputTime = "";
    [Observable] private string _outputContext = "";
    [Observable] private string _outputAction = "";
    [Observable] private string _outputToggle = "";
    [Observable] private int _selectedOutput;
    public ManagedOutputRow[] ManagedOutputRows { get; private set; } = [];

    internal void SwitchLog(bool log)
    {
        ShowOutputLog = log;
        OutputToggle = log ? "返回概览" : "详细日志";
    }

    [Command] private void ToggleOutputLog() => SwitchLog(!ShowOutputLog);

    [Command] internal void OpenOutputSource()
    {
        if (!ShowManagedOutput || Busy || _scripts == null) return;
        if (OutputIsRun)
        {
            if (SelectedOutput >= 1 && SelectedOutput <= _outputSteps.Length)
                OpenSequenceAt(_outputSteps[SelectedOutput - 1]);
            return;
        }
        if (SelectedOutput == 1) ShowManagedSdk();
        else if (SelectedOutput is 2 or 3) StudioAction(() =>
        {
            var row = ManagedOutputRows[SelectedOutput - 1];
            var target = ManagedCompiler.EntrySource(_scripts, SelectedOutput == 2, row.Entry, _managedEditor);
            int index = target?.File == null ? -1 : FileIndex(target.File);
            if (target == null || index < 0)
                throw new InvalidDataException("当前工程中找不到入口 " + row.Entry);
            EditScript(index);
            SelectRange?.Invoke(target.Offset, target.Length);
        });
    }

    private int[] _outputSteps = [];

    private static string Elapsed(TimeSpan elapsed) => elapsed.TotalSeconds < 1
        ? $"{Math.Max(1, elapsed.TotalMilliseconds):F0} ms" : $"{elapsed.TotalSeconds:F2} s";

    private void PresentOutput(ManagedImage image, TestRunResult? run, TimeSpan duration, int? version)
    {
        OutputTime = "耗时 " + Elapsed(duration);
        OutputIsRun = run != null;
        OutputContext = $"{ProjectInfo}    /    {image.Language}    /    .NET 10    /    {image.Contract}";
        if (run == null)
        {
            OutputPass = true;
            OutputHeading = version == null ? "编译成功" : $"发布成功  v{version}";
            OutputSummary = "0 个错误    ·    3 个程序集";
            OutputAction = "打开源码";
            static ManagedOutputRow Module(int id, string name, ManagedBinary file) =>
                new(id, name, file.Name + ".dll", file.Entry, file.Name + ".pdb", true);
            ManagedOutputRows = [Module(1, "设备 SDK", image.Sdk), Module(2, "仪器驱动", image.Driver),
                Module(3, "测试过程", image.Procedure)];
        }
        else
        {
            var steps = run.Steps.Where(s => s.Outputs.ContainsKey("label")).Select(s => s.Outputs).ToArray();
            var items = ScriptBench.Measurements(run);
            _outputSteps = steps.Select(values => (int)values["recipeNumber"].Number - 1).ToArray();
            OutputPass = run.Verdict == TestVerdict.Pass;
            OutputHeading = OutputPass ? "仿真合格" : "仿真超限";
            OutputSummary = $"工位 {run.StationId}    ·    {items.Length} 项测量    ·    {items.Count(i => i.Verdict == TestVerdict.Fail)} 项超限";
            OutputAction = "查看规格";
            ManagedOutputRows = items.Select((value, index) =>
            {
                var step = steps[index];
                bool pass = value.Verdict == TestVerdict.Pass;
                return new ManagedOutputRow(index + 1, $"#{step["recipeNumber"].Number:00}   {step["argument"].Number:G5} A",
                    value.Id, $"{value.Value:G7} {value.Unit}", $"{(pass ? "合格" : "超限")}    [{value.Low:G6}, {value.High:G6}]", pass);
            }).ToArray();
        }
        OnPropertyChanged(nameof(ManagedOutputRows));
        SelectedOutput = 1;
        SwitchLog(false);
        ShowManagedOutput = true;
    }

    private static string BuildTranscript(ManagedImage image, string name, TimeSpan duration, int? version)
    {
        var text = new StringBuilder();
        text.AppendLine(version == null ? $"{name}    编译成功" : $"{name}    已发布 v{version}");
        text.AppendLine($"0 个错误    3 个程序集    耗时 {Elapsed(duration)}");
        text.AppendLine($"Roslyn {image.Compiler}    {image.Language}    {image.Target}    {image.Contract}");
        text.AppendLine($"工程 SHA-256    {image.SourceHash}");
        text.AppendLine($"设备绑定 SHA-256    {image.BindingHash}");
        text.AppendLine($"引用程序集 SHA-256    {image.ReferenceHash}");
        foreach (var file in new[] { image.Sdk, image.Driver, image.Procedure })
        {
            text.AppendLine();
            text.AppendLine($"{file.Name}.dll    入口 {file.Entry}");
            text.AppendLine($"DLL SHA-256    {file.DllHash}");
            text.AppendLine($"PDB SHA-256    {file.PdbHash}");
        }
        return text.ToString().ReplaceLineEndings("\n");
    }
}
