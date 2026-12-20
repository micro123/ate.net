using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;

namespace Ate.Runner;

public sealed partial class RunnerBindings
{
    private readonly List<(Border Host, TextBlock Value, TextBlock Label)> _counts = [];

    private void SetupSummary()
    {
        for (int index = 0; index < 4; index++)
        {
            var host = _view.Find<Border>("Count" + index);
            var label = new TextBlock { Wrap = false, HorizontalAlignment = Alignment.Center };
            var value = new TextBlock { Wrap = false, HorizontalAlignment = Alignment.Center };
            var stack = new Panel { Spacing = 1, VerticalAlignment = Alignment.Center };
            stack.Add(value);
            stack.Add(label);
            host.Child = stack;
            _counts.Add((host, value, label));
        }
    }

    private void UpdateSummary()
    {
        var active = _model.Active;
        var phase = _view.Find<TextBlock>("PhaseLabel");
        phase.Text = active switch
        {
            null => _model.Bench.LoadFailed ? "装载失败" : "未装载",
            { Running: true, Phase: "cancelling" } => "取消中",
            { Running: true, Phase: "archiving" } => "归档中",
            { Running: true } => "运行中",
            { ReceiptPending: true } => "待签收",
            { Finished: true, Phase: "interrupted" } => "已中断",
            { Finished: true } => "已结束",
            { NeedsCheck: true } => "待确认",
            _ => "准备中"
        };
        phase.Foreground = (_model.Bench.LoadFailed ? RunnerTone.Fail :
            active?.ReceiptPending == true ? RunnerTone.Warning : RunnerTone.Active).Ink;
        if (active == null) return;
        _view.Find<TextBlock>("SerialLabel").Text = !_model.Independent && active.Finished ? "工位结果" :
            !_model.Independent && active.Running ? "工位进度" : _model.SerialHint;
        bool small = _compact == true;
        var serials = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int total = Cards.Count, scanned = 0, done = 0, good = 0, failed = 0, error = 0, cancelled = 0, waiting = 0, running = 0;
        foreach (var id in Cards.Keys)
        {
            var station = _model[id];
            if (!string.IsNullOrWhiteSpace(station.Serial))
            {
                scanned++;
                serials[station.Serial] = serials.GetValueOrDefault(station.Serial) + 1;
            }
            if (station.Result == null && !station.Job.Finished)
            {
                if (station.Job.Running) running++;
                continue;
            }
            done++;
            switch (station.Result?.Status)
            {
                case "合格": good++; break;
                case "超限": failed++; break;
                case "异常": error++; break;
                case "已取消": cancelled++; break;
                default: waiting++; break;
            }
        }
        foreach (var (id, card) in Cards)
        {
            var station = _model[id];
            card.ShowDuplicate(station.Job.CanEdit && serials.GetValueOrDefault(station.Serial) > 1, _model.Selected == id);
        }

        void Count(int index, string name, string text, RunnerTone tone, string? hint = null)
        {
            var (host, value, label) = _counts[index];
            host.Visible = true;
            host.Padding = new(small ? 6 : 16, 0);
            host.ToolTipText = host.AccessibleName = hint ?? name + " " + text;
            value.Text = text;
            value.FontSize = small ? 18 : 23;
            value.Foreground = tone.Ink;
            label.FontSize = small ? 13 : 14;
            label.Text = name;
            label.Foreground = tone.Ink;
        }

        if (done == 0 && running == 0)
        {
            Count(0, "已录入", $"{scanned} / {total}", RunnerTone.Active);
            bool checks = _model.Operation.Checks.Length > 0;
            if (checks) Count(1, _model.Independent ? "本站确认" : "已确认",
                $"{active.Confirmed} / {_model.Operation.Checks.Length}", RunnerTone.Neutral);
            else _counts[1].Host.Visible = false;
            _counts[2].Host.Visible = _counts[3].Host.Visible = false;
            return;
        }
        Count(0, "已结束", $"{done} / {total}", RunnerTone.Neutral);
        Count(1, "合格", good.ToString(), RunnerTone.Pass);
        Count(2, "超限", failed.ToString(), RunnerTone.Fail);
        string others = (error, cancelled, waiting) switch
        {
            (0, 0, > 0) => "待复核",
            (0, > 0, 0) => "取消",
            (_, 0, 0) => "异常",
            _ => "未判定"
        };
        Count(3, others, (error + cancelled + waiting).ToString(), RunnerTone.Warning,
            $"异常 {error}    已取消 {cancelled}    待复核 {waiting}");
    }
}
