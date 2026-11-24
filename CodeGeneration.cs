using System.Text;
using Microsoft.CodeAnalysis.Text;

namespace CodeVisor.Core.CodeGen;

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

        if (Graph.TryGetTargetNode(node, PortKey.ExecOut(), out var next))
            EmitNodeStatement(next);
    }

    public void EmitStatement(GraphNode node)
    {
        switch (node.Payload)
        {
            case EntryPayload:
                break;

            case ReturnPayload payload:
                AppendLine(payload.HasReturnValue
                    ? $"return {ResolveInputExpression(node, ReturnPayload.Value)};"
                    : "return;");
                break;

            case IfBranchPayload:
                EmitIfBranch(node);
                break;

            case WhileLoopPayload:
                EmitWhileLoop(node);
                break;

            case ForEachLoopPayload payload:
                EmitForEachLoop(node, payload);
                break;

            case DeclareVariablePayload payload:
                AppendLine(Graph.HasIncomingEdge(node, DeclareVariablePayload.Value)
                    ? $"{payload.Type} {payload.VariableName} = {ResolveInputExpression(node, DeclareVariablePayload.Value)};"
                    : $"{payload.Type} {payload.VariableName};");
                break;

            case SetVariablePayload payload:
                AppendLine($"{payload.VariableName} = {ResolveInputExpression(node, SetVariablePayload.Value)};");
                break;

            case SetMemberPayload payload:
                string target = payload.StaticTargetType is { } staticType
                    ? staticType.ToString()
                    : ResolveInputExpression(node, SetMemberPayload.Target, "this");
                AppendLine($"{target}.{payload.MemberName} = {ResolveInputExpression(node, SetMemberPayload.Value)};");
                break;

            case InvokeMethodPayload payload:
                AppendLine($"{EmitInvokeMethod(node, payload)};");
                break;

            case RawCodeFallbackPayload payload when payload.IsStatement:
                string code = payload.CSharpCode.Trim();
                if (!code.EndsWith(';') && !code.EndsWith('}'))
                    code += ";";
                AppendLine(code);
                break;

            default:
                throw new NotSupportedException(
                    $"Payload {node.Payload.GetType().Name} cannot emit a statement.");
        }
    }

    public string EmitExpression(GraphNode node) => node.Payload switch
    {
        GetVariablePayload payload => payload.VariableName,

        LiteralPayload payload => payload.RawLiteral,

        ListLiteralPayload payload => EmitListLiteral(node, payload),

        BinaryOperatorPayload payload => EmitBinaryOperator(node, payload),

        ForEachLoopPayload payload => payload.ItemVariableName,

        ConstructObjectPayload payload => EmitConstructObject(node, payload),

        InvokeMethodPayload payload => EmitInvokeMethod(node, payload),

        MemberAccessPayload payload => EmitMemberAccess(node, payload),

        RawCodeFallbackPayload payload when !payload.IsStatement
            => payload.CSharpCode.Trim(),

        _ => throw new NotSupportedException(
            $"Payload {node.Payload.GetType().Name} cannot emit an expression.")
    };

    public string ResolveInputExpression(GraphNode node, PortKey key, string fallback = "default")
    {
        if (!Graph.TryGetSourceNode(node, key, out var sourceNode))
            return fallback;

        string expression = EmitExpression(sourceNode);
        _pendingExpressions.Add((expression, sourceNode.Id));
        return expression;
    }

    // ==========================================
    // Compound Statements
    // ==========================================

    private void EmitIfBranch(GraphNode node)
    {
        string condition = ResolveInputExpression(node, IfBranchPayload.Condition, "false");

        AppendLine($"if ({condition})");
        StartBlock();
        if (Graph.TryGetTargetNode(node, IfBranchPayload.True, out var trueBranch))
            EmitNodeStatement(trueBranch);
        EndBlock();

        if (Graph.TryGetTargetNode(node, IfBranchPayload.False, out var falseBranch))
        {
            AppendLine("else");
            StartBlock();
            EmitNodeStatement(falseBranch);
            EndBlock();
        }
    }

    private void EmitWhileLoop(GraphNode node)
    {
        string condition = ResolveInputExpression(node, WhileLoopPayload.Condition, "false");

        AppendLine($"while ({condition})");
        StartBlock();
        if (Graph.TryGetTargetNode(node, WhileLoopPayload.Body, out var body))
            EmitNodeStatement(body);
        EndBlock();

        if (Graph.TryGetTargetNode(node, WhileLoopPayload.Completed, out var completed))
            EmitNodeStatement(completed);
    }

    private void EmitForEachLoop(GraphNode node, ForEachLoopPayload payload)
    {
        string collection = ResolveInputExpression(node, ForEachLoopPayload.Collection);

        AppendLine($"foreach ({payload.ElementType} {payload.ItemVariableName} in {collection})");
        StartBlock();
        if (Graph.TryGetTargetNode(node, ForEachLoopPayload.Body, out var body))
            EmitNodeStatement(body);
        EndBlock();

        if (Graph.TryGetTargetNode(node, ForEachLoopPayload.Completed, out var completed))
            EmitNodeStatement(completed);
    }

    // ==========================================
    // Expressions
    // ==========================================

    private string EmitBinaryOperator(GraphNode node, BinaryOperatorPayload payload)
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
            _ => throw new ArgumentOutOfRangeException(nameof(payload.Operator), payload.Operator, null)
        };

        return $"({left} {op} {right})";
    }

    private string EmitConstructObject(GraphNode node, ConstructObjectPayload payload)
    {
        IEnumerable<string> args = Enumerable.Range(0, payload.ArgumentCount)
            .Select(i => ResolveInputExpression(node, ConstructObjectPayload.Arg(i)));

        return $"new {payload.TargetType}({string.Join(", ", args)})";
    }

    private string EmitListLiteral(GraphNode node, ListLiteralPayload payload)
    {
        IEnumerable<string> items = Enumerable.Range(0, payload.ItemCount)
            .Select(i => ResolveInputExpression(node, ListLiteralPayload.Item(i), "default!"));
        return $"new List<{payload.ElementType}> {{ {string.Join(", ", items)} }}";
    }

    private string EmitInvokeMethod(GraphNode node, InvokeMethodPayload payload)
    {
        string target = payload.StaticTargetType is { } staticType
            ? staticType.ToString()
            : ResolveInputExpression(node, InvokeMethodPayload.Target, "this");

        IEnumerable<string> args = Enumerable.Range(0, payload.ArgumentCount)
            .Select(i => ResolveInputExpression(node, InvokeMethodPayload.Arg(i)));

        return $"{target}.{payload.MethodName}({string.Join(", ", args)})";
    }

    private string EmitMemberAccess(GraphNode node, MemberAccessPayload payload)
    {
        string target = payload.StaticTargetType is { } staticType
            ? staticType.ToString()
            : ResolveInputExpression(node, MemberAccessPayload.Target, "this");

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

        foreach (string ns in usings ?? ["System", "System.Collections.Generic", "System.Linq"])
            sb.AppendLine($"using {ns};");

        sb.AppendLine();
        sb.AppendLine($"namespace {typeDef.Namespace};");
        sb.AppendLine();

        string baseClause = typeDef.BaseType is { } baseType ? $" : {baseType}" : "";
        sb.AppendLine($"public class {typeDef.Name}{baseClause}");
        sb.AppendLine("{");

        foreach (MemberDefinition member in typeDef.Members)
        {
            string access = member.Access.ToString().ToLowerInvariant();
            string init = string.IsNullOrWhiteSpace(member.InitializerExpression)
                ? ""
                : $" = {member.InitializerExpression};";

            if (member.Kind == MemberKind.Field)
                sb.AppendLine($"    {access} {member.Type} {member.Name}{(string.IsNullOrEmpty(init) ? ";" : init)}");
            else
                sb.AppendLine($"    {access} {member.Type} {member.Name} {{ get; set; }}{init}");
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

    private static void EmitMethod(
        StringBuilder sb,
        TypeDefinition owner,
        MethodGraph method,
        List<(TextSpan Span, Guid NodeId)> spans)
    {
        string access = method.Access.ToString().ToLowerInvariant();
        string paramsList = string.Join(", ", method.Parameters.Select(p => $"{p.Type} {p.Name}"));

        string signature = method.IsConstructor
            ? $"    {access} {owner.Name}({paramsList})"
            : $"    {access} {method.ReturnType} {method.Name}({paramsList})";

        sb.AppendLine(signature);
        sb.AppendLine("    {");

        if (method.TryGetNode<EntryPayload>(out var entry))
        {
            EmitContext ctx = new(sb, method, spans, indentLevel: 2);
            ctx.EmitNodeStatement(entry);
        }

        sb.AppendLine("    }");
    }
}
