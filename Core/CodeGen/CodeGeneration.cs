using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace CodeVisor.Core.CodeGen;

public interface IStatementEmitter
{
    Type PayloadType { get; }
    void Emit(GraphNode node, EmitContext context);
}

public interface IExpressionEmitter
{
    Type PayloadType { get; }
    string Emit(GraphNode node, EmitContext context);
}

public sealed class DelegateStatementEmitter<TPayload>(Action<EmitContext, GraphNode, TPayload> emit)
    : IStatementEmitter
    where TPayload : INodePayload
{
    public Type PayloadType => typeof(TPayload);
    public void Emit(GraphNode node, EmitContext context)
    {
        if (node.Payload is not TPayload payload)
            throw new InvalidOperationException(
                $"Expected {typeof(TPayload).Name}, got {node.Payload.GetType().Name}.");
        emit(context, node, payload);
    }
}

public sealed class DelegateExpressionEmitter<TPayload>(Func<EmitContext, GraphNode, TPayload, string> emit)
    : IExpressionEmitter
    where TPayload : INodePayload
{
    public Type PayloadType => typeof(TPayload);
    public string Emit(GraphNode node, EmitContext context)
    {
        if (node.Payload is not TPayload payload)
            throw new InvalidOperationException(
                $"Expected {typeof(TPayload).Name}, got {node.Payload.GetType().Name}.");
        return emit(context, node, payload);
    }
}

public static class CodeEmitterRegistry
{
    private static readonly Dictionary<Type, IStatementEmitter> StatementEmitters = [];
    private static readonly Dictionary<Type, IExpressionEmitter> ExpressionEmitters = [];

    static CodeEmitterRegistry()
    {
        RegisterStatement<EntryPayload>((context, node, payload) => { });
        RegisterStatement<ReturnPayload>((context, node, payload) =>
            context.AppendLine(payload.HasReturnValue
                ? $"return {context.ResolveInputExpression(node, ReturnPayload.Value)};"
                : "return;"));
        RegisterStatement<IfBranchPayload>((context, node, payload) => context.EmitIfBranch(node));
        RegisterStatement<WhileLoopPayload>((context, node, payload) => context.EmitWhileLoop(node));
        RegisterStatement<ForEachLoopPayload>((context, node, payload) => context.EmitForEachLoop(node, payload));
        RegisterStatement<DeclareVariablePayload>((context, node, payload) =>
        {
            string type = context.ResolveTypeInput(node, DeclareVariablePayload.TypeInput, payload.Type);
            context.AppendLine(context.Graph.HasIncomingEdge(node, DeclareVariablePayload.Value)
                ? $"{type} {payload.VariableName} = {context.ResolveInputExpression(node, DeclareVariablePayload.Value)};"
                : $"{type} {payload.VariableName};");
        });
        RegisterStatement<SetVariablePayload>((context, node, payload) =>
            context.AppendLine($"{payload.VariableName} = {context.ResolveInputExpression(node, SetVariablePayload.Value)};"));
        RegisterStatement<SetMemberPayload>((context, node, payload) =>
        {
            string target = payload.StaticTargetType is { } staticType
                ? staticType.ToString()
                : context.ResolveTargetExpression(node, SetMemberPayload.Target, "this");
            context.AppendLine($"{target}.{payload.MemberName} = {context.ResolveInputExpression(node, SetMemberPayload.Value)};");
        });
        RegisterStatement<InvokeMethodPayload>((context, node, payload) =>
            context.AppendLine($"{context.EmitInvokeMethod(node, payload)};"));
        RegisterStatement<CollectionAddPayload>((context, node, payload) =>
            context.AppendLine($"{context.ResolveInputExpression(node, CollectionAddPayload.Collection)}.Add({context.ResolveInputExpression(node, CollectionAddPayload.Item)});"));
        RegisterStatement<CollectionRemovePayload>((context, node, payload) =>
            context.AppendLine($"{context.ResolveInputExpression(node, CollectionRemovePayload.Collection)}.Remove({context.ResolveInputExpression(node, CollectionRemovePayload.Item)});"));
        RegisterStatement<ForLoopPayload>((context, node, payload) =>
        {
            context.AppendLine($"for (int {payload.IndexVariableName} = {context.ResolveInputExpression(node, ForLoopPayload.Initial, "0")}; {context.ResolveInputExpression(node, ForLoopPayload.Condition, "false")}; {payload.IndexVariableName}++)");
            context.StartBlock();
            if (context.Graph.FindTargetNode(node, ForLoopPayload.Body) is { } body)
                context.EmitNodeStatement(body);
            context.EndBlock();
        });
        RegisterStatement<DoWhileLoopPayload>((context, node, payload) =>
        {
            context.AppendLine("do");
            context.StartBlock();
            if (context.Graph.FindTargetNode(node, DoWhileLoopPayload.Body) is { } body)
                context.EmitNodeStatement(body);
            context.EndBlock();
            context.AppendLine($"while ({context.ResolveInputExpression(node, DoWhileLoopPayload.Condition, "false")});");
        });
        RegisterStatement<BreakPayload>((context, node, payload) => context.AppendLine("break;"));
        RegisterStatement<ContinuePayload>((context, node, payload) => context.AppendLine("continue;"));
        RegisterStatement<ThrowPayload>((context, node, payload) =>
            context.AppendLine($"throw {context.ResolveInputExpression(node, ThrowPayload.Exception)};"));
        RegisterStatement<RawCodeFallbackPayload>((context, node, payload) =>
        {
            if (!payload.IsStatement)
                throw new InvalidOperationException("A statement emitter cannot emit an expression fallback.");
            string code = payload.CSharpCode.Trim();
            if (!code.EndsWith(';') && !code.EndsWith('}'))
                code += ";";
            context.AppendLine(code);
        });

        RegisterExpression<GetVariablePayload>((context, node, payload) => payload.VariableName);
        RegisterExpression<NullLiteralPayload>((context, node, payload) => "null");
        RegisterExpression<LiteralPayload>((context, node, payload) => payload.RawLiteral);
        RegisterExpression<ListLiteralPayload>((context, node, payload) => context.EmitListLiteral(node, payload));
        RegisterExpression<BinaryOperatorPayload>((context, node, payload) => context.EmitBinaryOperator(node, payload));
        RegisterExpression<ForEachLoopPayload>((context, node, payload) => payload.ItemVariableName);
        RegisterExpression<ConstructObjectPayload>((context, node, payload) => context.EmitConstructObject(node, payload));
        RegisterExpression<InvokeMethodPayload>((context, node, payload) => context.EmitInvokeMethod(node, payload));
        RegisterExpression<MemberAccessPayload>((context, node, payload) => context.EmitMemberAccess(node, payload));
        RegisterExpression<UnaryOperatorPayload>((context, node, payload) =>
        {
            string input = context.ResolveInputExpression(node, UnaryOperatorPayload.Input);
            string op = payload.Operator switch
            {
                UnaryOperatorKind.Not => "!",
                UnaryOperatorKind.Negate => "-",
                UnaryOperatorKind.Positive => "+",
                UnaryOperatorKind.Complement => "~",
                UnaryOperatorKind.PreIncrement => "++",
                UnaryOperatorKind.PreDecrement => "--",
                UnaryOperatorKind.PostIncrement => "",
                UnaryOperatorKind.PostDecrement => "",
                _ => throw new ArgumentOutOfRangeException(nameof(payload.Operator))
            };
            return payload.Operator is UnaryOperatorKind.PostIncrement
                ? $"{input}++"
                : payload.Operator is UnaryOperatorKind.PostDecrement
                    ? $"{input}--"
                    : $"{op}{input}";
        });
        RegisterExpression<TernaryPayload>((context, node, payload) =>
            $"({context.ResolveInputExpression(node, TernaryPayload.Condition, "false")} ? {context.ResolveInputExpression(node, TernaryPayload.TrueValue)} : {context.ResolveInputExpression(node, TernaryPayload.FalseValue)})");
        RegisterExpression<NullCoalescingPayload>((context, node, payload) =>
            $"({context.ResolveInputExpression(node, NullCoalescingPayload.Value)} ?? {context.ResolveInputExpression(node, NullCoalescingPayload.Fallback)})");
        RegisterExpression<CastPayload>((context, node, payload) =>
            $"({context.ResolveTypeInput(node, CastPayload.TypeInput, payload.TargetType)}){context.ResolveInputExpression(node, CastPayload.Value)}");
        RegisterExpression<TypeReferencePayload>((context, node, payload) => $"typeof({payload.Type})");
        RegisterExpression<IsPayload>((context, node, payload) =>
            $"({context.ResolveInputExpression(node, IsPayload.Value)} is {context.ResolveTypeInput(node, IsPayload.Type)})");
        RegisterExpression<AsPayload>((context, node, payload) =>
            $"({context.ResolveInputExpression(node, AsPayload.Value)} as {context.ResolveTypeInput(node, AsPayload.Type)})");
        RegisterExpression<ArrayLiteralPayload>((context, node, payload) =>
        {
            string elementType = context.ResolveTypeInput(node, ArrayLiteralPayload.TypeInput, payload.ElementType);
            IEnumerable<string> items = Enumerable.Range(0, payload.ItemCount)
                .Select(i => context.ResolveInputExpression(node, ArrayLiteralPayload.Item(i), "default!"));
            return $"new {elementType}[] {{ {string.Join(", ", items)} }}";
        });
        RegisterExpression<ArrayAccessPayload>((context, node, payload) =>
            $"{context.ResolveInputExpression(node, ArrayAccessPayload.Array)}[{context.ResolveInputExpression(node, ArrayAccessPayload.Index)}]");
        RegisterExpression<RawCodeFallbackPayload>((context, node, payload) =>
        {
            if (payload.IsStatement)
                throw new InvalidOperationException("An expression emitter cannot emit a statement fallback.");
            return payload.CSharpCode.Trim();
        });
    }

    public static void RegisterStatement<TPayload>(Action<EmitContext, GraphNode, TPayload> emit)
        where TPayload : INodePayload
    {
        IStatementEmitter emitter = new DelegateStatementEmitter<TPayload>(emit);
        StatementEmitters[emitter.PayloadType] = emitter;
    }

    public static void RegisterExpression<TPayload>(Func<EmitContext, GraphNode, TPayload, string> emit)
        where TPayload : INodePayload
    {
        IExpressionEmitter emitter = new DelegateExpressionEmitter<TPayload>(emit);
        ExpressionEmitters[emitter.PayloadType] = emitter;
    }

    public static bool TryEmitStatement(EmitContext context, GraphNode node)
    {
        if (!StatementEmitters.TryGetValue(node.Payload.GetType(), out IStatementEmitter? emitter))
            return false;
        emitter.Emit(node, context);
        return true;
    }

    public static bool TryEmitExpression(EmitContext context, GraphNode node, out string expression)
    {
        if (!ExpressionEmitters.TryGetValue(node.Payload.GetType(), out IExpressionEmitter? emitter))
        {
            expression = string.Empty;
            return false;
        }
        expression = emitter.Emit(node, context);
        return true;
    }

    public static bool HasStatement(Type payloadType) => StatementEmitters.ContainsKey(payloadType);
    public static bool HasExpression(Type payloadType) => ExpressionEmitters.ContainsKey(payloadType);
}

public sealed class EmitContext
{
    private readonly StringBuilder _sb;
    private readonly List<(string ExprText, Guid NodeId)> _pendingExpressions = [];

    public MethodGraph Graph { get; }
    public List<(TextSpan Span, Guid NodeId)> Spans { get; }
    public int IndentLevel { get; set; }

    public EmitContext(
        StringBuilder sb,
        MethodGraph graph,
        List<(TextSpan Span, Guid NodeId)> spans,
        int indentLevel = 0)
    {
        _sb = sb;
        Graph = graph;
        Spans = spans;
        IndentLevel = indentLevel;
    }

    public void StartBlock()
    {
        AppendLine("{");
        IndentLevel++;
    }

    public void EndBlock()
    {
        IndentLevel--;
        AppendLine("}");
    }

    public void AppendLine(string line)
    {
        string indent = new(' ', IndentLevel * 4);
        int lineStart = _sb.Length + indent.Length;

        _sb.Append(indent);
        _sb.AppendLine(line);

        if (_pendingExpressions.Count > 0)
        {
            int searchFrom = 0;
            foreach (var (exprText, nodeId) in _pendingExpressions)
            {
                int index = line.IndexOf(exprText, searchFrom, StringComparison.Ordinal);
                if (index < 0)
                    continue;

                Spans.Add((new TextSpan(lineStart + index, exprText.Length), nodeId));
                searchFrom = index + exprText.Length;
            }
            _pendingExpressions.Clear();
        }
    }

    public void EmitNodeStatement(GraphNode node)
    {
        int start = _sb.Length;

        EmitStatement(node);

        int length = _sb.Length - start;
        if (length > 0)
            Spans.Add((new TextSpan(start, length), node.Id));

        if (node.Payload is IExecutionContinuationPayload
            { ContinuationExecOut: { } outputKey } &&
            Graph.FindTargetNode(node, outputKey) is { } next)
        {
            EmitNodeStatement(next);
        }
    }

    public void EmitStatement(GraphNode node)
    {
        if (!CodeEmitterRegistry.TryEmitStatement(this, node))
            throw new NotSupportedException(
                $"Payload {node.Payload.GetType().Name} cannot emit a statement.");
    }

    public string EmitExpression(GraphNode node)
    {
        if (!CodeEmitterRegistry.TryEmitExpression(this, node, out string expression))
            throw new NotSupportedException(
                $"Payload {node.Payload.GetType().Name} cannot emit an expression.");
        return expression;
    }

    public string ResolveInputExpression(GraphNode node, PortKey key, string fallback = "default")
    {
        GraphNode? sourceNode = Graph.FindSourceNode(node, key);
        if (sourceNode is null)
            return fallback;

        string expression = EmitExpression(sourceNode);
        _pendingExpressions.Add((expression, sourceNode.Id));
        return expression;
    }

    public string ResolveTargetExpression(GraphNode node, PortKey key, string fallback)
    {
        GraphNode? sourceNode = Graph.FindSourceNode(node, key);
        return sourceNode?.Payload is TypeReferencePayload typeReference
            ? typeReference.Type.ToString()
            : ResolveInputExpression(node, key, fallback);
    }

    public string ResolveTypeInput(GraphNode node, PortKey key)
        => Graph.FindSourceNode(node, key)?.Payload is TypeReferencePayload typeReference
            ? typeReference.Type.ToString()
            : "object";

    public string ResolveTypeInput(GraphNode node, PortKey key, TypeRef fallback)
        => Graph.FindSourceNode(node, key)?.Payload is TypeReferencePayload typeReference
            ? typeReference.Type.ToString()
            : fallback.ToString();

    // ==========================================
    // Compound Statements
    // ==========================================

    public void EmitIfBranch(GraphNode node)
    {
        string condition = ResolveInputExpression(node, IfBranchPayload.Condition, "false");

        AppendLine($"if ({condition})");
        StartBlock();
        if (Graph.FindTargetNode(node, IfBranchPayload.True) is { } trueBranch)
            EmitNodeStatement(trueBranch);
        EndBlock();

        if (Graph.FindTargetNode(node, IfBranchPayload.False) is { } falseBranch)
        {
            AppendLine("else");
            StartBlock();
            EmitNodeStatement(falseBranch);
            EndBlock();
        }
    }

    public void EmitWhileLoop(GraphNode node)
    {
        string condition = ResolveInputExpression(node, WhileLoopPayload.Condition, "false");

        AppendLine($"while ({condition})");
        StartBlock();
        if (Graph.FindTargetNode(node, WhileLoopPayload.Body) is { } body)
            EmitNodeStatement(body);
        EndBlock();

    }

    public void EmitForEachLoop(GraphNode node, ForEachLoopPayload payload)
    {
        string collection = ResolveInputExpression(node, ForEachLoopPayload.Collection);

        AppendLine($"foreach ({payload.ElementType} {payload.ItemVariableName} in {collection})");
        StartBlock();
        if (Graph.FindTargetNode(node, ForEachLoopPayload.Body) is { } body)
            EmitNodeStatement(body);
        EndBlock();

    }

    // ==========================================
    // Expressions
    // ==========================================

    public string EmitBinaryOperator(GraphNode node, BinaryOperatorPayload payload)
    {
        string left = ResolveInputExpression(node, BinaryOperatorPayload.A);
        string right = ResolveInputExpression(node, BinaryOperatorPayload.B);

        string op = payload.Operator switch
        {
            BinaryOperatorKind.Add => "+",
            BinaryOperatorKind.Subtract => "-",
            BinaryOperatorKind.Multiply => "*",
            BinaryOperatorKind.Divide => "/",
            BinaryOperatorKind.Equal => "==",
            BinaryOperatorKind.NotEqual => "!=",
            BinaryOperatorKind.LessThan => "<",
            BinaryOperatorKind.GreaterThan => ">",
            BinaryOperatorKind.LessOrEqual => "<=",
            BinaryOperatorKind.GreaterOrEqual => ">=",
            BinaryOperatorKind.And => "&&",
            BinaryOperatorKind.Or => "||",
            BinaryOperatorKind.BitwiseAnd => "&",
            BinaryOperatorKind.BitwiseOr => "|",
            BinaryOperatorKind.ExclusiveOr => "^",
            BinaryOperatorKind.LeftShift => "<<",
            BinaryOperatorKind.RightShift => ">>",
            BinaryOperatorKind.UnsignedRightShift => ">>>",
            _ => throw new ArgumentOutOfRangeException(nameof(payload.Operator), payload.Operator, null)
        };

        return $"({left} {op} {right})";
    }

    public string EmitConstructObject(GraphNode node, ConstructObjectPayload payload)
    {
        IEnumerable<string> args = Enumerable.Range(0, payload.ArgumentCount)
            .Select(i => ResolveInputExpression(node, ConstructObjectPayload.Arg(i)));

        return $"new {payload.TargetType}({string.Join(", ", args)})";
    }

    public string EmitListLiteral(GraphNode node, ListLiteralPayload payload)
    {
        string elementType = ResolveTypeInput(node, ListLiteralPayload.TypeInput, payload.ElementType);
        IEnumerable<string> items = Enumerable.Range(0, payload.ItemCount)
            .Select(i => ResolveInputExpression(node, ListLiteralPayload.Item(i), "default!"));
        return $"new List<{elementType}> {{ {string.Join(", ", items)} }}";
    }

    public string EmitInvokeMethod(GraphNode node, InvokeMethodPayload payload)
    {
        string target = payload.StaticTargetType is { } staticType
            ? staticType.ToString()
            : ResolveTargetExpression(node, InvokeMethodPayload.Target, "this");

        IEnumerable<string> args = Enumerable.Range(0, payload.ArgumentCount)
            .Select(i => ResolveInputExpression(node, InvokeMethodPayload.Arg(i)));

        return $"{target}.{payload.MethodName}({string.Join(", ", args)})";
    }

    public string EmitMemberAccess(GraphNode node, MemberAccessPayload payload)
    {
        string target = payload.StaticTargetType is { } staticType
            ? staticType.ToString()
            : ResolveTargetExpression(node, MemberAccessPayload.Target, "this");

        return $"{target}.{payload.MemberName}";
    }
}


public record GeneratedCodeResult(
    string SourceCode,
    List<(TextSpan Span, Guid NodeId)> NodeSpans
);

public static class GenerationExtensions
{
    public static GeneratedCodeResult Generate(this TypeDefinition typeDef, IEnumerable<string>? usings = null)
    {
        StringBuilder sb = new();
        List<(TextSpan Span, Guid NodeId)> spans = [];

        sb.AppendLine("#nullable enable");
        foreach (string ns in usings ?? ["System", "System.Collections.Generic", "System.Linq"])
            sb.AppendLine($"using {ns};");

        sb.AppendLine();
        sb.AppendLine($"namespace {typeDef.Namespace};");
        sb.AppendLine();

        string declarationKeyword = typeDef.DeclarationKind.ToString().ToLowerInvariant();
        IEnumerable<string> baseTypes = typeDef.BaseType is { } baseType
            ? [baseType.ToString()]
            : [];
        baseTypes = baseTypes.Concat(
            typeDef.Interfaces.Select(@interface => @interface.ToString()));
        string baseClause = baseTypes.Any()
            ? $" : {string.Join(", ", baseTypes)}"
            : "";
        sb.AppendLine($"public {declarationKeyword} {typeDef.Name}{baseClause}");
        sb.AppendLine("{");

        if (typeDef.DeclarationKind == TypeDeclarationKind.Enum)
        {
            for (int i = 0; i < typeDef.EnumValues.Count; i++)
                sb.AppendLine($"    {typeDef.EnumValues[i].Name}{(i < typeDef.EnumValues.Count - 1 ? "," : string.Empty)}");
            sb.AppendLine("}");
            return new GeneratedCodeResult(sb.ToString(), spans);
        }

        foreach (MemberDefinition member in typeDef.Members)
        {
            string access = member.Access.ToString().ToLowerInvariant();
            string init = string.IsNullOrWhiteSpace(member.InitializerExpression)
                ? ""
                : $" = {member.InitializerExpression};";
            string staticModifier = member.IsStatic ? "static " : "";

            if (member.Kind == MemberKind.Field)
                sb.AppendLine($"    {access} {staticModifier}{member.Type} {member.Name}{(string.IsNullOrEmpty(init) ? ";" : init)}");
            else
                sb.AppendLine($"    {access} {staticModifier}{member.Type} {member.Name} {{ get; set; }}{init}");
        }

        if (typeDef.Members.Count > 0 && typeDef.Methods.Count > 0)
            sb.AppendLine();

        for (int i = 0; i < typeDef.Methods.Count; i++)
        {
            EmitMethod(sb, typeDef, typeDef.Methods[i], spans);

            if (i < typeDef.Methods.Count - 1)
                sb.AppendLine();
        }

        sb.AppendLine("}");

        return new GeneratedCodeResult(sb.ToString(), spans);
    }

    public static GeneratedCodeResult Generate(this ScriptProject project, IEnumerable<string>? usings = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        string[] namespaces = usings?.ToArray() ?? ["System", "System.Collections.Generic", "System.Linq"];
        SyntaxList<UsingDirectiveSyntax> usingDirectives =
            SyntaxFactory.List(namespaces.Select(namespaceName =>
                SyntaxFactory.UsingDirective(SyntaxFactory.ParseName(namespaceName))));
        SyntaxList<MemberDeclarationSyntax> namespaceDeclarations =
            SyntaxFactory.List(project.Types
                .GroupBy(type => type.Namespace, StringComparer.Ordinal)
                .Select(group =>
                {
                    SyntaxList<MemberDeclarationSyntax> declarations =
                        SyntaxFactory.List(group.Select(type =>
                        {
                            CompilationUnitSyntax typeRoot = CSharpSyntaxTree
                                .ParseText(type.Generate(namespaces).SourceCode)
                                .GetCompilationUnitRoot();
                            FileScopedNamespaceDeclarationSyntax fileNamespace = typeRoot.Members
                                .OfType<FileScopedNamespaceDeclarationSyntax>()
                                .Single();
                            return fileNamespace.Members.Single();
                        }));
                    return (MemberDeclarationSyntax)SyntaxFactory.NamespaceDeclaration(
                            SyntaxFactory.ParseName(group.Key))
                        .WithMembers(declarations);
                }));
        CompilationUnitSyntax root = SyntaxFactory.CompilationUnit()
            .WithUsings(usingDirectives)
            .WithMembers(namespaceDeclarations)
            .WithLeadingTrivia(SyntaxFactory.ParseLeadingTrivia("#nullable enable\n"));
        return new GeneratedCodeResult(root.NormalizeWhitespace().ToFullString(), []);
    }

    private static void EmitMethod(
        StringBuilder sb,
        TypeDefinition owner,
        MethodGraph method,
        List<(TextSpan Span, Guid NodeId)> spans)
    {
        string access = method.Access.ToString().ToLowerInvariant();
        string staticModifier = method.IsStatic && !method.IsConstructor ? "static " : "";
        string paramsList = string.Join(", ", method.Parameters.Select(p => $"{p.Type} {p.Name}"));

        string signature = method.IsConstructor
            ? $"    {access} {owner.Name}({paramsList})"
            : $"    {access} {staticModifier}{method.ReturnType} {method.Name}({paramsList})";

        sb.AppendLine(signature);
        sb.AppendLine("    {");

        GraphNode entry = method.Entry;
        {
            EmitContext ctx = new(sb, method, spans, indentLevel: 2);
            ctx.EmitNodeStatement(entry);
        }

        sb.AppendLine("    }");
    }
}
