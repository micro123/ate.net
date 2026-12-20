using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Ate.Scripts;

// Immutable text makes snapshots value-comparable, even after rereading the release store.
// No assembly is loaded by the verifier, the editor, the report reader or the Runner parent.
internal sealed record ManagedBinary(string Name, string Entry, string Dll, string Pdb, string DllHash, string PdbHash)
{
    internal static ManagedBinary Create(string name, string entry, byte[] dll, byte[] pdb) =>
        new(name, entry, Convert.ToBase64String(dll), Convert.ToBase64String(pdb),
            ManagedContract.Hash(dll), ManagedContract.Hash(pdb));

    internal void Verify(string expected, IReadOnlyDictionary<string, string> documents)
    {
        if (Name != expected || string.IsNullOrEmpty(Entry) || Entry.Length > 256 ||
            Dll is not { Length: > 0 and <= 1048576 } || Pdb is not { Length: > 0 and <= 1048576 })
            throw new InvalidDataException($"C# {expected} 程序集名称、入口或大小无效。");
        var dll = Convert.FromBase64String(Dll);
        var pdb = Convert.FromBase64String(Pdb);
        if (ManagedContract.Hash(dll) != DllHash || ManagedContract.Hash(pdb) != PdbHash)
            throw new InvalidDataException($"C# {Name} DLL 或 PDB 摘要不符。");
        using var pe = new PEReader(new MemoryStream(dll, writable: false));
        if (!pe.HasMetadata || pe.PEHeaders.CorHeader is not { Flags: CorFlags.ILOnly, EntryPointTokenOrRelativeVirtualAddress: 0 })
            throw new InvalidDataException($"C# {Name} 仅支持托管类库。");
        var md = pe.GetMetadataReader();
        if (!md.IsAssembly || md.GetString(md.GetAssemblyDefinition().Name) != Name ||
            md.GetAssemblyDefinition().Version != new Version(0, 0, 0, 0) ||
            md.AssemblyFiles.Count != 0 || md.ManifestResources.Count != 0)
            throw new InvalidDataException($"C# {Name} 元数据无效。");
        var dependencies = new HashSet<string>(StringComparer.Ordinal);
        foreach (var handle in md.AssemblyReferences)
        {
            var reference = md.GetAssemblyReference(handle);
            string dependency = md.GetString(reference.Name);
            if (!dependencies.Add(dependency) ||
                !(dependency == "BenchSdk" && Name != "BenchSdk" && reference.Version == new Version(0, 0, 0, 0) ||
                  ManagedImage.Framework.Contains(dependency) && reference.Version == new Version(10, 0, 0, 0)))
                throw new InvalidDataException($"C# {Name} 引用了未授权的程序集 {dependency}。");
        }
        if (Name != "BenchSdk" && !dependencies.Contains("BenchSdk")) throw new InvalidDataException($"C# {Name} 缺少设备 SDK。");
        bool found = false;
        foreach (var handle in md.TypeDefinitions)
        {
            var type = md.GetTypeDefinition(handle);
            var ns = md.GetString(type.Namespace);
            string fullName = (ns == "" ? "" : ns + ".") + md.GetString(type.Name);
            if (fullName == Entry && !type.Attributes.HasFlag(TypeAttributes.Abstract) && !type.IsNested)
            {
                if (found || type.GetGenericParameters().Count > 0)
                    throw new InvalidDataException($"C# {Name} 入口类型不唯一或为泛型。");
                found = Name == "BenchSdk"
                    ? Entry == "BenchSdk.Adapter" && type.GetMethods().Select(md.GetMethodDefinition)
                        .Any(m => md.GetString(m.Name) == "Start" && m.Attributes.HasFlag(MethodAttributes.Static))
                    : type.Attributes.HasFlag(TypeAttributes.Public) &&
                        type.GetMethods().Select(md.GetMethodDefinition).Any(m => md.GetString(m.Name) == ".ctor" &&
                            (m.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Public &&
                            m.GetParameters().Count == 0) &&
                        Implements(md, handle, Name == "Meter" ? "IMeterDriver" : "IProcedure");
            }
            foreach (var methodId in type.GetMethods())
            {
                var method = md.GetMethodDefinition(methodId);
                if (method.Attributes.HasFlag(MethodAttributes.PinvokeImpl) ||
                    (fullName == "<Module>" && md.GetString(method.Name) == ".cctor"))
                    throw new InvalidDataException("C# 仿真包不允许原生导入或模块初始化器。");
            }
        }
        if (!found) throw new InvalidDataException("C# 找不到与设备契约匹配的入口 " + Entry);
        using var symbols = MetadataReaderProvider.FromPortablePdbStream(new MemoryStream(pdb, writable: false));
        var debug = symbols.GetMetadataReader();
        var codeView = pe.ReadDebugDirectory().Single(e => e.Type == DebugDirectoryEntryType.CodeView);
        var id = new BlobContentId(debug.DebugMetadataHeader!.Id);
        if (pe.ReadCodeViewDebugDirectoryData(codeView).Guid != id.Guid || codeView.Stamp != id.Stamp)
            throw new InvalidDataException("C# 调试符号与 DLL 不配对。");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var handle in debug.Documents)
        {
            var doc = debug.GetDocument(handle);
            var path = debug.GetString(doc.Name);
            if (!documents.TryGetValue(path, out var source) || !seen.Add(path) ||
                Convert.ToHexString(debug.GetBlobBytes(doc.Hash)) != ManagedContract.Hash(source))
                throw new InvalidDataException($"C# {Name} 调试符号与源码不符，{path}。");
        }
        if (seen.Count != documents.Count) throw new InvalidDataException("C# 调试符号缺少源文件。");
    }

    private static bool Implements(MetadataReader reader, TypeDefinitionHandle root, string contract)
    {
        var remaining = new Stack<EntityHandle>();
        var visited = new HashSet<EntityHandle>();
        remaining.Push(root);
        while (remaining.TryPop(out var handle))
        {
            if (handle.IsNil || !visited.Add(handle)) continue;
            if (handle.Kind == HandleKind.TypeDefinition)
            {
                var type = reader.GetTypeDefinition((TypeDefinitionHandle)handle);
                remaining.Push(type.BaseType);
                foreach (var i in type.GetInterfaceImplementations())
                    remaining.Push(reader.GetInterfaceImplementation(i).Interface);
            }
            else if (handle.Kind == HandleKind.TypeReference)
            {
                var type = reader.GetTypeReference((TypeReferenceHandle)handle);
                if (reader.GetString(type.Namespace) == "BenchSdk" && reader.GetString(type.Name) == contract &&
                    type.ResolutionScope.Kind == HandleKind.AssemblyReference &&
                    reader.GetString(reader.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name) == "BenchSdk")
                    return true;
            }
        }
        return false;
    }
}

internal sealed record ManagedImage(string Contract, string Target, string Language, string Compiler, string ReferenceHash,
    string SourceHash, string BindingHash, string SdkSource, ManagedBinary Sdk, ManagedBinary Driver, ManagedBinary Procedure)
{
    internal const string Format = "ATE.NET/ManagedSimulation/1";
    internal const int MaxBytes = 5_000_000;
    internal static readonly IReadOnlyList<string> Framework =
        Array.AsReadOnly(["System.Runtime", "System.Collections", "System.Threading", "System.Threading.Tasks"]);

    internal static Dictionary<string,string> Sources(ScriptProject project, bool driver) =>
        Enumerable.Range(0, project.FileCount).Where(i => i != 3 &&
            (i == 0 || project.FileName(i).StartsWith("drivers/", StringComparison.Ordinal)) == driver)
            .ToDictionary(project.FileName, project.Source, StringComparer.Ordinal);

    internal void Verify(ScriptProject source)
    {
        if (!source.CSharp || Contract != ManagedContract.Version || Target != "net10.0" || Language != "C# 12" ||
            Compiler != "5.6.0.0" || ReferenceHash is not { Length: 64 } || !ReferenceHash.All(char.IsAsciiHexDigit) ||
            SdkSource is not { Length: > 0 and <= 65536 } || SourceHash != source.Digest() ||
            BindingHash != ManagedContract.Bind(LabPlan.Parse(source.Lab!)).Digest() ||
            Sdk == null || Driver == null || Procedure == null)
            throw new InvalidDataException("C# 工程、SDK 版本、目标框架或编译清单不符。");
        try
        {
            Sdk.Verify("BenchSdk", new Dictionary<string, string> { ["BenchSdk.g.cs"] = SdkSource });
            Driver.Verify("Meter", Sources(source, true));
            Procedure.Verify("LoadSweep", Sources(source, false));
        }
        catch (Exception error) when (error is not (OutOfMemoryException or InvalidDataException))
        {
            throw new InvalidDataException("C# 仿真包内的类库或调试符号无效。", error);
        }
    }
}
