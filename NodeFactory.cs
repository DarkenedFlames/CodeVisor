using System.Collections.Generic;
using CodeVisor.Core.Model;

namespace CodeVisor.Core.Queries;

public static class NodeFactory
{
    private static NodePort Port(PortKey key, bool isRequired = false)
        => NodePort.FromKey(key, isRequired);

    private static NodePort RequiredPort(PortKey key)
        => NodePort.FromKey(key, isRequired: true);

    public static GraphNode CreateEntry() => new()
    {
        Payload = new EntryPayload(),
        Ports = [Port(EntryPayload.ExecOut)]
    };

    public static GraphNode CreateReturn(bool hasReturnValue) => new()
    {
        Payload = new ReturnPayload(hasReturnValue),
        Ports = hasReturnValue
            ? [Port(ReturnPayload.ExecIn), RequiredPort(ReturnPayload.Value)]
            : [Port(ReturnPayload.ExecIn)]
    };

    public static GraphNode CreateIfBranch() => new()
    {
        Payload = new IfBranchPayload(),
        Ports =
        [
            Port(IfBranchPayload.ExecIn),
            RequiredPort(IfBranchPayload.Condition),
            Port(IfBranchPayload.True),
            Port(IfBranchPayload.False),
            Port(IfBranchPayload.ExecOut)
        ]
    };

    public static GraphNode CreateWhileLoop() => new()
    {
        Payload = new WhileLoopPayload(),
        Ports =
        [
            Port(WhileLoopPayload.ExecIn),
            RequiredPort(WhileLoopPayload.Condition),
            Port(WhileLoopPayload.Body),
            Port(WhileLoopPayload.Completed)
        ]
    };

    public static GraphNode CreateForEachLoop(TypeRef elementType, string itemName) => new()
    {
        Payload = new ForEachLoopPayload(elementType, itemName),
        Ports =
        [
            Port(ForEachLoopPayload.ExecIn),
            RequiredPort(ForEachLoopPayload.Collection),
            Port(ForEachLoopPayload.Body),
            Port(ForEachLoopPayload.Item),
            Port(ForEachLoopPayload.Completed)
        ]
    };

    public static GraphNode CreateDeclareVariable(TypeRef type, string name) => new()
    {
        Payload = new DeclareVariablePayload(type, name),
        Ports =
        [
            Port(DeclareVariablePayload.ExecIn),
            Port(DeclareVariablePayload.Value, isRequired: false),
            Port(DeclareVariablePayload.ExecOut)
        ]
    };

    public static GraphNode CreateGetVariable(string name) => new()
    {
        Payload = new GetVariablePayload(name),
        Ports = [Port(GetVariablePayload.Value)]
    };

    public static GraphNode CreateSetVariable(string name) => new()
    {
        Payload = new SetVariablePayload(name),
        Ports =
        [
            Port(SetVariablePayload.ExecIn),
            RequiredPort(SetVariablePayload.Value),
            Port(SetVariablePayload.ExecOut)
        ]
    };

    public static GraphNode CreateLiteral(TypeRef type, string rawLiteral) => new()
    {
        Payload = new LiteralPayload(type, rawLiteral),
        Ports = [Port(LiteralPayload.Value)]
    };

    public static GraphNode CreateListLiteral(TypeRef elementType) => new()
    {
        Payload = new ListLiteralPayload(elementType),
        Ports = [Port(ListLiteralPayload.Value)]
    };

    public static GraphNode CreateBinaryOperator(BinaryOperatorKind op) => new()
    {
        Payload = new BinaryOperatorPayload(op),
        Ports =
        [
            RequiredPort(BinaryOperatorPayload.A),
            RequiredPort(BinaryOperatorPayload.B),
            Port(BinaryOperatorPayload.Result)
        ]
    };

    public static GraphNode CreateConstructObject(TypeRef targetType, int argCount = 0)
    {
        List<NodePort> ports = [Port(ConstructObjectPayload.Instance)];

        for (int i = 0; i < argCount; i++)
            ports.Add(RequiredPort(ConstructObjectPayload.Arg(i)));

        return new GraphNode
        {
            Payload = new ConstructObjectPayload(targetType, argCount),
            Ports = ports
        };
    }

    public static GraphNode CreateInvokeMethod(string methodName, TypeRef? staticType = null, int argCount = 0)
    {
        List<NodePort> ports =
        [
            Port(InvokeMethodPayload.ExecIn),
            Port(InvokeMethodPayload.ExecOut),
            Port(InvokeMethodPayload.Result)
        ];

        if (staticType is null)
            ports.Add(Port(InvokeMethodPayload.Target, isRequired: false));

        for (int i = 0; i < argCount; i++)
            ports.Add(RequiredPort(InvokeMethodPayload.Arg(i)));

        return new GraphNode
        {
            Payload = new InvokeMethodPayload(methodName, staticType, argCount),
            Ports = ports
        };
    }

    public static GraphNode CreateMemberAccess(string memberName, TypeRef? staticType = null)
    {
        List<NodePort> ports = [Port(MemberAccessPayload.Value)];

        if (staticType is null)
            ports.Add(Port(MemberAccessPayload.Target, isRequired: false));

        return new GraphNode
        {
            Payload = new MemberAccessPayload(memberName, staticType),
            Ports = ports
        };
    }

    public static GraphNode CreateSetMember(string memberName, TypeRef? staticType = null)
    {
        List<NodePort> ports =
        [
            Port(SetMemberPayload.ExecIn),
            RequiredPort(SetMemberPayload.Value),
            Port(SetMemberPayload.ExecOut)
        ];

        if (staticType is null)
            ports.Add(Port(SetMemberPayload.Target));

        return new GraphNode
        {
            Payload = new SetMemberPayload(memberName, staticType),
            Ports = ports
        };
    }

    public static GraphNode CreateRawFallback(string code, bool isStatement) => new()
    {
        Payload = new RawCodeFallbackPayload(code, isStatement),
        Ports = isStatement
            ? [Port(RawCodeFallbackPayload.ExecIn), Port(RawCodeFallbackPayload.ExecOut)]
            : [Port(RawCodeFallbackPayload.Result)]
    };
}