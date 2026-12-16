using System.Text.Json.Serialization;
using Ate.Outputs;
using SimpleSharp.TestEngine;

namespace Ate.Components;

// Only logical identities and the exact approved binary digest can travel with a project.
public sealed record ManagedCall(LibraryPin Module, string Algorithm, int Version)
{
    internal void Check(ComponentDefinition node)
    {
        if (Module == null || !OutputType.Id(Algorithm) || Version < 1 || node.Conditions != null ||
            node.Steps.Length != 0 || node.Outputs.DistinctBy(o => o.From).Count() != node.Outputs.Length)
            throw new InvalidDataException("托管算法标识、版本或接口无效");
        Module.Check();
    }

    public override string ToString() => $"{Module} / {Algorithm}@{Version}";
}

// Native is an optional intermediate TestValue schema. It never becomes the archival schema.
public sealed record ExtensionPort(string Key, OutputType Type,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] TestParameter? Native = null)
{
    internal TestParameter Parameter() => Native ?? Type.Port(Key);
}

public sealed record ExtensionAlgorithm(string Key,int Version,ExtensionPort[] Inputs,ExtensionPort[] Outputs)
{
    public TestStepRegistration Register(Func<ITestStep> create) =>
        new(Key,Version,Inputs.Select(p => p.Type.Kind == OutputKind.Table ? RecordSet.ReceiptPort(p.Key) : p.Parameter()).ToArray(),Outputs.Select(p => p.Parameter()).ToArray(),create);

    private static bool SameShape(OutputType a, OutputType b) =>
        LibraryFile.Encode(a).AsSpan().SequenceEqual(LibraryFile.Encode(b));

    internal void Check(ComponentDefinition node)
    {
        if (Inputs == null || Outputs == null || Inputs.Length != node.Inputs.Length || Outputs.Length != node.Outputs.Length ||
            Inputs.Any(p => p?.Type == null || p.Native != null) ||
            Outputs.Any(p => p?.Type == null || p.Native != null && p.Native.Name != p.Key) ||
            node.Inputs.Any(i => !Inputs.Any(p => p.Key == i.Key && SameShape(i.Type,p.Type))) ||
            node.Outputs.Any(o => !Outputs.Any(p => p.Key == o.From && SameShape(o.Type,p.Type))))
            throw new InvalidDataException("算法端口、公开类型或单位与登记版本不一致");
    }
}

public sealed record ExtensionDeclaration(string Id,int Version,ExtensionAlgorithm[] Algorithms);

public sealed record ExtensionSignal(string Unit, double StartMs, double PeriodMs, IReadOnlyList<double> Samples);

// Read access is limited to the named inputs of this invocation. The host supplies no device bindings.
public interface IExtensionInputs
{
    ExtensionSignal Signal(string input);
    TestValue Table(string input);
    InspectionInput? Inspection { get; }
}

public interface IExtensionType
{
    OutputType Type { get; }
    TestValue ToPublic(TestValue native, CancellationToken token);
    void Validate(TestValue value);
    TestValue FromPublic(TestValue value, CancellationToken token);
}

public interface IAteExtension
{
    ExtensionDeclaration Declaration { get; }
    TestStepRegistration Register(ExtensionAlgorithm algorithm, IExtensionInputs inputs);
    IExtensionType Converter(string typeIdentity);
}
