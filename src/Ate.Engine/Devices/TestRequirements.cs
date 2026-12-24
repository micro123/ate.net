using System.Collections.Frozen;
using System.Text.RegularExpressions;
using Ate.Visual;
using SimpleSharp.TestEngine;

namespace Ate.Devices;

// An environment describes capabilities. Addresses and permission to issue physical
// commands are intentionally absent from the project and the published package.
internal sealed record RoleRequirement(DeviceRole Role, Block[] Steps);
internal sealed record SimulatedRequirement(string Id, string Title, Block[] Steps);

internal sealed record ItemAvailability(string Id, string Title, string[] Roles, string[] Dependencies, string[] Problems)
{
    internal bool Ready => Problems.Length == 0;
}

internal sealed class TestRequirements
{
    private readonly VisualProject _project;
    private readonly Dictionary<string, string> _owner = [];
    private readonly Dictionary<string, HashSet<string>> _needs = new() { [""] = [] };
    private readonly Dictionary<string, string> _titles = [];
    internal RoleRequirement[] Devices { get; }
    internal SimulatedRequirement[] Simulated { get; }

    internal TestRequirements(VisualProject project)
    {
        _project = project;
        var layout = project.Program?.Expand().Operations;
        var disabled = project.DisabledSteps();
        var nodes = project.Blocks.Where(b => !disabled.Contains(b.Id)).ToArray();
        var uses = nodes.Where(b => b.Kind == BlockKind.Device).ToLookup(b => b.Device);
        Devices = [..(project.DeviceRoles ?? []).Select(r => new RoleRequirement(r, [..uses[r.Id]]))];
        Simulated = [..nodes.Where(b => b.Kind != BlockKind.Device && StationPlan.Role(b) != null)
            .GroupBy(b => StationPlan.Role(b)!).Select(group => new SimulatedRequirement(group.Key,
                project.Devices.FirstOrDefault(d=>d.Id == group.Key)?.Kind ?? group.First().Title, [..group]))];
        // Keep preparation, fault/cleanup, and every statement outside the named
        // top-level groups mandatory. Nested calls and loops are indivisible.
        foreach (var b in nodes)
        {
            bool item = b.Kind == BlockKind.Group && b.Parent == "" &&
                (layout == null || layout[b.Id].Phase == ProgramPhase.Main);
            _owner[b.Id] = item ? b.Id : b.Parent == "" ? "" : _owner[b.Parent];
            if (!item) continue;
            _titles.Add(b.Id, b.Title);
            _needs.Add(b.Id, []);
        }

        var writers = new Dictionary<string, HashSet<string>>();
        foreach (var b in nodes)
        {
            string owner = _owner[b.Id];
            void Include(string? dependency)
            {
                if (!string.IsNullOrEmpty(dependency) && dependency != owner) _needs[owner].Add(dependency);
            }
            void Read(string source)
            {
                if (writers.TryGetValue(source, out var prior))
                    foreach (string dependency in prior) Include(dependency);
            }
            void Write(string name)
            {
                if (name == "") return;
                if (!writers.TryGetValue(name, out var set)) writers.Add(name, set = []);
                set.Add(owner);
            }
            void Expression(string text)
            {
                // Formula identifiers may contain non-ASCII letters. A quoted
                // label such as "N.sample" is a literal, not a data dependency.
                foreach (Match m in Regex.Matches(text, """
                    "(?:\\.|[^"\\])*"|\b(?:[NSG]\.\w+|R\.\w+\.\w+)
                    """))
                {
                    if (m.Value[0] == '"') continue;
                    if (m.Value.StartsWith("N.")) Include(_owner.GetValueOrDefault(m.Value[2..]));
                    else Read(m.Value);
                }
            }
            Include(_owner.GetValueOrDefault(b.Input));
            if (b.InputB != null) Include(_owner.GetValueOrDefault(b.InputB));
            foreach (var pin in b.Component?.Inputs ?? []) Include(_owner.GetValueOrDefault(pin.Source));
            if (layout?[b.Id] is not { Step: { } step } op) continue;
            if (op.Edge == Boundary.Enter)
            {
                foreach (var key in op.Item!.Reads) Read(op.Resolve(key));
                foreach (var input in op.Item.Inputs)
                    Expression(step.Arguments?.GetValueOrDefault(input.Id, input.Initial) ?? input.Initial);
                foreach (var key in op.Item.Writes) Write(op.Resolve(key));
                foreach (var key in step.Results?.Values.AsEnumerable() ?? []) Write(key);
                foreach (var output in op.Item.Outputs) Write("R." + b.Id + "." + output.Id);
            }
            if (op.Call != null) continue;
            Expression(step.Expression);
            Expression(step.Expected);
            if (step.Update != ValueUpdate.Set) Read(step.Target);
            Write(step.Target);
        }
    }

    private HashSet<string> Closure(IEnumerable<string> requested)
    {
        HashSet<string> result = [];
        var pending = new Stack<string>(requested.Append(""));
        while (pending.TryPop(out string? item))
        {
            if (!result.Add(item)) continue;
            if (!_needs.TryGetValue(item, out var dependencies)) throw new InvalidDataException("测试项不存在，请重新检查环境。");
            foreach (var key in dependencies) pending.Push(key);
        }
        return result;
    }

    internal ItemAvailability[] Assess(IReadOnlyDictionary<string, string> problems)
    {
        // Problems are keyed by step so a single unsupported command does not
        // unnecessarily exclude other items using the same device.
        ItemAvailability Inspect(string key, string title)
        {
            var included = Closure([key]);
            var used = Devices.Where(d => d.Steps.Any(b => included.Contains(_owner[b.Id]))).ToArray();
            var errors = _project.Blocks.Where(b => _owner.TryGetValue(b.Id, out var root) && included.Contains(root) && problems.ContainsKey(b.Id))
                .Select(b => (b.Device == "" ? "" : b.Device + " · ") + problems[b.Id]).Distinct();
            var simulated = Simulated.Where(d => d.Steps.Any(b => included.Contains(_owner[b.Id])));
            return new(key, title, [..used.Select(d => d.Role.Id), ..simulated.Select(d=>d.Id.StartsWith('#') ? d.Title : d.Id).Distinct()],
                [.._titles.Keys.Where(id => id != key && included.Contains(id))], [..errors]);
        }
        return _titles.Count == 0 ? [Inspect("", _project.Name)] : [.._titles.Select(p => Inspect(p.Key, p.Value))];
    }

    internal ExecutionSelection Select(IEnumerable<string>? requested, IReadOnlyDictionary<string, string> problems,
        ILocalEquipment? local = null)
    {
        var chosen = requested?.Distinct().ToArray() ?? _titles.Keys.ToArray();
        if (requested != null && chosen.Length == 0 || chosen.Contains("") && _titles.Count > 0)
            throw new InvalidDataException("请至少选择一个测试项。");
        var included = Closure(chosen);
        var items = Assess(problems);
        var blocked = items.FirstOrDefault(i => included.Contains(i.Id) && !i.Ready);
        if (blocked != null) throw new InvalidDataException(blocked.Title + " 无法运行 · " + string.Join("，", blocked.Problems));
        var omitted = items.Where(i => !included.Contains(i.Id)).ToArray();
        if ((omitted.Length > 0 || local != null) && _project.Program?.Environment.Segmented == true)
            throw new InvalidDataException("分时占用的环境需要完整仿真，不能拆分或切换实机。");
        if (local != null)
        {
            var active = Devices.Where(d => d.Steps.Any(b => included.Contains(_owner[b.Id]))).Select(d => d.Role).ToArray();
            if (active.Length == 0) throw new InvalidDataException("所选流程没有可绑定的实机步骤，请切换仿真。");
            local.CheckRoles(active);
        }
        var skip = _owner.Where(p => !included.Contains(p.Value)).Select(p => p.Key).ToFrozenSet();
        var reasons = omitted.ToFrozenDictionary(i => i.Id, i => i.Ready ? "未选择" : string.Join("，", i.Problems));
        var required = _project.Blocks.Where(b => _owner.ContainsKey(b.Id) && !skip.Contains(b.Id))
            .Select(StationPlan.Role).OfType<string>().ToHashSet();
        foreach (var rule in _project.Program?.Environment.Resources ?? [])
            if (rule.Lifetime == ResourceLifetime.Shared || rule.Group != "" &&
                _project.Program!.Environment.Resources.Any(other => rule.Group == other.Group && required.Contains(other.Role)))
                required.Add(rule.Role);
        return new(_project.Digest(), items.Length, skip, reasons, required.ToFrozenSet(), local);
    }
}

internal interface ILocalEquipment
{
    void CheckRoles(IReadOnlyList<DeviceRole> roles);
    string Transport(BoundDevice device);
    IDeviceBatch Prepare(IReadOnlyList<BoundDevice> bindings);
}

internal sealed record ExecutionSelection(string ProjectHash, int Total, FrozenSet<string> Skipped,
    FrozenDictionary<string, string> Omitted, FrozenSet<string> ActiveRoles, ILocalEquipment? Local)
{
    internal bool Partial => Omitted.Count != 0;
    internal string Coverage => $"{Total - Omitted.Count}/{Total}";
    internal TestRunPurpose Purpose => Local == null ? TestRunPurpose.Simulation : TestRunPurpose.Diagnostic;

    internal void Validate(VisualProject project)
    {
        if (project.Digest() != ProjectHash) throw new InvalidDataException("工程已修改，请重新检查测试环境。");
    }
}
