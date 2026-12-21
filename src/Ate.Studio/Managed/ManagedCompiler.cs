using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using SimpleSharp.Scripting.CSharp;
using Microsoft.CodeAnalysis.Text;
using CsKind = Microsoft.CodeAnalysis.CSharp.SyntaxKind;

namespace Ate.Scripts;

public sealed record ManagedDiagnostic(int Id, string File, int Line, int Column, string Code, string Message)
{
    internal int? SourceStart { get; init; }
    internal int SourceLength { get; init; }
    public string Location => $"{File}({Line},{Column})";
    public override string ToString() => $"{Location}  {Code}  {Message}";

    internal static ManagedDiagnostic Configuration(Exception error)
    {
        var json = error.InnerException as System.Text.Json.JsonException;
        return new(1, "lab.json", (int)(json?.LineNumber ?? 0) + 1, 1, "ATE1000", error.Message);
    }
}
internal sealed class ManagedCompileError(ManagedDiagnostic[] rows) : Exception(string.Join("\n", rows.Select(d => d.ToString())))
{
    internal ManagedDiagnostic[] Diagnostics => rows;
}

internal static partial class ManagedCompiler
{
    private static readonly CSharpModuleOptions Options = new()
    {
        LanguageVersion = LanguageVersion.CSharp12,
        DocumentChecksum = SourceHashAlgorithm.Sha256,
        Utf8Preamble = false,
        CheckOverflow = true,
        WarningsAsErrors = true,
        PreserveInputOrder = true
    };
    private static readonly Lazy<(ImmutableArray<CSharpReference> References, string Digest)> Platform = new(ReadReferences);
    internal sealed record Sdk(string Code, ManagedBinary Binary, ImmutableArray<CSharpReference> References, CSharpCompilation Compilation);
    private static Sdk? _sdk;

    private static (ImmutableArray<CSharpReference>, string) ReadReferences()
    {
        var references = ImmutableArray.CreateBuilder<CSharpReference>();
        var hashes = new StringBuilder();
        foreach (string name in ManagedImage.Framework)
        {
            using var stream = typeof(ManagedCompiler).Assembly.GetManifestResourceStream("Ate.Reference." + name + ".dll")
                ?? throw new InvalidDataException("Studio 缺少 .NET 10 引用程序集 " + name);
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            references.Add(CSharpReference.FromImage(bytes));
            hashes.Append(name).Append(ManagedContract.Hash(bytes));
        }
        return (references.ToImmutable(), ManagedContract.Hash(hashes.ToString()));
    }

    private static Sdk Generate(ManagedContract binding, bool debug, CancellationToken token)
    {
        var code = ManagedSdk.Generate(binding, debug);
        if (Volatile.Read(ref _sdk) is { } cached && cached.Code == code) return cached;
        var compilation = CSharpCompiler.Analyze(Options with { AssemblyName = "BenchSdk" },
            [new("BenchSdk.g.cs", code)], Platform.Value.References, token);
        var binary = Emit(compilation, "BenchSdk.Adapter", token);
        var sdk = new Sdk(code, binary, Platform.Value.References.Add(
            CSharpReference.FromImage(Convert.FromBase64String(binary.Dll))), compilation);
        Volatile.Write(ref _sdk, sdk);
        return sdk;
    }

    private static CSharpModuleOptions Profile(bool driver) =>
        Options with { AssemblyName = driver ? "Meter" : "LoadSweep" };

    private static CSharpSource[] Files(ScriptProject source, bool driver) =>
        ManagedImage.Sources(source, driver).Select(p => new CSharpSource(p.Key, p.Value)).ToArray();

    private static CSharpCompilation Compile(ScriptProject source, bool driver, Sdk sdk, CancellationToken token,
        EditorSession? editor) => editor == null
            ? CSharpCompiler.Analyze(Profile(driver), Files(source, driver), sdk.References, token)
            : editor.Update(source, driver, sdk, token);

    private static (ManagedContract Contract, Sdk Sdk) Bind(string lab, bool instrument, CancellationToken token)
    {
        var contract = ManagedContract.Bind(LabPlan.Parse(lab));
        return (contract, Generate(contract, instrument, token));
    }

    private static IEnumerable<ManagedDiagnostic> Problems(IEnumerable<Diagnostic> diagnostics)
    {
        foreach (var item in diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error))
        {
            var span = item.Location.GetLineSpan();
            yield return new(0, span.Path ?? "", span.StartLinePosition.Line + 1, span.StartLinePosition.Character + 1,
                item.Id, item.GetMessage())
            {
                SourceStart = item.Location.IsInSource ? item.Location.SourceSpan.Start : null,
                SourceLength = item.Location.SourceSpan.Length
            };
        }
    }

    private static void ThrowErrors(IEnumerable<ManagedDiagnostic> diagnostics)
    {
        var errors = diagnostics.Take(80).Select((d, i) => d with { Id = i + 1 }).ToArray();
        if (errors.Length != 0) throw new ManagedCompileError(errors);
    }

    private static ManagedBinary Emit(CSharpCompilation compilation, string entry, CancellationToken token)
    {
        var result = CSharpCompiler.Emit(compilation, token);
        if (!result.Success) ThrowErrors(Problems(result.Diagnostics));
        return ManagedBinary.Create(compilation.AssemblyName!, entry, result.Assembly.ToArray(), result.Symbols.ToArray());
    }

    private static string Entry(CSharpCompilation compilation, string contract, CancellationToken token)
    {
        var sdk = compilation.GetTypeByMetadataName("BenchSdk." + contract)
            ?? throw new InvalidDataException("缺少或重复定义了 SDK 接口 " + contract);
        var matches = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var candidates = new List<Location>();
        foreach (var tree in compilation.SyntaxTrees)
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var node in tree.GetRoot(token).DescendantNodes(static n =>
                n is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax).OfType<TypeDeclarationSyntax>())
            {
                if (model.GetDeclaredSymbol(node, token) is not { } type ||
                    !type.AllInterfaces.Contains(sdk, SymbolEqualityComparer.Default)) continue;
                candidates.Add(node.Identifier.GetLocation());
                if (type is { TypeKind: TypeKind.Class, IsAbstract: false, Arity: 0, ContainingType: null,
                    DeclaredAccessibility: Accessibility.Public } &&
                    type.InstanceConstructors.Any(c => c.Parameters.Length == 0 && c.DeclaredAccessibility == Accessibility.Public))
                    matches.Add(type);
            }
        }
        if (matches.Count != 1)
        {
            var span = candidates.LastOrDefault()?.GetLineSpan();
            throw new ManagedCompileError([new(1, span?.Path ?? (contract == "IMeterDriver" ? "Meter.cs" : "LoadSweep.cs"),
                (span?.StartLinePosition.Line ?? 0) + 1, (span?.StartLinePosition.Character ?? 0) + 1, "ATE1001",
                $"需要且仅允许一个实现 {contract} 且具有公开无参构造函数的公开类。")]);
        }
        var entry = matches.Single();
        return entry.ContainingNamespace.IsGlobalNamespace ? entry.Name :
            entry.ContainingNamespace.ToDisplayString() + "." + entry.Name;
    }

    private static IEnumerable<ManagedDiagnostic> Rules(CSharpCompilation compilation, CancellationToken token)
    {
        foreach (var tree in compilation.SyntaxTrees)
        {
            var model = compilation.GetSemanticModel(tree);
            ManagedDiagnostic At(SyntaxNode node, string code, string reason)
            {
                var position = node.GetLocation().GetLineSpan().StartLinePosition;
                return new(0, tree.FilePath, position.Line + 1, position.Character + 1, code, reason);
            }
            foreach (var node in tree.GetRoot(token).DescendantNodes(descendIntoTrivia: true))
            {
                token.ThrowIfCancellationRequested();
                if (node is LineDirectiveTriviaSyntax or LineSpanDirectiveTriviaSyntax or PragmaWarningDirectiveTriviaSyntax
                    or PragmaChecksumDirectiveTriviaSyntax)
                    yield return At(node, "ATE1002", "工程不允许改写诊断、位置或源码校验。");
                // Catch accidental use of host services in simulation projects. This is
                // an authoring rule, not a sandbox for untrusted assemblies.
                if (node is SimpleNameSyntax name && model.GetSymbolInfo(name, token).Symbol is { } used &&
                    used.ContainingAssembly?.Name is "System.Runtime" or "System.Threading" or "System.Threading.Tasks")
                {
                    string ns = used.ContainingNamespace?.ToDisplayString() ?? "";
                    var owner = used as INamedTypeSymbol ?? used.ContainingType;
                    if (ns is "System.IO" or "System.Reflection" or "System.Runtime.InteropServices" or
                        "System.Diagnostics" or "System.Net" || owner?.ToDisplayString() is
                        "System.Environment" or "System.AppDomain" or "System.Activator" or "System.Threading.Thread" or
                        "System.Threading.ThreadPool" or "System.Threading.Timer")
                        yield return At(node, "ATE1007", "仿真脚本请只使用台架提供的设备与进程内计算，不可直接访问系统服务。");
                }
                if (node is MethodDeclarationSyntax method && (method.Modifiers.Any(CsKind.ExternKeyword) ||
                    method.Modifiers.Any(CsKind.AsyncKeyword) && method.ReturnType.ToString() == "void"))
                    yield return At(node, "ATE1003", "仿真过程不能使用外部方法或 async void。");
                if (node is not InvocationExpressionSyntax call || model.GetSymbolInfo(call, token).Symbol is not IMethodSymbol symbol)
                    continue;
                if (symbol.Name is "Run" or "Start" or "StartNew" or "WhenAll" or "WhenAny" &&
                    symbol.ContainingType.ToDisplayString() is "System.Threading.Tasks.Task" or "System.Threading.Tasks.TaskFactory" or "System.Threading.Thread")
                    yield return At(node, "ATE1004", "仿真设备按工位顺序调用，请逐次等待异步操作。");
                if (symbol.ContainingAssembly.Name != "BenchSdk" || !symbol.Name.EndsWith("Async", StringComparison.Ordinal)) continue;
                if (call.Parent is not (AwaitExpressionSyntax or ReturnStatementSyntax or ArrowExpressionClauseSyntax))
                    yield return At(node, "ATE1005", "设备操作需要直接 await 或返回给调用者。");
                double maximum = symbol.Name switch { "SetVoltageAsync" => 30, "SetLoadAsync" => 5, _ => -1 };
                if (maximum >= 0 && call.ArgumentList.Arguments.FirstOrDefault()?.Expression is BaseObjectCreationExpressionSyntax
                    { ArgumentList.Arguments: [var arg] } && model.GetConstantValue(arg.Expression, token) is { HasValue: true, Value: IConvertible value } &&
                    value.ToDouble(null) is var number && (!double.IsFinite(number) || number < 0 || number > maximum))
                    yield return At(arg, "ATE1006", $"{symbol.Name} 参数超出 0–{maximum} 的仿真范围。");
            }
        }
    }

    internal static void Diagnose(ScriptProject source, CancellationToken token, EditorSession? editor = null) =>
        Analyze(source, token, false, editor);

    private static (ManagedContract Contract, Sdk Sdk, CSharpCompilation Driver, CSharpCompilation Procedure, string Meter, string Flow)
        Analyze(ScriptProject source, CancellationToken token, bool instrument, EditorSession? editor = null)
    {
        token.ThrowIfCancellationRequested();
        if (!source.CSharp) throw new InvalidDataException("请先选择 C# 工程。");
        source.CheckSize();
        var (contract, sdk) = editor?.Binding(source.Lab!, token) ?? Bind(source.Lab!, instrument, token);
        var driver = Compile(source, true, sdk, token, editor);
        var procedure = Compile(source, false, sdk, token, editor);
        var meter = editor?.VerifiedEntry(driver);
        var flow = editor?.VerifiedEntry(procedure);
        if (meter == null || flow == null)
        {
            // Check errors in both assemblies before reporting any authoring
            // rules or entry-point errors. A changed assembly is checked in full.
            var driverErrors = meter == null ? Problems(CSharpCompiler.GetDiagnostics(driver, token)) : [];
            var procedureErrors = flow == null ? Problems(CSharpCompiler.GetDiagnostics(procedure, token)) : [];
            ThrowErrors(driverErrors.Concat(procedureErrors));
            var driverRules = meter == null ? Rules(driver, token) : [];
            var procedureRules = flow == null ? Rules(procedure, token) : [];
            ThrowErrors(driverRules.Concat(procedureRules));
            meter ??= Entry(driver, "IMeterDriver", token);
            flow ??= Entry(procedure, "IProcedure", token);
            token.ThrowIfCancellationRequested();
            editor?.Remember(driver, meter);
            editor?.Remember(procedure, flow);
        }
        token.ThrowIfCancellationRequested();
        return (contract, sdk, driver, procedure, meter, flow);
    }

    internal static ManagedImage Build(ScriptProject source, CancellationToken token, DebugPlan? debug = null)
    {
        var (contract, sdk, driver, procedure, meter, flow) = Analyze(source, token, debug != null);
        if (debug != null)
        {
            var probes = new ManagedProbes(token);
            driver = probes.Insert(driver);
            procedure = probes.Insert(procedure);
            probes.Validate(debug);
        }
        var image = new ManagedImage(ManagedContract.Version, "net10.0", "C# 12",
            typeof(CSharpCompilation).Assembly.GetName().Version!.ToString(), Platform.Value.Digest,
            source.Digest(), contract.Digest(), sdk.Code, sdk.Binary, Emit(driver, meter, token), Emit(procedure, flow, token));
        if (debug == null) image.Verify(source);
        return image;
    }

    private static SemanticModel EditorModel(ScriptProject source, int index, EditorSession? editor, out Sdk sdk)
    {
        source.CheckSize();
        sdk = (editor?.Binding(source.Lab!, default) ?? Bind(source.Lab!, false, default)).Sdk;
        string path = source.FileName(index);
        bool driver = index == 0 || path.StartsWith("drivers/", StringComparison.Ordinal);
        var compilation = Compile(source, driver, sdk, default, editor);
        var tree = compilation.SyntaxTrees.Single(t => t.FilePath == path);
        return editor?.Model(compilation, tree) ?? compilation.GetSemanticModel(tree);
    }

    internal sealed record SymbolTarget(string Signature, string? File, int Offset, int Length);

    private static SymbolTarget SourceTarget(ISymbol symbol, string signature)
    {
        var location = symbol.Locations.FirstOrDefault(l => l.IsInSource);
        return location == null ? new(signature, null, 0, 0) :
            new(signature, location.SourceTree!.FilePath, location.SourceSpan.Start, location.SourceSpan.Length);
    }

    internal static SymbolTarget? EntrySource(ScriptProject source, bool driver, string entry, EditorSession? editor = null)
    {
        var assembly = EditorModel(source, driver ? 0 : 2, editor, out _).Compilation.Assembly;
        return assembly.GetTypeByMetadataName(entry) is { } symbol ? SourceTarget(symbol, entry) : null;
    }

    internal static SymbolTarget? Inspect(ScriptProject source, int index, int position, EditorSession? editor = null)
    {
        var model = EditorModel(source, index, editor, out var sdk);
        var root = model.SyntaxTree.GetRoot();
        var token = root.FindToken(Math.Clamp(position, 0, root.FullSpan.End));
        if (!token.IsKind(CsKind.IdentifierToken) && position > 0)
            token = root.FindToken(Math.Min(position - 1, root.FullSpan.End));
        if (token.Parent == null) return null;
        var node = token.Parent;
        ISymbol? symbol = model.GetSymbolInfo(node).Symbol ?? model.GetDeclaredSymbol(node);
        if (symbol == null && node.AncestorsAndSelf().OfType<InvocationExpressionSyntax>().FirstOrDefault() is { } call)
        {
            var info = model.GetSymbolInfo(call);
            symbol = info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
        }
        if (symbol == null) return null;
        string signature = symbol.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        if (symbol.ContainingAssembly?.Name == "BenchSdk" && symbol.GetDocumentationCommentId() is { } id)
        {
            symbol = DocumentationCommentId.GetFirstSymbolForDeclarationId(id, sdk.Compilation) ?? symbol;
        }
        return SourceTarget(symbol, signature);
    }

    internal static string[] Complete(ScriptProject source, int index, int position, string prefix, EditorSession? editor = null)
    {
        var model = EditorModel(source, index, editor, out _);
        var tree = model.SyntaxTree;
        var token = tree.GetRoot().FindToken(Math.Max(0, position - 1));
        var access = token.Parent?.AncestorsAndSelf().OfType<MemberAccessExpressionSyntax>()
            .FirstOrDefault(a => a.OperatorToken.Span.End == position);
        var container = access == null ? null : model.GetTypeInfo(access.Expression).Type;
        if (access != null && container == null) return [];
        return model.LookupSymbols(position, container)
            .Where(s => s.CanBeReferencedByName && s is not INamespaceSymbol &&
                s.ContainingType?.SpecialType != SpecialType.System_Object && !s.IsImplicitlyDeclared)
            .Select(s => s.Name).Where(n => n.Length > prefix.Length && n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Distinct().Order(StringComparer.Ordinal).Take(16).ToArray();
    }
}
