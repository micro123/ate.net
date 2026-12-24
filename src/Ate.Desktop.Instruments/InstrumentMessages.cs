using System.Net.Sockets;
using SimpleSharp.Communication;

namespace Ate.Desktop;

internal static class InstrumentMessages
{
    internal static string Scope(Exception error)
    {
        // Connection failures can be wrapped when the communication session rolls back.
        if (error is AggregateException { InnerException: { } cause }) return Scope(cause);
        if (error is InvalidDataException or ArgumentException) return error.Message;
        var root = error.GetBaseException();
        if (root is SocketException { SocketErrorCode: SocketError.ConnectionRefused })
            return "连接被拒绝，请检查示波器的 LAN / SCPI 监听和端口。";
        if (error is CommunicationException { Diagnostic.Code: CommunicationError.OpenFailed })
            return "无法建立 TCP 连接，请检查示波器的地址、端口和 SCPI 服务。";
        // The receiver closes after an invalid header. Its quota diagnosis takes precedence over the wait timeout.
        if (root is CommunicationException { Diagnostic.Code: CommunicationError.ResourceLimit })
            return "应答超出接收上限，请减小存储深度。";
        if (error is CommunicationException { Diagnostic.Code: CommunicationError.Timeout } or TimeoutException)
            return "查询超时，请检查网络、SCPI 回显及触发条件。";
        if (error is CommunicationException { Diagnostic.Code: CommunicationError.ProtocolDesynchronized })
            return "SCPI 应答格式错误或传输中断，请检查回显和设备连接后重试。";
        return root.Message;
    }

    internal static string Generator(Exception error)
    {
        var root = error.GetBaseException();
        if (root is InvalidDataException or ArgumentException) return root.Message;
        if (root is UnauthorizedAccessException) return "无法访问串口，请检查权限或是否被其他程序占用。";
        if (root is FileNotFoundException) return "找不到串口，请核对名称和 USB 连接。";
        if (error is CommunicationException { Diagnostic.Code: CommunicationError.Timeout } || root is TimeoutException)
            return "串口查询超时，请核对设备和连接。";
        return "无法读取信号源，请检查串口和设备。 " + root.Message;
    }
}
