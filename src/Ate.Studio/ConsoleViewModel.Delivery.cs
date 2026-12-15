using SimpleSharp.Gui.Mvvm;

namespace Ate;

public sealed partial class ConsoleViewModel
{
    [Command]
    private void Statistics()
    {
        if (HistoryLoading) return;
        var summary = QualitySummary.From(_index.Rows);
        string rate = summary.First == 0 ? "—" : ((double)summary.FirstPassed / summary.First).ToString("P1");
        ArchiveTrace = false;
        ArchiveChanged?.Invoke();
        HistoryHeader = "当前查询范围    /    仅仿真统计";
        HistoryText = $"模拟运行    {summary.Total} 次      合格    {summary.Passed}      超限    {summary.Failed}      待复核    {summary.Review}\n\n" +
            $"首测通过    {summary.FirstPassed} / {summary.First}     {rate}\n" +
            $"复测    {summary.Total - summary.First} 次     其他用途或无仿真身份    {summary.Excluded} 次\n\n" +
            "按查询范围内每个显式复测组的首次记录计算。无组记录逐次计件。\n" +
            "执行异常、取消和证据不全列入待复核。点“步骤 / 日志”返回记录。";
    }

    [Command]
    private void Deliver()
    {
        if (HistoryLoading || _archived == null || !Engineer) return;
        var key = _index.Rows[_cursor].Key;
        HistoryLoading = true;
        HistoryHeader = "正在核验记录与本地数据包…";
        ArchiveChanged?.Invoke();
        Pending = Task.Run(async () =>
        {
            string message;
            try
            {
                var receipt = await new LocalDelivery(_storage).DeliverAsync(key);
                message = $"本地交付已核验    {receipt.Key.Run:N}";
            }
            catch (Exception error) { message = "交付未完成    " + error.Message; }
            _dispatcher.TryPost(() => { HistoryHeader = message; HistoryLoading = false; });
        });
    }
}
