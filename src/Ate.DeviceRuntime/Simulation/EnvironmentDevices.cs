using System.Collections.Concurrent;
using Ate.Devices;
using Ate.DeviceSdk;
using Ate.Visual;
using SimpleSharp.TestEngine;
using SimpleSharp.TestEngine.Communication;

namespace Ate.Simulation;

internal sealed partial class SimulationBatch
{
    // Only segmented programs own an environment. Each batch has its own engine catalog,
    // but borrows the same verified session and communication service for a physical device.
    private readonly EnvironmentSession? _environment;
    private readonly SemaphoreSlim _opening = new(1,1);
    private readonly Dictionary<string,ITestScopedDeviceSession> _sessions = [];
    private readonly ConcurrentDictionary<string,IScpiService> _buses = new();
    private bool _closed;

    private sealed class Borrowed(ITestScopedDeviceSession physical, EnvironmentSession owner, BoundDevice device)
        : ITestScopedDeviceSession
    {
        public TestDeviceIdentity Identity => physical.Identity;
        public Task<bool> VerifySafeStateAsync(CancellationToken token) =>
            owner.VerifyConnection(device.Resource,device.Composite != null || device.Driver.Domain.Cleanup!=null,physical.VerifySafeStateAsync,token);
        public Task<IReadOnlyDictionary<string,TestValue>> ExecuteAsync(TestDeviceOperation operation,
            string method, IReadOnlyDictionary<string,TestValue> inputs, CancellationToken token) =>
            physical.ExecuteAsync(operation,method,inputs,token);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private async Task<ITestDeviceSession> BorrowAsync(BoundDevice device, Func<Task<ITestDeviceSession>> open,
        CancellationToken token)
    {
        await _opening.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_closed,this);
            if (!_sessions.TryGetValue(device.Id,out var physical))
            {
                var session=await open().ConfigureAwait(false);
                if (session is not ITestScopedDeviceSession scoped)
                {
                    await session.DisposeAsync().ConfigureAwait(false);
                    throw new InvalidOperationException("分时设备需要受控通信会话。");
                }
                _sessions.Add(device.Id,physical=scoped);
                _environment!.Event("建立通信会话",key:device.Resource);
            }
            else _environment!.Event("复用通信会话",key:device.Resource);
            return new Borrowed(physical,_environment,device);
        }
        catch (Exception e) when (e is not OutOfMemoryException && !_closed)
        {
            _environment!.Trip("通信会话建立未确认",device.Resource);
            throw;
        }
        finally { _opening.Release(); }
    }

    public async Task RestoreAsync(BoundDevice device, DeviceLeaseCapabilities grant, CancellationToken token)
    {
        if (_policies.TryGetValue(device.Id,out var policy))
        {
            await policy.RestoreAsync(grant,token).ConfigureAwait(false);
            return;
        }
        if (device.Composite != null)
        {
            await _composites[device.Id].Reset(token);
            return;
        }
        var bus=_buses[device.Id];
        bool source=device.Driver.Domain==SimulationRuntime.Source || device.Driver.Domain==StandardDomains.Ac;
        string state=source?"OUTP":"INP", setting=source?"VOLT":"CURR";
        await bus.CommandAsync(state+" OFF",token).ConfigureAwait(false);
        if (await bus.QueryAsync("*OPC?",token).ConfigureAwait(false)!="1" ||
            await bus.QueryAsync(state+"?",token).ConfigureAwait(false)!="0")
            throw new IOException("未确认输出关闭，禁止交接。");
        await bus.CommandAsync(setting+" 0",token).ConfigureAwait(false);
        if (device.Driver.Domain==StandardDomains.Ac)
        {
            await bus.CommandAsync("FREQ 50",token).ConfigureAwait(false);
            if (await bus.QueryAsync("*OPC?",token).ConfigureAwait(false)!="1" ||
                await bus.QueryAsync("READ:AC?",token).ConfigureAwait(false)!="0,50,0")
                throw new IOException("交流输出未确认复位。");
            return;
        }
        if (await bus.QueryAsync("*OPC?",token).ConfigureAwait(false)!="1" ||
            await bus.QueryNumberAsync(setting+"?",token).ConfigureAwait(false)!=0 ||
            await bus.QueryAsync(state+"?",token).ConfigureAwait(false)!="0")
            throw new IOException("未确认输出关闭和设定清零，禁止交接。");
    }

    private async Task CloseSessionsAsync(List<Exception> failures)
    {
        if (_environment==null) return;
        await _opening.WaitAsync().ConfigureAwait(false);
        try
        {
            _closed=true;
            foreach (var (id,session) in _sessions.Reverse())
            {
                var resource=_unique.Single(d=>d.Id==id).Resource;
                try
                {
                    await session.DisposeAsync().ConfigureAwait(false);
                    _environment.Event("关闭通信会话",key:resource);
                }
                catch (Exception e)
                {
                    failures.Add(e);
                    try { _environment.Trip("通信关闭未确认",resource); }
                    catch (Exception secondary) { failures.Add(secondary); }
                }
            }
            _sessions.Clear();
        }
        finally { _opening.Release(); }
    }
}
