using Ate.Visual;

namespace Ate;

public sealed partial class VisualDesk
{
    internal Func<string[]>? ChooseRecordings;
    internal Func<string?>? ChooseCsvTemplates;

    private void ExportPcsTemplates(PcsPlan plan, int[] selected)
    {
        if (ChooseCsvTemplates?.Invoke() is not { } path) return;
        int count = PcsCsv.ExportTemplates(plan,selected,path);
        Status = $"已导出 {count} 组模板及 manifest.json 工况清单";
    }

    private void ImportPcsRecordings(PcsPlan plan, int[] selected)
    {
        if (ChooseRecordings?.Invoke() is not { Length: > 0 } files) return;
        PcsWork("正在批量导入 CSV", token =>
        {
            int done = 0;
            var progress = PcsProgress(token,"正在导入");
            return Task.FromResult(PcsCsv.ImportBatch(plan,selected,files,token,id => progress(id,++done)));
        }, next =>
        {
            Edit(Project with { Pcs = next });
            _csvDraft = null;
            Status = $"已导入 {files.Length} 组回放记录，请复核方向和单位";
            Log.Write("记录",Status);
        });
    }

    private Action<string,int> PcsProgress(CancellationToken token, string title, int? total = null)
    {
        long last = -1;
        return (id,count) =>
        {
            if (Environment.TickCount64 - last < 120) return;
            last = Environment.TickCount64;
            string number = total == null ? $"第 {count} 组" : $"{count} / {total} 组";
            string text = $"{title} {id}    {number}    可点击停止";
            _dispatcher.TryPost(() =>
            {
                if (_stop?.Token == token && !token.IsCancellationRequested) Status = text;
            });
        };
    }

    private void SimulatePcsCases(PcsPlan plan, int[] selected)
    {
        if (selected.Length == 0) throw new InvalidDataException("尚未启用检测项目");
        PcsWork("正在生成仿真工况", token =>
        {
            var next = plan;
            int done = 0;
            var progress = PcsProgress(token,"正在生成");
            foreach (int n in selected)
                next = next.SimulateMissing(n, token, id => progress(id,++done));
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
        Pending = Task.Run(async () =>
        {
            T value = default!;
            string? error = null;
            try { value = await task(token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { error = ex.Message; }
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
