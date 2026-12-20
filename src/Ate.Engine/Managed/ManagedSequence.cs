using SimpleSharp.TestEngine;

namespace Ate.Scripts;

// A worker may request a new stimulus or submit a measurement. Only the parent can
// observe the virtual device, evaluate frozen limits, authorize early exit and shut down.
internal sealed class ManagedSequence : IAsyncDisposable
{
    private readonly ManagedImage _image;
    private readonly DebugPoint? _debug;
    private readonly StationInput _input;
    private readonly StationPlan? _stations;
    private readonly LabPlan _lab;
    private readonly ManagedContract _binding;
    private readonly (RecipeStep Step, int Number)[] _steps;
    private readonly Action<int>? _pointer;
    private ManagedWorker? _worker;
    private ManagedCall? _pending;
    private Exception? _pendingError;
    private int _index;
    private bool _powered, _loaded;
    private double? _voltage, _current;
    private double _wait;
    private readonly Queue<Reading> _readings = [];
    private sealed record Reading(string Label, string Unit, double Value, double Low, double High)
    {
        internal bool Pass => Value >= Low && Value <= High;
    }

    internal ManagedSequence(ManagedImage image, LabPlan lab, StationInput input, DebugPoint? debug,
        StationPlan? stations, Action<int>? pointer)
    {
        _image = image;
        _debug = debug;
        _input = input;
        _stations = stations;
        _pointer = pointer;
        int? index = stations?.Digest == null ? null : stations.Ids.IndexOf(input.Id) + 1;
        _lab = new VariableFrame(lab, input.Id, input.Serial, index).Resolved;
        _binding = ManagedContract.Bind(_lab);
        _steps = _lab.Sequence.Select((s,i) => (Step: s, Number: i + 1)).Where(r => r.Step.Enabled).ToArray();
    }

    internal sealed class Step(Func<string, ManagedSequence> session) : ITestStep
    {
        public Task<TestStepOutput> ExecuteAsync(TestStepContext context, CancellationToken token) =>
            session(context.Invocation.StationId).Execute(context, token);
    }

    private InstrumentPort Port(Route route) => _stations?.Port(_input.Id, route.Role) ??
        new(route.Resource.Replace("{station}", _input.Id), route.Channel, InstrumentAccess.Exclusive);

    private async Task<double> Device(TestStepContext context, Route route, string command, double argument, CancellationToken token)
    {
        var port = Port(route);
        using var lease = await VirtualLease.EnterAsync(port.LeaseKey, token, context.Invocation, _stations?.Waiting);
        _wait += lease.WaitMs;
        var result = await context.DeviceAsync(route.Driver, command, new Dictionary<string, TestValue>
        {
            ["argument"] = TestValue.Numeric(argument),
            ["role"] = TestValue.String(route.Role), ["resource"] = TestValue.String(port.Resource),
            ["channel"] = TestValue.String(port.Channel)
        }, token);
        return result["raw"].Number;
    }

    private async Task Cleanup(TestStepContext context, CancellationToken token)
    {
        // Attempt each independent shutdown and readback even if a previous one failed.
        var failures = new List<string>();
        foreach (var (route, operation) in new[] { (_binding.Load, "disableInput"), (_binding.Supply, "disableOutput"),
            (_binding.Load, "readInput"), (_binding.Supply, "readOutput") })
        {
            try
            {
                if (await Device(context, route, operation, 0, token) != 0) failures.Add(operation);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                failures.Add(operation + " " + e.Message);
            }
        }
        if (failures.Count != 0)
            throw new TestStepException("Cleanup", "C# 仿真台架未确认关闭。 " + string.Join(" / ", failures), stateKnown: false);
    }

    private async Task<TestStepOutput> Execute(TestStepContext context, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_pendingError != null) throw new TestStepException("Procedure", _pendingError.Message);
        try
        {
            if (_worker == null)
            {
                await context.RegisterCleanupAsync("managed-off", Cleanup, maximumDeviceOperations: 4);
                if (_input.Id == _lab.UnseatedStation) throw new InvalidDataException("模拟工装未就位。");
                _worker = new ManagedWorker(_debug);
                var start = new ManagedStart(_image, _input.Id, _input.Serial, _lab.Nominal,
                    _steps.Select(s => s.Step.Argument).ToArray(), _debug?.Plan);
                _pending = await _worker.Next(start, 0, token);
            }
            var (step, number) = _steps[_index];
            if (_readings.Count == 0)
            {
                _pointer?.Invoke(number);
                _wait = 0;
                await ReadPoint(context, step, token);
            }
            bool done = false;
            bool pointPassed = _pointPassed;
            var reading = _readings.Dequeue();
            if (_readings.Count == 0)
            {
                _index++;
                _voltage = _current = null;
                _loaded = false;
                try
                {
                    _pending = await _worker.Next(null, pointPassed ? 1 : 0, token);
                    done = _pending.Kind == "done";
                    if (done && _index != _steps.Length && pointPassed)
                        throw new InvalidDataException("测试过程提前返回，未完成全部启用的扫描点。");
                    if (!done && _index >= _steps.Length)
                        throw new InvalidDataException("测试过程超出已配置的扫描序列。");
                }
                catch (Exception ex) when (ex is InvalidDataException or TimeoutException)
                {
                    // Record all three observed values even if the next statement throws.
                    done = false;
                    _pendingError = ex;
                }
            }
            var port = Port(_binding.Meter);
            var values = new Dictionary<string,TestValue>
            {
                ["command"] = TestValue.String(_binding.Meter.Role + ".read"),
                ["argument"] = TestValue.Numeric(step.Argument), ["recipeNumber"] = TestValue.Numeric(number),
                ["label"] = TestValue.String($"{step.Item} / {reading.Label}"),
                ["item"] = TestValue.String(step.Item + "-" + reading.Unit),
                ["raw"] = TestValue.Numeric(reading.Value), ["value"] = TestValue.Numeric(reading.Value),
                ["unit"] = TestValue.String(reading.Unit), ["low"] = TestValue.Numeric(reading.Low),
                ["high"] = TestValue.Numeric(reading.High), ["resource"] = TestValue.String(port.Resource),
                ["channel"] = TestValue.String(port.Channel), ["waitMs"] = TestValue.Numeric(_wait, "ms"),
                ["done"] = TestValue.Bool(done)
            };
            return new(values, reading.Pass ? TestVerdict.Pass : TestVerdict.Fail);
        }
        catch (Exception e) when (e is InvalidDataException or TimeoutException)
        {
            throw new TestStepException("Managed", e.Message);
        }
    }

    private bool _pointPassed;
    private async Task ReadPoint(TestStepContext context, RecipeStep step, CancellationToken token)
    {
        for (int count = 0; count < 32; count++)
        {
            token.ThrowIfCancellationRequested();
            var call = _pending!;
            var args = call.Values;
            double response = 0;
            switch (call.Kind)
            {
                case "supply" when !_loaded && args is [>= 0 and <= 30]:
                    await Device(context, _binding.Supply, "setVoltage", args[0], token);
                    _powered = true;
                    break;
                case "load" when _powered && !_loaded && args is [>= 0 and <= 5] && args[0] == step.Argument:
                    await Device(context, _binding.Load, "setCurrent", args[0], token);
                    _loaded = true;
                    break;
                case "query:MEAS:VOLT?" when _loaded && args is []:
                    response = await Device(context, _binding.Meter, "measureVoltage", 0, token);
                    _voltage = response;
                    break;
                case "query:MEAS:CURR?" when _loaded && args is []:
                    response = await Device(context, _binding.Meter, "measureCurrent", 0, token);
                    _current = response;
                    break;
                case var command when (command == "check" || command == "check:" + step.Item) &&
                    _voltage is double v && _current is double a && args is [var voltage, var current, var power]:
                    if (voltage != v || current != a || power != v * a)
                        throw new InvalidDataException("驱动读数或功率与宿主独立回读不一致。");
                    _readings.Enqueue(new("输出电压", "V", v, step.Low, step.High));
                    _readings.Enqueue(new("负载电流", "A", a, step.Argument - .01, step.Argument + .01));
                    _readings.Enqueue(new("输出功率", "W", power, step.Low * a, step.High * a));
                    _pointPassed = _readings.All(r => r.Pass);
                    return;
                case "done":
                    throw new InvalidDataException("测试过程没有提交完整测量。");
                default:
                    throw new InvalidDataException($"扫描点 {_index + 1} 的操作、参数或测试项与台架不符，{call.Kind}。");
            }
            _pending = await _worker!.Next(null, response, token);
        }
        throw new InvalidDataException("单个扫描点操作超过 32 次。");
    }

    public async ValueTask DisposeAsync()
    {
        if (_worker == null) return;
        var worker = _worker;
        _worker = null;
        await worker.DisposeAsync();
    }
}
