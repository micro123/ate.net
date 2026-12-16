using Ate.Visual;
using SimpleSharp.Gui.Controls;

namespace Ate;

public sealed partial class VisualDesk
{
    private void SimulatePcsCases(PcsPlan plan, int[] selected)
    {
        if (selected.Length == 0) throw new InvalidDataException("尚未启用检测项目");
        PcsWork("正在生成仿真工况", token =>
        {
            var next = plan;
            long last = -1;
            int done = 0;
            foreach (int n in selected)
            {
                next = next.SimulateMissing(n, token, id =>
                {
                    done++;
                    if (Environment.TickCount64 - last < 120) return;
                    last = Environment.TickCount64;
                    string text = $"正在生成 {id}    第 {done} 组    可点击停止";
                    _dispatcher.TryPost(() =>
                    {
                        if (_stop?.Token == token && !token.IsCancellationRequested) Status = text;
                    });
                });
            }
            return Task.FromResult((next,done));
        }, result =>
        {
            if (result.done == 0) { Status = "没有可仿真的空白预设工况"; return; }
            Edit(Project with { Pcs = result.next });
            Status = $"已补充 {result.done} 组仿真记录，原有记录未改动";
            Log.Write("记录",Status);
        });
    }

    private void PcsWork<T>(string title, Func<CancellationToken,Task<T>> task, Action<T> apply)
    {
        var token = (_stop = new()).Token;
        Status = title + "，可点击停止";
        Transport();
        Shell.Find<Button>("Pause").IsEnabled = false;
        Pending = Task.Run(async () =>
        {
            T value = default!;
            string? error = null;
            try { value = await task(token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { error = ex.GetBaseException().Message; }
            _dispatcher.TryPost(() =>
            {
                _stop?.Dispose();
                _stop = null;
                Transport();
                Guard(() =>
                {
                    if (token.IsCancellationRequested) { Status = "已取消    " + title; return; }
                    if (error != null) throw new InvalidDataException(error);
                    apply(value);
                });
            });
        });
    }
}
