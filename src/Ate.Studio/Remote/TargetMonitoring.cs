using Ate.Remote;
using SimpleSharp.TestEngine;

namespace Ate.Views;

public sealed partial class RemoteWorkspace
{
    private sealed record Source(string Id, Guid? Job, Guid? Batch, Guid? Run, string Phase, string? Verdict, bool Debug)
    {
        internal string Label => (Debug ? "调试 " : "工位 ") + Id;
    }

    private readonly Queue<Sample> _recent = [];
    private readonly Queue<Feed> _deferred = [];
    private bool _resync;
    private Source[] _sources = [];
    private Source? _watch;
    private bool _gap;
    private Guid? _selectedDebug;
    private RunDetail? _result;
    private Remote.History? _history;
    private int _offset;

    private void InitMonitoring()
    {
        WatchPick.SelectionChanged += (_,_) =>
        {
            if (_binding) return;
            _watch = _sources.ElementAtOrDefault(WatchPick.SelectedIndex);
            DrawLive(reset:true);
        };
        ResultPick.SelectionChanged += (_,_) =>
        {
            if (!_binding) { ResetResult(); DrawResults(); }
        };
        ResultView.EmptyMessage = "选择本次调试，或查阅现场允许的归档";
        LiveView.EmptyMessage = "等待工位读数";
    }

    private void Subscribe(Subscription value, bool resumed = false)
    {
        _subscription = value.SubscriptionId;
        _resync = false;
        if (!resumed)
        {
            _recent.Clear();
            _gap = value.Gap;
        }
        Apply(value.Snapshot,value.Recent);
        // Processing a frame can start another resubscription, which must
        // never consume the same frame again in this drain.
        var pending = _deferred.ToArray();
        _deferred.Clear();
        foreach (var feed in pending) Receive(feed);
    }

    private void Receive(Feed feed)
    {
        if (_resync)
        {
            if (_deferred.Count >= 12) { _deferred.Clear(); feed = feed with { Gap=true }; }
            _deferred.Enqueue(feed);
            return;
        }
        if (feed.SubscriptionId != _subscription || _state == null) return;
        bool policy = _state.Policy != feed.Snapshot.Policy;
        if (policy || feed.Gap)
        {
            ClearResults();
            if (_reading) _work?.Cancel();
            _resync = true;
            _state = feed.Snapshot;
            _recent.Clear();
            _gap = true;
            DrawLive(reset:true);
            Draw();
            Say(policy ? "现场权限已变，正在重新订阅。" : "实时记录存在缺口，正在读取最新值。",true);
            if (Client is { } client) _ = RefreshSubscription(client);
            return;
        }
        if (feed.Snapshot.Revision < _state.Revision || feed.Snapshot.ThroughSeq < _state.ThroughSeq) return;
        Apply(feed.Snapshot,feed.Events);
    }

    private async Task RefreshSubscription(RemoteClient client)
    {
        try
        {
            var subscription = await client.Call<Subscription>("Subscribe",new Subscribe());
            _dispatcher.TryPost(() =>
            {
                if (_closed || Client != client) return;
                Subscribe(subscription with { Gap=true });
            });
        }
        catch (Exception e) when (e is not OutOfMemoryException) { client.Dispose(); }
    }

    private void Apply(Snapshot view, Sample[] samples)
    {
        if (_state != null && _state.StationProfileHash != view.StationProfileHash && !Locked)
        {
            SetPlan(null);
            _recent.Clear();
            Say("台架配置已更换，请刷新候选包和工位计划。",true);
        }
        _state = view;
        var sources = view.Stations.Select(s =>
            new Source(s.StationId,s.JobId,s.BatchId,s.StationRunId,s.Phase,s.Verdict,false)).ToList();
        if (view.Debug is { } debug)
            sources.Add(new(debug.StationId,debug.DebugId,debug.BatchId,debug.StationRunId,debug.Phase,debug.Verdict,true));
        var previous = _watch;
        var keys = sources.Select(s => (s.Id,s.Batch,s.Run)).ToHashSet();
        if (!_sources.Select(s => s.Label).SequenceEqual(sources.Select(s => s.Label)))
        {
            _binding = true;
            WatchPick.Items = sources.Select(s => s.Label).ToArray();
            _binding = false;
        }
        _sources = sources.ToArray();
        _watch = sources.FirstOrDefault(s => s.Id == previous?.Id && s.Debug == previous.Debug)
            ?? sources.FirstOrDefault(s => s.Batch != null) ?? sources.FirstOrDefault();
        // The first control reply can precede the subscription event that
        // adds a debug row. Follow this debug once as soon as its row exists.
        if (_attempt?.DebugId is { } target && _selectedDebug != target &&
            sources.FirstOrDefault(s => s.Debug && s.Job == target) is { } activeRow)
        {
            _watch = activeRow;
            _selectedDebug = target;
        }
        _binding = true;
        WatchPick.SelectedIndex = _watch == null ? -1 : Array.IndexOf(_sources,_watch);
        _binding = false;
        if (_recent.Count > 0)
        {
            int count = _recent.Count;
            for (int i = 0; i < count; i++)
            {
                var item = _recent.Dequeue();
                if (keys.Contains((item.StationId,item.BatchId,item.StationRunId))) _recent.Enqueue(item);
            }
        }
        foreach (var sample in samples)
        {
            if (!keys.Contains((sample.StationId,sample.BatchId,sample.StationRunId))) continue;
            if (_recent.Count >= 2048) { _recent.Dequeue(); _gap = true; }
            _recent.Enqueue(sample);
            if (!Debugging || view.Debug is not { } active || sample.BatchId != active.BatchId ||
                sample.StationRunId != active.StationRunId || _attempt?.Station != sample.StationId) continue;
            if (_attempt.DebugId == active.DebugId) _desk.Received(sample);
            else if (_attempt.DebugId == null)
            {
                if (_early.Count >= 2048) _early.Dequeue();
                _early.Enqueue(sample);
            }
        }
        if (view.Debug != null) UpdateDebug(view.Debug);
        DrawLive(reset:previous?.Batch != _watch?.Batch || previous?.Run != _watch?.Run);
        Draw();
    }

    private void SelectLiveDebug(DebugState debug)
    {
        int index = Array.FindIndex(_sources,s => s.Debug && s.Batch == debug.BatchId);
        if (index >= 0)
        {
            _selectedDebug = debug.DebugId;
            WatchPick.SelectedIndex = index;
        }
    }

    private void ClearLive()
    {
        _watch = null;
        _selectedDebug = null;
        _sources = [];
        _deferred.Clear();
        _recent.Clear();
        _gap = _resync = false;
        _binding = true;
        WatchPick.Items = Array.Empty<string>();
        WatchPick.SelectedIndex = -1;
        _binding = false;
        DrawLive(reset:true);
    }

    private void DrawLive(bool reset = false)
    {
        if (_watch == null)
        {
            StationStatus.Text = "现场尚未装载工位计划";
            LastReading.Text = "";
            LiveView.Show([],true,reset:true);
            return;
        }
        var row = _watch;
        string batch = row.Batch?.ToString("N")[..8] ?? "—";
        string outcome = row.Verdict == null ? "" : "    " + VerdictText(row.Verdict);
        StationStatus.Text = $"{StatusText.Phase(row.Phase)}{outcome}    批次 {batch}" + (_gap ? "    ·    记录有缺口" : "");
        StationStatus.ToolTipText = $"{row.Batch:N}   /   {row.Run:N}";
        if (_page != 2 && !reset) return;
        var readings = _recent.Where(s => s.BatchId == row.Batch && s.StationRunId == row.Run && s.StationId == row.Id).ToArray();
        var last = readings.LastOrDefault();
        LastReading.Text = last == null ? "" : $"{(last.Seq == 0 ? "最近值" : "接收")}   {last.Received.ToLocalTime():HH:mm:ss.fff}";
        LiveView.EmptyMessage = row.Batch == null ? "当前工位没有执行中的任务" :
            !row.Debug && _state?.Effective?.Format == RunPackage.Format ? "脚本运行结束后可在结果回放中查看读数" : "暂无已开放的测量值";
        LiveView.Show(Series(readings.Select(s => new StepReading(s.Node,s.InvocationId,s.Value,s.Unit,s.Verdict))),
            true,reset:reset);
    }

    private static TestVerdict Verdict(string text) =>
        Enum.TryParse<TestVerdict>(text,true,out var value) ? value : TestVerdict.Indeterminate;

    private static string VerdictText(string text) => Verdict(text) switch
    {
        TestVerdict.Fail => "超限", TestVerdict.Pass => "合格", TestVerdict.NotEvaluated => "未判定", _ => "待复核"
    };

    private static MeasurementSeries[] Series(IEnumerable<StepReading> readings) => readings
        .Where(s => s.Value is { } v && double.IsFinite(v))
        .GroupBy(s => (s.Id,s.Unit))
        .Select(g => new MeasurementSeries(g.Key.Id + "/" + g.Key.Unit,g.Key.Id,g.Key.Unit ?? "",
            g.Select(s => s.Value!.Value).ToArray(),g.Key.Id,verdicts:g.Select(s => Verdict(s.Verdict)).ToArray()))
        .ToArray();

    private void DrawResults()
    {
        bool free = Online && !_resync && !Working;
        bool history = free && _state?.AllowHistory == true;
        HistoryKey.IsEnabled = history;
        HistoryKey.ToolTipText = history ? "读取已核验的历史结果" : "在 Runner 允许调阅其他批次归档";
        OlderKey.IsEnabled = history && _offset > 0;
        NewerKey.IsEnabled = history && _history?.Next != null;
        LastKey.IsEnabled = free && _previousDebug?.StationRunId != null;
        ResultPick.IsEnabled = history && _history?.Items.Length > 0;
        ReadKey.IsEnabled = ResultPick.IsEnabled && ResultPick.SelectedIndex >= 0;
        WavePick.IsEnabled = WaveKey.IsEnabled = free && _result?.Waves.Length > 0;
    }

    private void ResetResult()
    {
        _result = null;
        ResultInfo.Text = "";
        WavePick.Items = Array.Empty<string>();
        ResultView.Show([],reset:true);
    }

    private void ClearResults()
    {
        _history = null;
        _offset = 0;
        ResultPick.Items = Array.Empty<string>();
        ResetResult();
    }

    private void LastResult()
    {
        if (_previousDebug is { StationRunId:{ } run } last)
            Read(new(last.BatchId, run),_lastQuery);
    }

    private void History(int direction)
    {
        if (Client is not { Connected:true } client || _state?.AllowHistory != true) return;
        int offset = direction switch { <0 => Math.Max(0,_offset-24), >0 => _history?.Next ?? _offset, _ => 0 };
        Work("正在核对归档…", token => client.Call<Remote.History>("History",new Remote.Page(offset),token), page =>
        {
            ResetResult();
            _history = page;
            _offset = offset;
            ResultPick.Items = page.Items.Select(s =>
                $"{s.Started.ToLocalTime():MM-dd HH:mm:ss}  {s.StationId}  {VerdictText(s.Verdict)}  {s.BatchId.ToString("N")[..8]}").ToArray();
            ResultPick.SelectedIndex = page.Items.Length == 0 ? -1 : 0;
            Say($"第 {offset/24+1} 页    {page.Items.Length} 条    处理中 {page.Processing}    不可用 {page.Unavailable}");
        },reading:true);
    }

    private void ReadResult()
    {
        if (_history?.Items.ElementAtOrDefault(ResultPick.SelectedIndex) is { } row)
            Read(new(row.BatchId,row.StationRunId));
    }

    private void Read(RunQuery query, StatusQuery? own = null)
    {
        if (Client is not { Connected:true } client) return;
        ResetResult();
        Work("正在读取工位结果与测量步骤…",async token =>
        {
            // On a new connection prove that this was our own operation.
            // Do not require or silently request access to the operator archive.
            if (own != null)
            {
                var completed = await client.Call<Operation>("OperationStatus",own,token);
                Protocol.Require(completed.BatchId == query.BatchId,"UnknownDebug");
            }
            List<StepReading> steps = [];
            RunDetail page;
            do
            {
                page = await client.Call<RunDetail>("Result",query with { Offset=steps.Count },token);
                steps.AddRange(page.Steps);
                Protocol.Require(steps.Count <= 100_000 && page.Summary.BatchId == query.BatchId &&
                    page.Summary.StationRunId == query.StationRunId &&
                    (page.Next == null || page.Next == steps.Count && page.Steps.Length > 0), "InvalidPage");
            } while (page.Next != null);
            return (detail:page with { Steps=steps.ToArray(),Next=null }, values:Series(steps));
        }, result =>
        {
            _result = result.detail;
            var row = _result.Summary;
            ResultInfo.Text = $"{row.StationId}    {VerdictText(row.Verdict)}    {StatusText.Phase(row.State.ToLowerInvariant())}   ·   {(row.Integrity && row.Report ? "已核验" : "部分记录")}";
            ResultInfo.ToolTipText = $"{row.BatchId:N}    /    {row.StationRunId:N}    ·    {row.PackageId}";
            ResultView.Show(result.values,reset:true);
            WavePick.Items = _result.Waves.Select((w,i) => $"波形 {i+1}   {w.Samples} 点").ToArray();
            WavePick.SelectedIndex = _result.Waves.Length > 0 ? 0 : -1;
            Say($"已读 {_result.Steps.Length} 步    ·    现场编号、回执和原始日志未开放。");
        },reading:true);
    }

    private void ReadWave()
    {
        if (Client is not { Connected:true } client || _result?.Waves.ElementAtOrDefault(WavePick.SelectedIndex) is not { } wave)
            return;
        var run = _result.Summary;
        Work("正在读取并核验波形…",async token =>
        {
            var bytes = await client.Download(new(run.BatchId,run.StationRunId,wave.Id),token);
            Protocol.Require(wave.Samples is >0 and <=1_000_000 && bytes.Length == wave.Samples * sizeof(double),
                "TransferMismatch");
            var values = new double[wave.Samples];
            for (int i = 0; i < values.Length; i++)
                values[i] = System.Buffers.Binary.BinaryPrimitives.ReadDoubleLittleEndian(bytes.AsSpan(i*sizeof(double)));
            return MeasurementSeries.FromSamples("wave/"+wave.Id,"波形",wave.Unit,values,wave.Period*1000,0,token:token);
        }, series =>
        {
            ResultView.Show([series],reset:true);
            Say($"已核验波形    {series.Count} 点    ·    {series.Unit}");
        },reading:true);
    }
}
