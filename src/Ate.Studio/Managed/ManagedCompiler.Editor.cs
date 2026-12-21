using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SimpleSharp.Scripting.CSharp;

namespace Ate.Scripts;

internal static partial class ManagedCompiler
{
    // Owned by a single editor. Diagnostics can run concurrently with a UI
    // lookup. Each operation reads an immutable snapshot and returns its own
    // result even when another edit wins the race to publish the next snapshot.
    internal sealed class EditorSession
    {
        private sealed record Setup(string Lab, ManagedContract Contract, Sdk Sdk);
        private sealed record Part(ScriptProject Project, Sdk Sdk, CSharpAnalysis Analysis);
        private Setup? _setup;
        private Part? _driver, _procedure;
        private SemanticModel? _model;

        // Rules and entry points are properties of the whole compilation,
        // including all other files and SDK references. Never retain old
        // compilations just because a diagnostic request used them.
        private readonly ConditionalWeakTable<CSharpCompilation, string> _verified = new();

        internal string? VerifiedEntry(CSharpCompilation compilation) =>
            _verified.TryGetValue(compilation, out var entry) ? entry : null;

        internal void Remember(CSharpCompilation compilation, string entry) =>
            _verified.AddOrUpdate(compilation, entry);

        internal (ManagedContract Contract, Sdk Sdk) Binding(string lab, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var previous = Volatile.Read(ref _setup);
            if (previous != null && previous.Lab == lab) return (previous.Contract, previous.Sdk);
            var (contract, sdk) = Bind(lab, false, token);
            token.ThrowIfCancellationRequested();
            Interlocked.CompareExchange(ref _setup, new(lab, contract, sdk), previous);
            return (contract, sdk);
        }

        internal CSharpCompilation Update(ScriptProject project, bool driver, Sdk sdk, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            ref var slot = ref (driver ? ref _driver : ref _procedure);
            var previous = Volatile.Read(ref slot);
            bool sameReferences = ReferenceEquals(previous?.Sdk, sdk);
            if (sameReferences && ReferenceEquals(previous!.Project, project)) return previous.Analysis.Compilation;
            var files = Files(project, driver);
            var analysis = sameReferences ? previous!.Analysis.WithSources(files, token)
                : new CSharpAnalysis(Profile(driver), files, sdk.References, token);
            token.ThrowIfCancellationRequested();
            Interlocked.CompareExchange(ref slot, new(project, sdk, analysis), previous);
            return analysis.Compilation;
        }

        internal SemanticModel Model(CSharpCompilation compilation, SyntaxTree tree)
        {
            var previous = Volatile.Read(ref _model);
            if (previous?.Compilation == compilation && previous.SyntaxTree == tree) return previous;
            var model = compilation.GetSemanticModel(tree);
            Interlocked.CompareExchange(ref _model, model, previous);
            return model;
        }
    }
}
