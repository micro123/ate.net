using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Ate.Scripts;

// Instrument a fresh compilation only after ordinary compilation and rules have succeeded.
// All locations and visible values are taken from the unmodified semantic model.
internal sealed class ManagedProbes(CancellationToken token)
{
    private readonly HashSet<(string File, int Line)> _locations = [];

    internal CSharpCompilation Insert(CSharpCompilation original)
    {
        var changed = original;
        foreach (var tree in original.SyntaxTrees)
        {
            var visitor = new Visitor(original.GetSemanticModel(tree), _locations, token);
            var root = visitor.Visit(tree.GetRoot(token))!;
            changed = changed.ReplaceSyntaxTree(tree, tree.WithRootAndOptions(root, tree.Options));
        }
        return changed;
    }

    internal void Validate(DebugPlan debug)
    {
        if (debug.Points is not { Length: > 0 and <= 64 } || debug.Watches is not { Length: <= 16 } ||
            debug.Watches.Any(w => string.IsNullOrWhiteSpace(w) || w.Length > 256))
            throw new InvalidDataException("C# 调试需要 1 至 64 个断点，最多 16 个监视。");
        var seen = new HashSet<(string,int)>();
        var errors = new List<ManagedDiagnostic>();
        foreach (var p in debug.Points)
        {
            string? message = !_locations.Contains((p.File, p.Line)) ? "此行不能暂停，请将断点移到可执行语句的首行。" :
                p.Condition is not { Length: <= 256 } ? "断点条件最多 256 个字符。" :
                !seen.Add((p.File, p.Line)) ? "同一行不能重复设置断点。" : null;
            if (message != null) errors.Add(new(errors.Count + 1, p.File, p.Line, 1, "ATE1008", message));
        }
        if (errors.Count > 0) throw new ManagedCompileError([..errors]);
    }

    private sealed class Visitor(SemanticModel model, HashSet<(string File, int Line)> locations,
        CancellationToken token) : CSharpSyntaxRewriter
    {
        private int _methodDepth;
        private static string LiteralText(string text) => SymbolDisplay.FormatLiteral(text, quote: true);

        private StatementSyntax Start(string name, int offset) =>
            ParseStatement($"using var __ateScope{offset} = global::BenchSdk.Probe.Enter({LiteralText(model.SyntaxTree.FilePath)}, {LiteralText(name)});");

        private StatementSyntax Hit(SyntaxNode node)
        {
            token.ThrowIfCancellationRequested();
            int line = node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            locations.Add((model.SyntaxTree.FilePath, line));
            var names = new List<string>();
            var values = new List<string>();
            var data = node is StatementSyntax statement ? model.AnalyzeDataFlow(statement) : null;
            foreach (var symbol in model.LookupSymbols(node.SpanStart))
            {
                var type = symbol switch
                {
                    ILocalSymbol local when data is { Succeeded: true } &&
                        data.DefinitelyAssignedOnEntry.Contains(local, SymbolEqualityComparer.Default) => local.Type,
                    IParameterSymbol parameter when parameter.RefKind != RefKind.Out && !parameter.IsThis => parameter.Type,
                    _ => null
                };
                if (type == null || !symbol.CanBeReferencedByName || !Formula.Identifier(symbol.Name)) continue;
                string value = "@" + symbol.Name;
                if (type.ContainingAssembly?.Name == "BenchSdk" && type.Name is "Amperes" or "Volts" or "Watts")
                    value += ".Value";
                else if (type.SpecialType is not (SpecialType.System_Double or SpecialType.System_Int32 or
                    SpecialType.System_String or SpecialType.System_Boolean or SpecialType.System_Single or
                    SpecialType.System_Int64 or SpecialType.System_Decimal)) continue;
                names.Add(LiteralText(symbol.Name + "|" + type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
                values.Add(value);
                if (values.Count >= 32) break;
            }
            return ParseStatement($"global::BenchSdk.Probe.Hit({line}, [{string.Join(",", names)}], [{string.Join(",", values)}]);");
        }

        public override SyntaxNode? VisitMethodDeclaration(MethodDeclarationSyntax node)
        {
            if (node.Body == null && node.ExpressionBody == null) return node;
            _methodDepth++;
            try
            {
                var start = Start(node.Identifier.ValueText, node.SpanStart);
                if (node.Body != null)
                {
                    var body = (BlockSyntax)Visit(node.Body)!;
                    return node.WithBody(body.WithStatements(body.Statements.Insert(0, start)));
                }
                return node.WithExpressionBody(null).WithSemicolonToken(default)
                    .WithBody(ExpressionBlock(start, node.ExpressionBody!, node.SemicolonToken, model.GetDeclaredSymbol(node, token)!));
            }
            finally { _methodDepth--; }
        }

        private BlockSyntax ExpressionBlock(StatementSyntax start, ArrowExpressionClauseSyntax arrow,
            SyntaxToken semicolon, IMethodSymbol symbol)
        {
            // Keep all original newlines. Dropping the trivia around => or ; shifts the
            // Portable PDB locations of this expression and every method that follows it.
            var expression = arrow.Expression.WithoutLeadingTrivia();
            StatementSyntax statement = expression is ThrowExpressionSyntax error
                ? ThrowStatement(error.Expression).WithThrowKeyword(error.ThrowKeyword)
                : symbol.ReturnsVoid || symbol.IsAsync && symbol.ReturnType is INamedTypeSymbol { Arity: 0 }
                    ? ExpressionStatement(expression) : ReturnStatement(expression);
            var body = Block(start, Hit(arrow.Expression), statement.WithLeadingTrivia(arrow.Expression.GetLeadingTrivia()));
            return body.WithOpenBraceToken(body.OpenBraceToken.WithTriviaFrom(arrow.ArrowToken))
                .WithCloseBraceToken(body.CloseBraceToken.WithTriviaFrom(semicolon));
        }

        public override SyntaxNode? VisitBlock(BlockSyntax node)
        {
            if (_methodDepth == 0) return node;
            var list = new List<StatementSyntax>();
            foreach (var statement in node.Statements)
            {
                if (statement is not (BlockSyntax or LocalFunctionStatementSyntax or EmptyStatementSyntax or LabeledStatementSyntax))
                    list.Add(Hit(statement));
                list.Add((StatementSyntax)Visit(statement)!);
            }
            return node.WithStatements(List(list));
        }

        private StatementSyntax Branch(StatementSyntax statement) => statement is BlockSyntax or IfStatementSyntax
            ? (StatementSyntax)Visit(statement)! : Block(Hit(statement), (StatementSyntax)Visit(statement)!);
        public override SyntaxNode? VisitIfStatement(IfStatementSyntax node) => node.WithStatement(Branch(node.Statement))
            .WithElse(node.Else?.WithStatement(Branch(node.Else.Statement)));
        public override SyntaxNode? VisitForEachStatement(ForEachStatementSyntax node) => node.WithStatement(Branch(node.Statement));
        public override SyntaxNode? VisitForStatement(ForStatementSyntax node) => node.WithStatement(Branch(node.Statement));
        public override SyntaxNode? VisitWhileStatement(WhileStatementSyntax node) => node.WithStatement(Branch(node.Statement));
        public override SyntaxNode? VisitLocalFunctionStatement(LocalFunctionStatementSyntax node)
        {
            var start = Start(node.Identifier.ValueText, node.SpanStart);
            if (node.ExpressionBody != null)
                return node.WithExpressionBody(null).WithSemicolonToken(default)
                    .WithBody(ExpressionBlock(start, node.ExpressionBody, node.SemicolonToken, model.GetDeclaredSymbol(node, token)!));
            if (node.Body == null) return node;
            var body = (BlockSyntax)Visit(node.Body)!;
            return node.WithBody(body.WithStatements(body.Statements.Insert(0, start)));
        }
    }
}
