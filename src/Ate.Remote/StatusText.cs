namespace Ate.Remote;

internal static class StatusText
{
    internal static string Phase(string phase) => phase switch
    {
        "unbound" => "未装载", "idle" => "空闲", "preparing" => "准备中", "queued" => "排队",
        "admitting" => "准入中", "starting" => "启动中", "running" => "运行中", "waiting" => "等待仪器",
        "pausing" => "请求暂停", "paused" => "已暂停", "stopping" or "cancelling" => "停止中",
        "archiving" => "正在归档", "next" => "待换件", "review" => "待签收", "completed" => "已完成",
        "timedout" => "已超时", "cancelled" => "已取消", "interrupted" => "中断待复核", "error" => "执行错误",
        "pending" => "处理中", "rejected" => "已拒绝", _ => "状态未知"
    };
}
