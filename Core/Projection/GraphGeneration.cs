using Microsoft.CodeAnalysis;
using CodeVisor.Core.Semantics;

namespace CodeVisor.Core.Projection;

internal sealed class ProjectionContext(MethodGraph graph, SemanticModel semanticModel)
{
    public readonly record struct StatementChain(GraphNode First, GraphNode Last);

    public void ConnectExec(GraphNode source, PortKey outKey, GraphNode target, PortKey inKey)
    {
        NodePort srcPort = source.GetPort(outKey);
        NodePort dstPort = target.GetPort(inKey);
        graph.TryConnect(srcPort.Id, dstPort.Id, out _);
    }

    public void ConnectData(GraphNode producer, GraphNode consumer, PortKey targetInputKey)
    {
        PortKey outKey = (producer.Payload as IPrimaryDataOutputPayload)?.PrimaryDataOut
            ?? throw new InvalidOperationException($"{producer.Payload.GetType().Name} has no PrimaryDataOut.");

        NodePort srcPort = producer.GetPort(outKey);
        NodePort dstPort = consumer.GetPort(targetInputKey);
        graph.TryConnect(srcPort.Id, dstPort.Id, out _);
    }

    public StatementChain? ProjectStatements(IEnumerable<StatementSyntax> statements)
    {
        StatementChain? combined = null;

        foreach (StatementSyntax stmt in statements)
        {
            if (ProjectStatement(stmt) is not { } current)
                continue;

            if (combined is null)
            {
                combined = current;
            }
            else if (combined.Value.Last.Payload is IExecutionContinuationPayload { ContinuationExecOut: { } nextOutKey })
            {
                ConnectExec(combined.Value.Last, nextOutKey, current.First, PortKey.ExecIn());
                combined = new StatementChain(combined.Value.First, current.Last);
            }
        }

        return combined;
    }

    public StatementChain? ProjectStatement(StatementSyntax stmt)
    {
        switch (stmt)
        {
            case BlockSyntax block:
                return ProjectStatements(block.Statements);

            case EmptyStatementSyntax:
                return null;

            case ReturnStatementSyntax ret:
                {
                    bool hasValue = ret.Expression is not null;
                    GraphNode node = GraphNode.Return(hasValue);
                    graph.AddNode(node);

                    if (ret.Expression is not null)
                    {
                        GraphNode valNode = ProjectExpression(ret.Expression);
                        ConnectData(valNode, node, ReturnPayload.Value);
                    }

                    return new StatementChain(node, node);
                }

            case LocalDeclarationStatementSyntax localDecl:
                {
                    StatementChain? chain = null;
                    TypeRef varType = new(localDecl.Declaration.Type.ToString());

                    foreach (VariableDeclaratorSyntax variable in localDecl.Declaration.Variables)
                    {
                        GraphNode node = GraphNode.DeclareVariable(varType, variable.Identifier.Text);
                        graph.AddNode(node);

                        if (variable.Initializer is not null)
                        {
                            GraphNode initNode = ProjectExpression(variable.Initializer.Value);
                            ConnectData(initNode, node, DeclareVariablePayload.Value);
                        }

                        if (chain is null)
                        {
                            chain = new StatementChain(node, node);
                        }
                        else if (chain.Value.Last.Payload is IExecutionContinuationPayload { ContinuationExecOut: { } nextOutKey })
                        {
                            ConnectExec(chain.Value.Last, nextOutKey, node, DeclareVariablePayload.ExecIn);
                            chain = new StatementChain(chain.Value.First, node);
                        }
                    }

                    return chain;
                }

            case ExpressionStatementSyntax exprStmt
                when exprStmt.Expression is AssignmentExpressionSyntax
                {
                    RawKind: (int)SyntaxKind.SimpleAssignmentExpression
                } assign && assign.Left is MemberAccessExpressionSyntax memberAccess:
                {
                    ISymbol? symbol = semanticModel.GetSymbolInfo(memberAccess).Symbol;
                    bool isStatic = symbol?.IsStatic == true;
                    TypeRef? staticType = isStatic
                        ? new TypeRef(memberAccess.Expression.ToString())
                        : null;

                    GraphNode node = GraphNode.SetMember(memberAccess.Name.Identifier.Text, staticType);
                    graph.AddNode(node);

                    if (!isStatic && memberAccess.Expression is not ThisExpressionSyntax)
                    {
                        GraphNode targetNode = ProjectExpression(memberAccess.Expression);
                        ConnectData(targetNode, node, SetMemberPayload.Target);
                    }

                    GraphNode valueNode = ProjectExpression(assign.Right);
                    ConnectData(valueNode, node, SetMemberPayload.Value);

                    return new StatementChain(node, node);
                }

            case ExpressionStatementSyntax exprStmt
                when exprStmt.Expression is AssignmentExpressionSyntax
                {
                    RawKind: (int)SyntaxKind.SimpleAssignmentExpression
                } assign && assign.Left is IdentifierNameSyntax targetVar:
                {
                    GraphNode node = GraphNode.SetVariable(targetVar.Identifier.Text);
                    graph.AddNode(node);

                    GraphNode rhsNode = ProjectExpression(assign.Right);
                    ConnectData(rhsNode, node, SetVariablePayload.Value);

                    return new StatementChain(node, node);
                }

            case ExpressionStatementSyntax exprStmt
                when exprStmt.Expression is InvocationExpressionSyntax invocation:
                {
                    GraphNode callNode = ProjectInvocation(invocation);
                    return new StatementChain(callNode, callNode);
                }

            case IfStatementSyntax ifStmt:
                {
                    GraphNode ifNode = GraphNode.IfBranch();
                    graph.AddNode(ifNode);

                    GraphNode condNode = ProjectExpression(ifStmt.Condition);
                    ConnectData(condNode, ifNode, IfBranchPayload.Condition);

                    if (ProjectStatement(ifStmt.Statement) is { } trueChain)
                        ConnectExec(ifNode, IfBranchPayload.True, trueChain.First, PortKey.ExecIn());

                    if (ifStmt.Else is not null &&
                        ProjectStatement(ifStmt.Else.Statement) is { } falseChain)
                    {
                        ConnectExec(ifNode, IfBranchPayload.False, falseChain.First, PortKey.ExecIn());
                    }

                    return new StatementChain(ifNode, ifNode);
                }

            case WhileStatementSyntax whileStmt:
                {
                    GraphNode whileNode = GraphNode.WhileLoop();
                    graph.AddNode(whileNode);

                    GraphNode condNode = ProjectExpression(whileStmt.Condition);
                    ConnectData(condNode, whileNode, WhileLoopPayload.Condition);

                    if (ProjectStatement(whileStmt.Statement) is { } bodyChain)
                        ConnectExec(whileNode, WhileLoopPayload.Body, bodyChain.First, PortKey.ExecIn());

                    return new StatementChain(whileNode, whileNode);
                }

            case ForEachStatementSyntax forEachStmt:
                {
                    TypeRef elemType = new(forEachStmt.Type.ToString());
                    GraphNode forEachNode = GraphNode.ForEachLoop(elemType, forEachStmt.Identifier.Text);
                    graph.AddNode(forEachNode);

                    GraphNode colNode = ProjectExpression(forEachStmt.Expression);
                    ConnectData(colNode, forEachNode, ForEachLoopPayload.Collection);

                    if (ProjectStatement(forEachStmt.Statement) is { } bodyChain)
                        ConnectExec(forEachNode, ForEachLoopPayload.Body, bodyChain.First, PortKey.ExecIn());

                    return new StatementChain(forEachNode, forEachNode);
                }

            case ForStatementSyntax forStmt:
                {
                    GraphNode forNode = GraphNode.ForLoop(forStmt.Declaration?.Variables.FirstOrDefault()?.Identifier.Text ?? "i");
                    graph.AddNode(forNode);
                    if (forStmt.Condition is not null)
                    {
                        GraphNode condition = ProjectExpression(forStmt.Condition);
                        ConnectData(condition, forNode, ForLoopPayload.Condition);
                    }
                    if (ProjectStatement(forStmt.Statement) is { } bodyChain)
                        ConnectExec(forNode, ForLoopPayload.Body, bodyChain.First, PortKey.ExecIn());
                    return new StatementChain(forNode, forNode);
                }

            case DoStatementSyntax doStmt:
                {
                    GraphNode doNode = GraphNode.DoWhileLoop();
                    graph.AddNode(doNode);
                    if (doStmt.Condition is not null)
                    {
                        GraphNode condition = ProjectExpression(doStmt.Condition);
                        ConnectData(condition, doNode, DoWhileLoopPayload.Condition);
                    }
                    if (ProjectStatement(doStmt.Statement) is { } bodyChain)
                        ConnectExec(doNode, DoWhileLoopPayload.Body, bodyChain.First, PortKey.ExecIn());
                    return new StatementChain(doNode, doNode);
                }

            case BreakStatementSyntax:
                {
                    GraphNode node = GraphNode.Break();
                    graph.AddNode(node);
                    return new StatementChain(node, node);
                }

            case ContinueStatementSyntax:
                {
                    GraphNode node = GraphNode.Continue();
                    graph.AddNode(node);
                    return new StatementChain(node, node);
                }

            case ThrowStatementSyntax throwStmt:
                {
                    GraphNode node = GraphNode.Throw();
                    graph.AddNode(node);
                    if (throwStmt.Expression is not null)
                        ConnectData(ProjectExpression(throwStmt.Expression), node, ThrowPayload.Exception);
                    return new StatementChain(node, node);
                }

            default:
                {
                    GraphNode fallback = GraphNode.RawFallback(stmt.ToString(), isStatement: true);
                    graph.AddNode(fallback);
                    return new StatementChain(fallback, fallback);
                }
        }
    }

    public GraphNode ProjectExpression(ExpressionSyntax expr)
    {
        switch (expr)
        {
            case ParenthesizedExpressionSyntax paren:
                return ProjectExpression(paren.Expression);

            case LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.NullLiteralExpression):
                {
                    GraphNode node = GraphNode.NullLiteral();
                    graph.AddNode(node);
                    return node;
                }

            case LiteralExpressionSyntax literal:
                {
                    TypeInfo info = semanticModel.GetTypeInfo(literal);
                    TypeRef type = new(info.Type?.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat) ?? "var");

                    GraphNode node = GraphNode.Literal(type, literal.Token.Text);
                    graph.AddNode(node);
                    return node;
                }

            case IdentifierNameSyntax identifier:
                {
                    GraphNode node = GraphNode.GetVariable(identifier.Identifier.Text);
                    graph.AddNode(node);
                    return node;
                }

            case BinaryExpressionSyntax binary when TryMapBinaryOperator(binary.Kind(), out var op):
                {
                    GraphNode node = GraphNode.BinaryOperator(op);
                    graph.AddNode(node);

                    ConnectData(ProjectExpression(binary.Left), node, BinaryOperatorPayload.A);
                    ConnectData(ProjectExpression(binary.Right), node, BinaryOperatorPayload.B);

                    return node;
                }

            case ConditionalExpressionSyntax conditional:
                {
                    GraphNode node = GraphNode.Ternary();
                    graph.AddNode(node);
                    ConnectData(ProjectExpression(conditional.Condition), node, TernaryPayload.Condition);
                    ConnectData(ProjectExpression(conditional.WhenTrue), node, TernaryPayload.TrueValue);
                    ConnectData(ProjectExpression(conditional.WhenFalse), node, TernaryPayload.FalseValue);
                    return node;
                }

            case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression } coalesce:
                {
                    GraphNode node = GraphNode.NullCoalescing();
                    graph.AddNode(node);
                    ConnectData(ProjectExpression(coalesce.Left), node, NullCoalescingPayload.Value);
                    ConnectData(ProjectExpression(coalesce.Right), node, NullCoalescingPayload.Fallback);
                    return node;
                }

            case CastExpressionSyntax cast:
                {
                    GraphNode node = GraphNode.Cast(new TypeRef(cast.Type.ToString()));
                    graph.AddNode(node);
                    ConnectData(ProjectExpression(cast.Expression), node, CastPayload.Value);
                    return node;
                }

            case ElementAccessExpressionSyntax element:
                {
                    GraphNode node = GraphNode.ArrayAccess();
                    graph.AddNode(node);
                    ConnectData(ProjectExpression(element.Expression), node, ArrayAccessPayload.Array);
                    if (element.ArgumentList.Arguments.Count > 0)
                        ConnectData(ProjectExpression(element.ArgumentList.Arguments[0].Expression), node, ArrayAccessPayload.Index);
                    return node;
                }

            case ArrayCreationExpressionSyntax arrayCreate:
                {
                    TypeRef elementType = new(arrayCreate.Type.ElementType.ToString());
                    int itemCount = arrayCreate.Initializer?.Expressions.Count ?? 0;
                    GraphNode node = GraphNode.Create(new ArrayLiteralPayload(elementType, itemCount));
                    graph.AddNode(node);
                    if (arrayCreate.Initializer is not null)
                    {
                        for (int i = 0; i < itemCount; i++)
                            ConnectData(ProjectExpression(arrayCreate.Initializer.Expressions[i]), node, ArrayLiteralPayload.Item(i));
                    }
                    return node;
                }

            case ObjectCreationExpressionSyntax objCreate:
                {
                    if (objCreate.Initializer is not null &&
                        semanticModel.GetTypeInfo(objCreate).Type is INamedTypeSymbol
                        {
                            OriginalDefinition.MetadataName: "List`1",
                            OriginalDefinition.ContainingNamespace: { } listNamespace,
                            TypeArguments.Length: 1
                        } listType &&
                        listNamespace.ToDisplayString() == "System.Collections.Generic")
                    {
                        TypeRef elementType = new(
                            listType.TypeArguments[0].ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));
                        int itemCount = objCreate.Initializer.Expressions.Count;
                        GraphNode listNode = GraphNode.Create(
                            new ListLiteralPayload(elementType, itemCount));

                        graph.AddNode(listNode);
                        for (int i = 0; i < itemCount; i++)
                        {
                            GraphNode itemNode = ProjectExpression(objCreate.Initializer.Expressions[i]);
                            ConnectData(itemNode, listNode, ListLiteralPayload.Item(i));
                        }

                        return listNode;
                    }

                    int argCount = objCreate.ArgumentList?.Arguments.Count ?? 0;
                    GraphNode node = GraphNode.ConstructObject(new TypeRef(objCreate.Type.ToString()), argCount);
                    graph.AddNode(node);

                    if (objCreate.ArgumentList is not null)
                    {
                        for (int i = 0; i < argCount; i++)
                        {
                            GraphNode argNode = ProjectExpression(objCreate.ArgumentList.Arguments[i].Expression);
                            ConnectData(argNode, node, ConstructObjectPayload.Arg(i));
                        }
                    }

                    return node;
                }

            case InvocationExpressionSyntax invocation:
                return ProjectInvocation(invocation);

            case MemberAccessExpressionSyntax memberAccess:
                {
                    ISymbol? symbol = semanticModel.GetSymbolInfo(memberAccess).Symbol;
                    bool isStatic = symbol?.IsStatic == true;
                    TypeRef? staticType = isStatic ? new TypeRef(memberAccess.Expression.ToString()) : null;

                    GraphNode node = GraphNode.MemberAccess(memberAccess.Name.Identifier.Text, staticType);
                    graph.AddNode(node);

                    if (!isStatic && memberAccess.Expression is not ThisExpressionSyntax)
                        ConnectData(ProjectExpression(memberAccess.Expression), node, MemberAccessPayload.Target);

                    return node;
                }

            default:
                {
                    GraphNode fallback = GraphNode.RawFallback(expr.ToString(), isStatement: false);
                    graph.AddNode(fallback);
                    return fallback;
                }
        }
    }

    private GraphNode ProjectInvocation(InvocationExpressionSyntax invocation)
    {
        ISymbol? symbol = semanticModel.GetSymbolInfo(invocation).Symbol;
        bool isStatic = symbol?.IsStatic == true;
        int argCount = invocation.ArgumentList.Arguments.Count;

        string methodName;
        TypeRef? staticType = null;
        ExpressionSyntax? instanceExpr = null;

        if (invocation.Expression is MemberAccessExpressionSyntax memberAccess)
        {
            methodName = memberAccess.Name.Identifier.Text;

            if (isStatic)
                staticType = new TypeRef(memberAccess.Expression.ToString());
            else if (memberAccess.Expression is not ThisExpressionSyntax)
                instanceExpr = memberAccess.Expression;
        }
        else
        {
            methodName = invocation.Expression.ToString();

            if (isStatic && symbol?.ContainingType is { } containing)
                staticType = new TypeRef(containing.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));
        }

        GraphNode node = GraphNode.InvokeMethod(methodName, staticType, argCount);
        graph.AddNode(node);

        if (instanceExpr is not null)
            ConnectData(ProjectExpression(instanceExpr), node, InvokeMethodPayload.Target);

        for (int i = 0; i < argCount; i++)
        {
            GraphNode argNode = ProjectExpression(invocation.ArgumentList.Arguments[i].Expression);
            ConnectData(argNode, node, InvokeMethodPayload.Arg(i));
        }

        return node;
    }

    private static bool TryMapBinaryOperator(SyntaxKind kind, out BinaryOperatorKind op)
    {
        op = kind switch
        {
            SyntaxKind.AddExpression => BinaryOperatorKind.Add,
            SyntaxKind.SubtractExpression => BinaryOperatorKind.Subtract,
            SyntaxKind.MultiplyExpression => BinaryOperatorKind.Multiply,
            SyntaxKind.DivideExpression => BinaryOperatorKind.Divide,
            SyntaxKind.EqualsExpression => BinaryOperatorKind.Equal,
            SyntaxKind.NotEqualsExpression => BinaryOperatorKind.NotEqual,
            SyntaxKind.LessThanExpression => BinaryOperatorKind.LessThan,
            SyntaxKind.GreaterThanExpression => BinaryOperatorKind.GreaterThan,
            SyntaxKind.LessThanOrEqualExpression => BinaryOperatorKind.LessOrEqual,
            SyntaxKind.GreaterThanOrEqualExpression => BinaryOperatorKind.GreaterOrEqual,
            SyntaxKind.LogicalAndExpression => BinaryOperatorKind.And,
            SyntaxKind.LogicalOrExpression => BinaryOperatorKind.Or,
            SyntaxKind.BitwiseAndExpression => BinaryOperatorKind.BitwiseAnd,
            SyntaxKind.BitwiseOrExpression => BinaryOperatorKind.BitwiseOr,
            SyntaxKind.ExclusiveOrExpression => BinaryOperatorKind.ExclusiveOr,
            SyntaxKind.LeftShiftExpression => BinaryOperatorKind.LeftShift,
            SyntaxKind.RightShiftExpression => BinaryOperatorKind.RightShift,
            SyntaxKind.UnsignedRightShiftExpression => BinaryOperatorKind.UnsignedRightShift,
            _ => (BinaryOperatorKind)(-1)
        };

        return (int)op >= 0;
    }
}

internal static class CSharpDiagnosticFactory
{
    public static Diagnostic Create(string id, string message)
        => Microsoft.CodeAnalysis.Diagnostic.Create(
            id,
            "CodeVisor",
            message,
            Microsoft.CodeAnalysis.DiagnosticSeverity.Error,
            Microsoft.CodeAnalysis.DiagnosticSeverity.Error,
            isEnabledByDefault: true,
            warningLevel: 0);
}

public record ProjectionResult(
    ScriptProject? Project,
    List<Diagnostic> RoslynErrors,
    List<GraphDiagnostic> GraphDiagnostics)
{
    public bool Succeeded => Project is not null && RoslynErrors.Count == 0;
}

public sealed class CSharpProjector
{
    public static ProjectionResult ProjectFromSource(
        string sourceCode,
        string projectName = "ImportedProject",
        IEnumerable<MetadataReference>? references = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(sourceCode))
                return new ProjectionResult(
                    null,
                    [CSharpDiagnosticFactory.Create("CSV000", "The source file is empty.")],
                    []);

            SyntaxTree tree = CSharpSyntaxTree.ParseText(sourceCode);
            CSharpCompilation compilation = CSharpCompilation.Create(
                assemblyName: "CodeVisorProjection",
                syntaxTrees: [tree],
                references: references ?? ClrTypeResolver.MetadataReferences,
                options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            List<Diagnostic> errors = [.. compilation.GetDiagnostics()
                .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)];
            if (errors.Count > 0)
                return new ProjectionResult(null, errors, []);

            SemanticModel semanticModel = compilation.GetSemanticModel(tree);
            CompilationUnitSyntax root = tree.GetCompilationUnitRoot();

            ScriptProject project = new() { Name = projectName };
            List<GraphDiagnostic> graphDiagnostics = [];
            ClassDeclarationSyntax[] classes = [.. root.DescendantNodes()
                .OfType<ClassDeclarationSyntax>()];
            if (classes.Length == 0)
                return new ProjectionResult(
                    null,
                    [CSharpDiagnosticFactory.Create("CSV001", "No class declarations were found in the source file.")],
                    []);

            foreach (ClassDeclarationSyntax classDecl in classes)
            {
                TypeDefinition typeDef = ProjectType(classDecl, semanticModel, graphDiagnostics);
                project.AddType(typeDef);
            }

            return new ProjectionResult(project, [], graphDiagnostics);
        }
        catch (Exception exception)
        {
            return new ProjectionResult(
                null,
                [CSharpDiagnosticFactory.Create("CSV002", $"The source could not be imported: {exception.Message}")],
                []);
        }
    }

    private static TypeDefinition ProjectType(
        ClassDeclarationSyntax classDecl,
        SemanticModel semanticModel,
        List<GraphDiagnostic> diagnostics)
    {
        string ns = classDecl.Ancestors()
            .OfType<BaseNamespaceDeclarationSyntax>()
            .FirstOrDefault()?.Name.ToString() ?? "Generated";

        TypeRef? baseType = classDecl.BaseList?.Types.FirstOrDefault() is { } firstBase
            ? new TypeRef(firstBase.Type.ToString())
            : null;

        TypeDefinition typeDef = new()
        {
            Namespace = ns,
            Name = classDecl.Identifier.Text,
            BaseType = baseType
        };

        foreach (FieldDeclarationSyntax field in classDecl.Members.OfType<FieldDeclarationSyntax>())
        {
            AccessModifier access = MapAccess(field.Modifiers);
            TypeRef type = new(field.Declaration.Type.ToString());

            foreach (VariableDeclaratorSyntax variable in field.Declaration.Variables)
            {
                MemberDefinition member = typeDef.AddMember(MemberKind.Field, variable.Identifier.Text);
                member.Access = access;
                member.IsStatic = field.Modifiers.Any(SyntaxKind.StaticKeyword);
                member.Type = type;
                member.InitializerExpression = variable.Initializer?.Value.ToString();
            }
        }

        foreach (PropertyDeclarationSyntax prop in classDecl.Members.OfType<PropertyDeclarationSyntax>())
        {
            MemberDefinition member = typeDef.AddMember(MemberKind.AutoProperty, prop.Identifier.Text);
            member.Access = MapAccess(prop.Modifiers);
            member.IsStatic = prop.Modifiers.Any(SyntaxKind.StaticKeyword);
            member.Type = new TypeRef(prop.Type.ToString());
            member.InitializerExpression = prop.Initializer?.Value.ToString();
        }

        foreach (ConstructorDeclarationSyntax ctor in classDecl.Members.OfType<ConstructorDeclarationSyntax>())
        {
            MethodGraph graph = ProjectMethodBody(
                name: classDecl.Identifier.Text,
                returnType: TypeRef.Void,
                access: MapAccess(ctor.Modifiers),
                isConstructor: true,
                parameters: ctor.ParameterList.Parameters,
                body: ctor.Body,
                expressionBody: ctor.ExpressionBody,
                semanticModel: semanticModel);

            diagnostics.AddRange(StructuralValidator.Validate(graph));
            typeDef.AddMethod(graph);
        }

        foreach (MethodDeclarationSyntax method in classDecl.Members.OfType<MethodDeclarationSyntax>())
        {
            MethodGraph graph = ProjectMethodBody(
                name: method.Identifier.Text,
                returnType: new TypeRef(method.ReturnType.ToString()),
                access: MapAccess(method.Modifiers),
                isConstructor: false,
                parameters: method.ParameterList.Parameters,
                body: method.Body,
                expressionBody: method.ExpressionBody,
                semanticModel: semanticModel);

            diagnostics.AddRange(StructuralValidator.Validate(graph));
            graph.IsStatic = method.Modifiers.Any(SyntaxKind.StaticKeyword);
            typeDef.AddMethod(graph);
        }

        return typeDef;
    }

    private static MethodGraph ProjectMethodBody(
        string name,
        TypeRef returnType,
        AccessModifier access,
        bool isConstructor,
        SeparatedSyntaxList<ParameterSyntax> parameters,
        BlockSyntax? body,
        ArrowExpressionClauseSyntax? expressionBody,
        SemanticModel semanticModel)
    {
        MethodGraph graph = MethodGraph.Create(name, returnType, access, isConstructor);

        foreach (ParameterSyntax param in parameters)
        {
            graph.AddParameter(new ParameterDefinition
            {
                Type = new TypeRef(param.Type?.ToString() ?? "object"),
                Name = param.Identifier.Text
            });
        }

        ProjectionContext ctx = new(graph, semanticModel);
        GraphNode entry = graph.Entry;

        if (body is not null)
        {
            if (ctx.ProjectStatements(body.Statements) is { } chain &&
                entry.Payload is IExecutionContinuationPayload { ContinuationExecOut: { } entryOut })
            {
                ctx.ConnectExec(entry, entryOut, chain.First, PortKey.ExecIn());
            }
        }
        else if (expressionBody is not null)
        {
            bool hasReturn = !isConstructor && returnType != TypeRef.Void;
            GraphNode retNode = GraphNode.Return(hasReturn);
            graph.AddNode(retNode);

            if (hasReturn)
            {
                GraphNode exprNode = ctx.ProjectExpression(expressionBody.Expression);
                ctx.ConnectData(exprNode, retNode, ReturnPayload.Value);
            }

            if (entry.Payload is IExecutionContinuationPayload { ContinuationExecOut: { } entryOut })
                ctx.ConnectExec(entry, entryOut, retNode, ReturnPayload.ExecIn);
        }

        return graph;
    }

    private static AccessModifier MapAccess(SyntaxTokenList modifiers)
    {
        if (modifiers.Any(SyntaxKind.PublicKeyword)) return AccessModifier.Public;
        if (modifiers.Any(SyntaxKind.ProtectedKeyword)) return AccessModifier.Protected;
        if (modifiers.Any(SyntaxKind.InternalKeyword)) return AccessModifier.Internal;
        return AccessModifier.Private;
    }

}