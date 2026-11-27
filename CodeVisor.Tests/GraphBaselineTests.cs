using System.Text;
using CodeVisor.Core.Model;
using CodeVisor.Core.Validation;
using CodeVisor.Core.CodeGen;
using CodeVisor.Core.Persistence;

namespace CodeVisor.Tests;

public class GraphBaselineTests
{
    [Fact]
    public void MethodGraphAlwaysStartsWithOneEntryNode()
    {
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);

        Assert.Single(graph.Nodes);
        Assert.IsType<EntryPayload>(graph.Entry.Payload);
    }

    [Fact]
    public void EveryPayloadCreatesAUniquePortKeySet()
    {
        GraphNode[] nodes =
        [
            GraphNode.Entry(),
            GraphNode.Return(true),
            GraphNode.IfBranch(),
            GraphNode.WhileLoop(),
            GraphNode.ForEachLoop(TypeRef.Int, "item"),
            GraphNode.DeclareVariable(TypeRef.Int, "value"),
            GraphNode.GetVariable("value"),
            GraphNode.SetVariable("value"),
            GraphNode.Literal(TypeRef.Int, "0"),
            GraphNode.ListLiteral(TypeRef.Int),
            GraphNode.BinaryOperator(BinaryOperatorKind.Add),
            GraphNode.ConstructObject(TypeRef.String, 1),
            GraphNode.InvokeMethod("Run", argCount: 2),
            GraphNode.MemberAccess("Value"),
            GraphNode.SetMember("Value"),
            GraphNode.RawFallback("// Unsupported C# statement", isStatement: true),
            GraphNode.RawFallback("default", isStatement: false)
        ];

        foreach (GraphNode node in nodes)
        {
            Assert.NotNull(node.Payload);
            Assert.True(
                node.Ports.Count > 0,
                $"Payload {node.Payload.GetType().Name} created no ports.");
            Assert.Equal(
                node.Ports.Count,
                node.Ports.Select(port => new
                {
                    port.Name,
                    port.Direction,
                    port.Category
                }).Distinct().Count());
        }
    }

    [Fact]
    public void ExecutionPortsConnectInTheExpectedDirection()
    {
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode entry = graph.Entry;
        GraphNode result = GraphNode.Return(false);
        graph.AddNode(result);

        NodePort entryOut = entry.GetPort(EntryPayload.ExecOut);
        NodePort resultIn = result.GetPort(ReturnPayload.ExecIn);

        Assert.True(graph.TryConnect(entryOut.Id, resultIn.Id, out GraphEdge? edge));
        Assert.NotNull(edge);
        Assert.False(graph.TryConnect(resultIn.Id, entryOut.Id, out _));
    }

    [Fact]
    public void SameDirectionPortsCannotBeConnected()
    {
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode entry = graph.Entry;
        GraphNode next = GraphNode.DeclareVariable(TypeRef.Int, "next");
        graph.AddNode(next);

        Assert.False(graph.TryConnect(
            entry.GetPort(EntryPayload.ExecOut).Id,
            next.GetPort(DeclareVariablePayload.ExecOut).Id,
            out _));
    }

    [Fact]
    public void CyclesAreRejected()
    {
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode first = GraphNode.DeclareVariable(TypeRef.Int, "first");
        GraphNode second = GraphNode.DeclareVariable(TypeRef.Int, "second");
        graph.AddNode(first);
        graph.AddNode(second);

        Assert.True(graph.TryConnect(first.GetPort(DeclareVariablePayload.ExecOut).Id,
            second.GetPort(DeclareVariablePayload.ExecIn).Id, out _));

        Assert.False(graph.TryConnect(second.GetPort(DeclareVariablePayload.ExecOut).Id,
            first.GetPort(DeclareVariablePayload.ExecIn).Id, out _));
    }

    [Fact]
    public void RequiredInputValidationReportsMissingConnections()
    {
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode returnNode = GraphNode.Return(true);
        graph.AddNode(returnNode);

        List<GraphDiagnostic> diagnostics = StructuralValidator.Validate(graph);

        Assert.Contains(diagnostics, diagnostic =>
            diagnostic.Code == "GRAPH001" &&
            diagnostic.NodeId == returnNode.Id &&
            diagnostic.PortId == returnNode.GetPort(ReturnPayload.Value).Id);
    }

    [Fact]
    public void DeletingAConnectedNodeRemovesAffectedEdges()
    {
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode returnNode = GraphNode.Return(false);
        graph.AddNode(returnNode);
        GraphNode entry = graph.Entry;
        Assert.True(graph.TryConnect(
            entry.GetPort(EntryPayload.ExecOut).Id,
            returnNode.GetPort(ReturnPayload.ExecIn).Id,
            out _));

        graph.DeleteNode(returnNode.Id);

        Assert.Empty(graph.Edges);
        Assert.DoesNotContain(graph.Nodes, node => node.Id == returnNode.Id);
    }

    [Fact]
    public void DynamicListCountAndPortsStayInSyncInCurrentBaseline()
    {
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode list = GraphNode.ListLiteral(TypeRef.Int);
        graph.AddNode(list);
        ListLiteralPayload payload = Assert.IsType<ListLiteralPayload>(list.Payload);

        Assert.Equal(0, payload.ItemCount);
        Assert.DoesNotContain(list.Ports, port => port.Name.StartsWith("Item", StringComparison.Ordinal));

        Assert.True(graph.SetCollectionItemCount(list.Id, 1));

        Assert.Equal(1, ((ListLiteralPayload)list.Payload).ItemCount);
        Assert.Contains(list.Ports, port => port.Matches(ListLiteralPayload.Item(0)) &&
                                           port.IsRequired);
    }

    [Fact]
    public void ReturnPayloadReconcilesItsValuePortInCurrentBaseline()
    {
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Int);
        GraphNode returnNode = GraphNode.Return(false);
        graph.AddNode(returnNode);
        Assert.DoesNotContain(returnNode.Ports, port => port.Matches(ReturnPayload.Value));

        graph.SynchronizeReturnNodes();

        Assert.Contains(returnNode.Ports, port => port.Matches(ReturnPayload.Value));
    }

    [Fact]
    public void ReconcilePortsPreservesExistingPortIds()
    {
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode list = GraphNode.Create(new ListLiteralPayload(TypeRef.Int, 1));
        graph.AddNode(list);
        Guid existingPortId = list.GetPort(ListLiteralPayload.Item(0)).Id;

        Assert.True(graph.SetCollectionItemCount(list.Id, 2));
        Assert.Equal(existingPortId, list.GetPort(ListLiteralPayload.Item(0)).Id);
        Assert.NotEqual(existingPortId, list.GetPort(ListLiteralPayload.Item(1)).Id);
    }

    [Fact]
    public void InvalidConnectionIdsFailWithoutThrowing()
    {
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);

        Assert.False(graph.TryConnect(Guid.NewGuid(), Guid.NewGuid(), out _));
    }

    [Fact]
    public void NodeSettingChangesAreValidatedAtTheGraphBoundary()
    {
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode foreachNode = GraphNode.ForEachLoop(TypeRef.Int, "item");
        graph.AddNode(foreachNode);

        Assert.True(graph.TrySetNodeSetting(
            foreachNode.Id,
            " nextItem ",
            out string normalized,
            out _));
        Assert.Equal("nextItem", normalized);
        Assert.Equal(
            "nextItem",
            Assert.IsAssignableFrom<IEditableSettingPayload>(foreachNode.Payload).SettingValue);

        Assert.False(graph.TrySetNodeSetting(
            foreachNode.Id,
            "bad-name",
            out _,
            out string error));
        Assert.NotEmpty(error);
    }

    [Fact]
    public void LiteralChangesAreValidatedAndFormattedAtTheGraphBoundary()
    {
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode literal = GraphNode.Literal(TypeRef.Int, "0");
        graph.AddNode(literal);

        Assert.True(graph.TrySetLiteralValue(
            literal.Id,
            "-42",
            out string rawLiteral,
            out _));
        Assert.Equal("-42", rawLiteral);

        Assert.False(graph.TrySetLiteralValue(
            literal.Id,
            "not-an-int",
            out _,
            out string error));
        Assert.NotEmpty(error);
    }

    [Fact]
    public void NodeCatalogMatchesDeclaredEmitterServices()
    {
        Assert.NotEmpty(NodeCatalog.Entries);

        foreach (NodeCatalogEntry entry in NodeCatalog.Entries)
        {
            if (entry.StatementEmitter)
                Assert.True(
                    CodeEmitterRegistry.HasStatement(entry.PayloadType),
                    $"Missing statement emitter for {entry.PayloadType.Name}.");
            if (entry.ExpressionEmitter)
                Assert.True(
                    CodeEmitterRegistry.HasExpression(entry.PayloadType),
                    $"Missing expression emitter for {entry.PayloadType.Name}.");
        }
    }

    [Fact]
    public void EmitterRegistryEmitsRegisteredExpressions()
    {
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode binary = GraphNode.BinaryOperator(BinaryOperatorKind.Add);
        graph.AddNode(binary);

        StringBuilder source = new();
        List<(Microsoft.CodeAnalysis.Text.TextSpan Span, Guid NodeId)> spans = [];
        EmitContext context = new(source, graph, spans);

        Assert.True(CodeEmitterRegistry.TryEmitExpression(context, binary, out string expression));
        Assert.Contains("+", expression);
    }

    [Fact]
    public void EntryNodeCannotBeDuplicatedOrDeleted()
    {
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode entry = graph.Entry;

        Assert.False(graph.AddNode(GraphNode.Entry()));
        Assert.False(graph.DeleteNode(entry.Id));
        Assert.Single(graph.Nodes);
        Assert.IsType<EntryPayload>(graph.Entry.Payload);
    }

    [Fact]
    public void ProjectSaveLoadPreservesGraphAndIds()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"CodeVisor-{Guid.NewGuid():N}.cvproj");
        try
        {
            ScriptProject project = new() { Name = "RoundTrip" };
            TypeDefinition type = new()
            {
                Name = "RoundTripType",
                Namespace = "RoundTrip"
            };
            MethodGraph method = MethodGraph.Create("Execute", TypeRef.Int);
            GraphNode literal = GraphNode.Literal(TypeRef.Int, "42");
            method.AddNode(literal);
            type.AddMethod(method);
            project.AddType(type);

            CodeVisorProjectStore.Save(project, tempPath);
            ScriptProject loaded = CodeVisorProjectStore.Load(tempPath);

            Assert.Equal(project.Id, loaded.Id);
            Assert.Equal("RoundTrip", loaded.Name);
            Assert.Single(loaded.Types);
            Assert.Equal("RoundTripType", loaded.Types[0].Name);
            Assert.Equal(method.Id, loaded.Types[0].Methods[0].Id);
            Assert.Equal(literal.Id, loaded.Types[0].Methods[0].Nodes
                .First(node => node.Payload is LiteralPayload).Id);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }
}
