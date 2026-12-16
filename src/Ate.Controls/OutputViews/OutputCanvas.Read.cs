using Ate.Outputs;
using SimpleSharp.Gui;

namespace Ate.Controls;

public sealed partial class OutputCanvas
{
    private readonly record struct ReadKey(OutputIdentity Source, string Reference);
    private sealed class Request
    {
        internal readonly CancellationTokenSource Stop = new();
        internal MeasurementSeries? Series;
        internal string Error = "";
        internal int Cursor = -1;
        internal bool Done;
    }
    private readonly Dictionary<ReadKey,Request> _requests = [];
    private readonly Dictionary<string,(ReadKey Key,ViewContent Data)> _bound = [];
    private readonly Dictionary<string,(ReadKey Key,OutputCell Cell)> _drill = [];
    public bool Loading => _requests.Values.Any(r => !r.Done);
    public int Cursor(string id) => _bound.TryGetValue(id,out var pair) && _requests.TryGetValue(pair.Key,out var request)
        ? request.Cursor : -1;

    private Request Read(OutputSnapshot snap, ReadKey key)
    {
        if (_requests.TryGetValue(key,out var found)) return found;
        var dispatcher = Dispatcher ?? Application.Current?.Dispatcher ??
            throw new InvalidOperationException("通道视图需要界面线程");
        var work = _requests[key] = new Request();
        var token = work.Stop.Token;
        _ = Task.Run(() =>
        {
            MeasurementSeries? series = null;
            string error = "";
            try { series = snap.ReadSeries(key.Reference,token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                error = e is InvalidDataException ? e.Message : "记录不可用，请查看过程记录";
            }
            if (token.IsCancellationRequested) return;
            dispatcher.TryPost(() =>
            {
                if (_disposed || token.IsCancellationRequested || _requests.GetValueOrDefault(key) != work) return;
                work.Series = series;
                work.Error = error;
                work.Done = true;
                var targets = Page.Views.Where(v => _bound.TryGetValue(v.Id,out var link) && link.Key == key).ToArray();
                // Establish the trend's cursor before showing a dependent cursor reading.
                foreach (var v in targets.OrderByDescending(v => v.View == "trend"))
                    Present(v,work,_bound[v.Id].Data);
                foreach (var (id,link) in _drill.Where(p => p.Value.Key == key))
                    View(id).CompleteChannel(link.Cell,series,error);
            });
        });
        return work;
    }

    private void Present(PageView v, Request work, ViewContent data)
    {
        var s = work.Series;
        if (s == null)
        {
            View(v.Id).Show(data with { Cell = data.Cell with { Reason = work.Error } });
            return;
        }
        var range = v.Binding.Window?.Select(s) ?? (0,s.Count-1);
        if (v.View == "trend" && work.Cursor < 0) work.Cursor = range.Item2;
        View(v.Id).Show(data with { Series = s, Cursor = work.Cursor, First = range.Item1, Last = range.Item2 });
    }

    private void Drill(PageView view, OutputCell cell)
    {
        if (Source(view.Id) is not { } snap) return;
        var key = new ReadKey(snap.Identity,cell.Value!.Text!);
        _drill[view.Id] = (key,cell);
        if (Read(snap,key) is { Done:true } work) View(view.Id).CompleteChannel(cell,work.Series,work.Error);
    }

    // Raw sample indices are shared only by consumers of the same public reference in the same snapshot.
    public void Move(string id, int index)
    {
        if (!_bound.TryGetValue(id,out var link) || !_requests.TryGetValue(link.Key,out var request) ||
            request.Series == null || (uint)index >= request.Series.Count) return;
        request.Cursor = index;
        foreach (var (target,other) in _bound)
            if (other.Key == link.Key) View(target).Move(index);
    }

    private void Prune()
    {
        var used = _bound.Values.Select(b => b.Key).Concat(_drill.Values.Select(d => d.Key)).ToHashSet();
        foreach (var key in _requests.Keys.Where(k => !used.Contains(k)).ToArray())
        {
            var request = _requests[key];
            _requests.Remove(key);
            request.Stop.Cancel();
            request.Stop.Dispose();
        }
    }

    private void CancelReads()
    {
        _bound.Clear();
        _drill.Clear();
        Prune();
    }
}
