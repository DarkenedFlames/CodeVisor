using Microsoft.CodeAnalysis;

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
        PortKey outKey = producer.Payload.PrimaryDataOut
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
            else if (combined.Value.Last.Payload.ContinuationExecOut is { } nextOutKey)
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
                    GraphNode node = NodeFactory.CreateReturn(hasValue);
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
                        GraphNode node = NodeFactory.CreateDeclareVariable(varType, variable.Identifier.Text);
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
                        else if (chain.Value.Last.Payload.ContinuationExecOut is { } nextOutKey)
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

                    GraphNode node = NodeFactory.CreateSetMember(memberAccess.Name.Identifier.Text, staticType);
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
                    GraphNode node = NodeFactory.CreateSetVariable(targetVar.Identifier.Text);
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
                    GraphNode ifNode = NodeFactory.CreateIfBranch();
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
                    GraphNode whileNode = NodeFactory.CreateWhileLoop();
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
                    GraphNode forEachNode = NodeFactory.CreateForEachLoop(elemType, forEachStmt.Identifier.Text);
                    graph.AddNode(forEachNode);

                    GraphNode colNode = ProjectExpression(forEachStmt.Expression);
                    ConnectData(colNode, forEachNode, ForEachLoopPayload.Collection);

                    if (ProjectStatement(forEachStmt.Statement) is { } bodyChain)
                        ConnectExec(forEachNode, ForEachLoopPayload.Body, bodyChain.First, PortKey.ExecIn());

                    return new StatementChain(forEachNode, forEachNode);
                }

            default:
                {
                    GraphNode fallback = NodeFactory.CreateRawFallback(stmt.ToString(), isStatement: true);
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

            case LiteralExpressionSyntax literal:
                {
                    TypeInfo info = semanticModel.GetTypeInfo(literal);
                    TypeRef type = new(info.Type?.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat) ?? "var");

                    GraphNode node = NodeFactory.CreateLiteral(type, literal.Token.Text);
                    graph.AddNode(node);
                    return node;
                }

            case IdentifierNameSyntax identifier:
                {
                    GraphNode node = NodeFactory.CreateGetVariable(identifier.Identifier.Text);
                    graph.AddNode(node);
                    return node;
                }

            case BinaryExpressionSyntax binary when TryMapBinaryOperator(binary.Kind(), out var op):
                {
                    GraphNode node = NodeFactory.CreateBinaryOperator(op);
                    graph.AddNode(node);

                    ConnectData(ProjectExpression(binary.Left), node, BinaryOperatorPayload.A);
                    ConnectData(ProjectExpression(binary.Right), node, BinaryOperatorPayload.B);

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
                        GraphNode listNode = NodeFactory.CreateListLiteral(elementType);
                        int itemCount = objCreate.Initializer.Expressions.Count;
                        listNode.Payload = listNode.Payload.WithCollectionItemCount(itemCount);
                        for (int i = 0; i < itemCount; i++)
                            listNode.Ports.Add(NodePort.FromKey(ListLiteralPayload.Item(i), isRequired: true));

                        graph.AddNode(listNode);
                        for (int i = 0; i < itemCount; i++)
                        {
                            GraphNode itemNode = ProjectExpression(objCreate.Initializer.Expressions[i]);
                            ConnectData(itemNode, listNode, ListLiteralPayload.Item(i));
                        }

                        return listNode;
                    }

                    int argCount = objCreate.ArgumentList?.Arguments.Count ?? 0;
                    GraphNode node = NodeFactory.CreateConstructObject(new TypeRef(objCreate.Type.ToString()), argCount);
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

                    GraphNode node = NodeFactory.CreateMemberAccess(memberAccess.Name.Identifier.Text, staticType);
                    graph.AddNode(node);

                    if (!isStatic && memberAccess.Expression is not ThisExpressionSyntax)
                        ConnectData(ProjectExpression(memberAccess.Expression), node, MemberAccessPayload.Target);

                    return node;
                }

            default:
                {
                    GraphNode fallback = NodeFactory.CreateRawFallback(expr.ToString(), isStatement: false);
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

        GraphNode node = NodeFactory.CreateInvokeMethod(methodName, staticType, argCount);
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
            _ => (BinaryOperatorKind)(-1)
        };

        return (int)op >= 0;
    }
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
    public ProjectionResult ProjectFromSource(
        string sourceCode,
        string projectName = "ImportedProject",
        IEnumerable<MetadataReference>? references = null)
    {
        SyntaxTree tree = CSharpSyntaxTree.ParseText(sourceCode);

        CSharpCompilation compilation = CSharpCompilation.Create(
            assemblyName: "CodeVisorProjection",
            syntaxTrees: [tree],
            references: references ?? GetDefaultReferences(),
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        List<Diagnostic> errors = compilation.GetDiagnostics()
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .ToList();

        if (errors.Count > 0)
            return new ProjectionResult(null, errors, []);

        SemanticModel semanticModel = compilation.GetSemanticModel(tree);
        CompilationUnitSyntax root = tree.GetCompilationUnitRoot();

        ScriptProject project = new() { Name = projectName };
        List<GraphDiagnostic> graphDiagnostics = [];

        foreach (ClassDeclarationSyntax classDecl in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
        {
            TypeDefinition typeDef = ProjectType(classDecl, semanticModel, graphDiagnostics);
            project.Types.Add(typeDef);
        }

        return new ProjectionResult(project, [], graphDiagnostics);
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
                typeDef.Members.Add(new MemberDefinition
                {
                    Access = access,
                    Kind = MemberKind.Field,
                    Type = type,
                    Name = variable.Identifier.Text,
                    InitializerExpression = variable.Initializer?.Value.ToString()
                });
            }
        }

        foreach (PropertyDeclarationSyntax prop in classDecl.Members.OfType<PropertyDeclarationSyntax>())
        {
            typeDef.Members.Add(new MemberDefinition
            {
                Access = MapAccess(prop.Modifiers),
                Kind = MemberKind.AutoProperty,
                Type = new TypeRef(prop.Type.ToString()),
                Name = prop.Identifier.Text,
                InitializerExpression = prop.Initializer?.Value.ToString()
            });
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
            typeDef.Methods.Add(graph);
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
            typeDef.Methods.Add(graph);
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
        MethodGraph graph = GraphFactory.CreateMethodGraph(name, returnType, access, isConstructor);

        foreach (ParameterSyntax param in parameters)
        {
            graph.Parameters.Add(new ParameterDefinition
            {
                Type = new TypeRef(param.Type?.ToString() ?? "object"),
                Name = param.Identifier.Text
            });
        }

        ProjectionContext ctx = new(graph, semanticModel);
        GraphNode entry = graph.GetNode<EntryPayload>();

        if (body is not null)
        {
            if (ctx.ProjectStatements(body.Statements) is { } chain &&
                entry.Payload.ContinuationExecOut is { } entryOut)
            {
                ctx.ConnectExec(entry, entryOut, chain.First, PortKey.ExecIn());
            }
        }
        else if (expressionBody is not null)
        {
            bool hasReturn = !isConstructor && returnType != TypeRef.Void;
            GraphNode retNode = NodeFactory.CreateReturn(hasReturn);
            graph.AddNode(retNode);

            if (hasReturn)
            {
                GraphNode exprNode = ctx.ProjectExpression(expressionBody.Expression);
                ctx.ConnectData(exprNode, retNode, ReturnPayload.Value);
            }

            if (entry.Payload.ContinuationExecOut is { } entryOut)
                ctx.ConnectExec(entry, entryOut, retNode, ReturnPayload.ExecIn);
        }

        graph.ApplySpineLayout();
        return graph;
    }

    private static AccessModifier MapAccess(SyntaxTokenList modifiers)
    {
        if (modifiers.Any(SyntaxKind.PublicKeyword)) return AccessModifier.Public;
        if (modifiers.Any(SyntaxKind.ProtectedKeyword)) return AccessModifier.Protected;
        if (modifiers.Any(SyntaxKind.InternalKeyword)) return AccessModifier.Internal;
        return AccessModifier.Private;
    }

    private static IEnumerable<MetadataReference> GetDefaultReferences() =>
    [
        MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(Console).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(Enumerable).Assembly.Location)
    ];
}