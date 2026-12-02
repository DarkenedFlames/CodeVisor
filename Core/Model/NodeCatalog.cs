namespace CodeVisor.Core.Model;

public sealed record NodeCatalogEntry(
    Type PayloadType,
    string Discriminator,
    bool StatementEmitter,
    bool ExpressionEmitter,
    bool ProjectionSupport,
    bool PortableRawFallback = false);

public static class NodeCatalog
{
    public static IReadOnlyList<NodeCatalogEntry> Entries { get; } =
    [
        new(typeof(EntryPayload), "entry", true, false, true),
        new(typeof(ReturnPayload), "return", true, false, true),
        new(typeof(IfBranchPayload), "if", true, false, true),
        new(typeof(WhileLoopPayload), "while", true, false, true),
        new(typeof(ForEachLoopPayload), "foreach", true, true, true),
        new(typeof(DeclareVariablePayload), "declareVar", true, false, true),
        new(typeof(GetVariablePayload), "getVar", false, true, true),
        new(typeof(SetVariablePayload), "setVar", true, false, true),
        new(typeof(NullLiteralPayload), "nullLiteral", false, true, true),
        new(typeof(LiteralPayload), "literal", false, true, true),
        new(typeof(ListLiteralPayload), "list", false, true, true),
        new(typeof(BinaryOperatorPayload), "binaryOp", false, true, true),
        new(typeof(ConstructObjectPayload), "construct", false, true, true),
        new(typeof(InvokeMethodPayload), "invoke", true, true, true),
        new(typeof(MemberAccessPayload), "memberAccess", false, true, true),
        new(typeof(SetMemberPayload), "setMember", true, false, true),
        new(typeof(UnaryOperatorPayload), "unaryOp", false, true, false),
        new(typeof(TernaryPayload), "ternary", false, true, false),
        new(typeof(NullCoalescingPayload), "nullCoalesce", false, true, false),
        new(typeof(CastPayload), "cast", false, true, false),
        new(typeof(TypeReferencePayload), "typeReference", false, true, false),
        new(typeof(IsPayload), "is", false, true, false),
        new(typeof(AsPayload), "as", false, true, false),
        new(typeof(ArrayLiteralPayload), "arrayLiteral", false, true, false),
        new(typeof(ArrayAccessPayload), "arrayAccess", false, true, false),
        new(typeof(CollectionAddPayload), "collectionAdd", true, false, false),
        new(typeof(CollectionRemovePayload), "collectionRemove", true, false, false),
        new(typeof(ForLoopPayload), "for", true, false, false),
        new(typeof(DoWhileLoopPayload), "doWhile", true, false, false),
        new(typeof(BreakPayload), "break", true, false, false),
        new(typeof(ContinuePayload), "continue", true, false, false),
        new(typeof(ThrowPayload), "throw", true, false, false),
        new(typeof(RawCodeFallbackPayload), "rawCode", true, true, true, PortableRawFallback: true)
    ];
}
