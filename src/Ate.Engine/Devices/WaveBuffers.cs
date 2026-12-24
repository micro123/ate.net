using System.Collections.Concurrent;
using SimpleSharp.TestEngine;

namespace Ate.Devices;

// A per-batch transfer, not a file handle or a device-controlled reference.
internal sealed class WaveBuffers
{
    private readonly ConcurrentDictionary<(string Device, string Operation),DeviceResult> _data = new();

    internal TestValue Store(BoundDevice device, TestDeviceOperation operation, string channel,
        double[] samples, double period)
    {
        if (samples.Length is < 2 or > DeviceSampling.MaxNative || !double.IsFinite(period) || period <= 0 ||
            samples.Any(v => !double.IsFinite(v)))
            throw new InvalidDataException("采样点数、采样周期或幅值无效。");
        var receipt = operation.Id.ToString("N");
        if (!_data.TryAdd((device.Id,receipt), new(samples.Max(Math.Abs), samples,
            new(channel, samples.Length, period, "DC", Native:true))))
            throw new InvalidDataException("重复的采集回执。");
        return TestValue.String(receipt);
    }

    internal DeviceResult Take(BoundDevice device, string receipt, DeviceSampling spec)
    {
        if (!_data.TryRemove((device.Id,receipt),out var result) || result.Sampling!.Channel != spec.Channel ||
            result.Sampling.Coupling != spec.Coupling)
            throw new InvalidDataException("波形回执缺失、已消费或通道不符。");
        return result;
    }
}
