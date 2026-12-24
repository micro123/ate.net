using SimpleSharp.Gui;
using SimpleSharp.Gui.Controls;
using SimpleSharp.Gui.Rendering;

namespace Ate.Runner;

public sealed partial class RunnerBindings
{
    private DataGrid<int> ReviewGrid => _view.Find<DataGrid<int>>("ReviewGrid");
    private TextBox Transcript => _view.Find<TextBox>("Transcript");
    private RunnerJob? _reviewJob;
    private string? _scope;
    private bool _issuesOnly;
    private ReviewLine[] _lines = [];
    private ReviewLine[] _visible = [];
    private IDisposable? _reviewBinding, _reviewResize;
    internal IReadOnlyList<ReviewLine> VisibleLines => _visible;
    private bool HasReview => _reviewJob != null;
    private bool Many => !_model.Independent && Cards.Count > 1;

    private void SetupReview()
    {
        SetupSummary();
        _view.Find<Button>("PlanKey").Click += (_, _) =>
        {
            _configuration = !_configuration;
            _view.Find<ScrollViewer>("LegacyDetails").VerticalOffset = 0;
            ShowPlan();
        };
        var theme = new ThemeBuilder(RunnerTheme.Value);
        theme.Define(Theme.Keys.Border, _ => Color.FromRgb(0xDCE5EE));
        _view.Find<ThemeScope>("ReviewSurface").Theme = theme.Build();
        _view.Find<Button>("AllKey").Click += (_, _) => SetScope(null);
        _view.Find<Button>("IssueKey").Click += (_, _) =>
        {
            _issuesOnly = !_issuesOnly;
            BindReview();
        };
        _view.Find<Button>("RecordKey").Click += (_, _) => ShowRecord(!Transcript.Visible);
        Transcript.KeyDown += (_, e) =>
        {
            if (!e.IsDown || e.Handled || e.Key != (int)Key.Escape) return;
            e.Handled = true;
            ShowRecord(false);
        };
        var grid = ReviewGrid;
        grid.SelectionChanged += (_, _) => ReadSelection();
        grid.ItemActivated += (_, _) =>
        {
            if (!Many || (uint)grid.SelectedIndex >= _visible.Length) return;
            var station = _visible[grid.SelectedIndex].Station;
            if (_scope == station) return;
            _model.Select(station);
            SetScope(station);
            StationScroll.BringIntoView(Cards[station]);
        };
        _reviewResize = grid.Observe(Control.BoundsProperty, e =>
        {
            if (e.NewValue.Size != e.OldValue.Size) FitReview();
        });
    }

    private void DisposeReview()
    {
        _reviewResize?.Dispose();
        _reviewBinding?.Dispose();
    }

    private void FitReview()
    {
        var grid = ReviewGrid;
        bool small = _compact == true;
        float width = Math.Max(356, grid.Bounds.Width - 16);
        grid.HeaderHeight = small ? 30 : 36;
        float available = Math.Max(0, grid.Bounds.Height - grid.HeaderHeight);
        float target = small ? 34 : width > 860 ? 46 : 41;
        grid.ItemHeight = available < target ? target : available / MathF.Floor(available / target);
        grid.FontSize = small ? 14 : 15;
        grid.SelectionColor = Color.FromRgb(0xDEEDFF);
        float station = Math.Clamp(MathF.Round(width * .105f), 48, 108);
        float verdict = small ? 64 : 86;
        float reading = MathF.Round(width * (small ? .19f : .22f));
        float limits = MathF.Round(width * .245f);
        float item = width - station - verdict - reading - limits;
        grid.ColumnDefinitions = [
            new("station", "工位", station),
            new("item", small ? "测量项" : "测量项目 / 说明", item),
            new("reading", "实测值", reading),
            new("limits", "规格范围", limits),
            new("verdict", "判定", verdict)
        ];
        for (int i = grid.FirstRealizedIndex; i >= 0 && i < grid.FirstRealizedIndex + grid.RealizedCount; i++)
            if (i < _visible.Length && grid.GetRealizedItem(i) is DataGridRow row) Display(row, _visible[i]);
    }

    private void RefreshCard(string id)
    {
        bool active = _model.Independent || !HasReview ? _model.Selected == id : _scope == id;
        _slotsById[id].Refresh(active);
    }

    private void HighlightScope()
    {
        foreach (var id in Cards.Keys) RefreshCard(id);
    }

    private void PickStation(string id)
    {
        if (_model[id].Job.CanEdit)
        {
            StationScroll.BringIntoView(Input(id));
            _window.Context.TryFocus(Input(id));
            return;
        }
        if (!HasReview || !Many) return;
        SetScope(id);
    }

    private void SetScope(string? id)
    {
        _scope = id;
        _issuesOnly = false;
        Transcript.Visible = false;
        BindReview();
        HighlightScope();
    }

    private void UpdateReview(bool reset = false)
    {
        var job = _model.Active;
        bool results = job?.Finished == true && job.PcsRows.Length == 0;
        if (!reset && results && job == _reviewJob)
        {
            // Receipt and interlock updates must not move the operator's selection.
            ReviewHeader();
            return;
        }
        if (!reset && !results && !HasReview)
        {
            ShowPlan();
            return;
        }
        _reviewJob = results ? job : null;
        _scope = null;
        _issuesOnly = false;
        _reviewBinding?.Dispose();
        _reviewBinding = null;
        _lines = _visible = [];
        Transcript.Visible = false;
        Transcript.Text = "";
        _view.Find<Grid>("ReviewPanel").Visible = results;
        _view.Find<ScrollViewer>("LegacyDetails").VerticalOffset = 0;
        if (results)
        {
            _view.Find<Button>("PlanKey").Visible = false;
            _configuration = false;
            _lines = ReviewLine.For(_model.Independent ? job!.Stations : _model.ScanOrder.Select(id => _model[id]));
            BindReview();
        }
        else
        {
            _view.Find<TextBlock>("Identity").Text = _view.Find<TextBlock>("Explanation").Text = "";
            _view.Find<TextBlock>("Identity").ToolTipText = _view.Find<TextBlock>("Explanation").ToolTipText = "";
            _view.Find<Button>("IssueKey").Visible = false;
            _view.Find<Button>("AllKey").Visible = false;
            _view.Find<Button>("RecordKey").Visible = false;
            ShowPlan();
        }
        HighlightScope();
    }

    private void ShowPlan()
    {
        _view.Find<ScrollViewer>("LegacyDetails").Visible = _model.PcsRows.Length == 0;
        var plan = _view.Find<Border>("PlanPreview");
        var key = _view.Find<Button>("PlanKey");
        key.Visible = plan.Child != null && _model.PcsRows.Length == 0;
        key.Text = _configuration ? "返回流程" : "配置详情";
        plan.Visible = key.Visible && !_configuration;
        _view.Find<TextBlock>("FlowText").Visible = !plan.Visible;
        _view.Find<TextBlock>("FlowText").Text = _model.Running
            ? _model.Status + "\n\n" + _model.Overview : _model.Details;
        _model.DetailHeading = _model.PcsRows.Length > 0 ? "复算明细" :
            _model.Independent ? $"工位 {_model.Selected}  ·  测试流程" :
            _model.NeedsCheck ? "准备检查" : "测试流程";
    }

    private void ShowRecord(bool open)
    {
        Transcript.Visible = open;
        if (open)
        {
            Transcript.Text = _model.Details.Length > 0 ? _model.Details : _model.Status;
            Transcript.Select(0, 0);
            _window.Context.TryFocus(Transcript);
        }
        ReviewHeader();
        if (!open) _window.Context.TryFocus(ReviewGrid);
    }

    private void ReviewHeader()
    {
        bool log = Transcript.Visible;
        var back = _view.Find<Button>("AllKey");
        back.Visible = !log && _scope != null;
        var filter = _view.Find<Button>("IssueKey");
        filter.Visible = !log && (_issuesOnly || _visible.Any(r => r.Attention) && _visible.Any(r => !r.Attention));
        filter.Text = _issuesOnly ? "取消筛选" : "只看问题";
        var record = _view.Find<Button>("RecordKey");
        record.Visible = true;
        record.Text = log ? "返回明细" : Many ? "整批记录" : "运行记录";
        _view.Find<ScrollViewer>("LegacyDetails").Visible = false;
        _view.Find<Grid>("ReviewPanel").Visible = !log;
        string title = Many && _scope == null ? "批次明细" : $"工位 {_scope ?? _model.Selected}";
        _model.DetailHeading = log ? Many ? "整批运行记录" : "运行记录" :
            title + (_compact == true ? "" : _issuesOnly ? $"    {_visible.Length} 条问题" : $"    {_visible.Length} 条");
    }

    private void BindReview()
    {
        _reviewBinding?.Dispose();
        _visible = _scope == null && !_issuesOnly ? _lines : _lines.Where(r =>
            (_scope == null || r.Station == _scope) && (!_issuesOnly || r.Attention)).ToArray();
        ReviewHeader();
        var grid = ReviewGrid;
        grid.HorizontalOffset = grid.VerticalOffset = 0;
        var rows = _visible;
        _reviewBinding = grid.Connect(Enumerable.Range(0, rows.Length), i => i, i =>
        {
            var row = new DataGridRow();
            for (int n = 0; n < 5; n++)
                row.Add(new TextBlock { Wrap = false, ScrollOnOverflow = true, VerticalAlignment = Alignment.Center });
            Display(row, rows[i]);
            return row;
        }, (row, i) => Display((DataGridRow)row, rows[i]));
        if (rows.Length > 0) grid.SelectedKey = 0;
        ReadSelection();
    }

    private void Display(DataGridRow row, ReviewLine line)
    {
        void Cell(int column, string text, Color? color = null)
        {
            var cell = (TextBlock)row.Children[column];
            cell.ScrollOnOverflow = true;
            cell.ToolTipText = cell.Text = string.IsNullOrEmpty(text) ? "—" : text;
            cell.Foreground = color;
        }
        var tone = RunnerTone.For(line.Status);
        Cell(0, line.Station, RunnerTone.Neutral.Ink);
        string item = line.Load == "" ? line.Item : _compact == true ? line.ShortItem :
            $"{line.ShortItem}    ·    {line.Load}";
        Cell(1, item, line.IsDiagnostic ? tone.Ink : null);
        Cell(2, line.Reading, line.Attention ? tone.Ink : null);
        Cell(3, line.Rule, RunnerTone.Neutral.Ink);
        Cell(4, line.Status, tone.Ink);
    }

    private void ReadSelection()
    {
        int index = ReviewGrid.SelectedIndex;
        if ((uint)index >= _visible.Length) return;
        var line = _visible[index];
        var title = _view.Find<TextBlock>("Identity");
        var detail = _view.Find<TextBlock>("Explanation");
        _view.Find<Border>("SelectionMark").BackgroundColor = RunnerTone.For(line.Status).Ink;
        var result = _model[line.Station].Result;
        string context = line.Load == "" ? "" : "    ·    负载 " + line.Load;
        if (result != null && line.IsDiagnostic) context += $"    ·    {result.Steps} 步    ·    {result.Rows.Length} 项读数";
        title.ToolTipText = title.Text = $"工位 {line.Station}    {line.Serial}    ·    {line.Status}{context}";
        detail.ToolTipText = detail.Text = line.IsDiagnostic ? line.Item :
            $"{line.Item}    {line.Reading}    ·    {line.Rule}    {line.Deviation}".TrimEnd();
    }
}
