using System.Text.Json.Serialization;

namespace CodeVisor.Core.Model;

// ==========================================
// Enums & Value Objects
// ==========================================

public enum AccessModifier { Public, Private, Protected, Internal }
public enum MemberKind { Field, AutoProperty }
public enum PortDirection { Input, Output }
public enum PortCategory { Execution, Data }

public enum BinaryOperatorKind
{
    Add, Subtract, Multiply, Divide,
    Equal, NotEqual, LessThan, GreaterThan, LessOrEqual, GreaterOrEqual,
    And, Or
}

public readonly record struct TypeRef(string Name)
{
    public static readonly TypeRef Void = new("void");
    public static readonly TypeRef Int = new("int");
    public static readonly TypeRef Float = new("float");
    public static readonly TypeRef Bool = new("bool");
    public static readonly TypeRef String = new("string");
    public static readonly TypeRef Var = new("var");

    public override string ToString() => Name;
}

public enum NodeSettingKind
{
    None,
    Identifier,
    TypeName,
    CSharpStatement,
    CSharpExpression
}

public readonly record struct PortKey(
    string Name,
    PortDirection Direction,
    PortCategory? Category = null)
{
    public static PortKey DataIn(string name) => new(name, PortDirection.Input, PortCategory.Data);
    public static PortKey DataOut(string name) => new(name, PortDirection.Output, PortCategory.Data);
    public static PortKey ExecIn(string name = "ExecIn") => new(name, PortDirection.Input, PortCategory.Execution);
    public static PortKey ExecOut(string name = "ExecOut") => new(name, PortDirection.Output, PortCategory.Execution);

    public static PortKey Arg(int index) => DataIn($"Arg{index}");
}

// ==========================================
// Project, Type & Member Definitions
// ==========================================

public class ScriptProject
{
    public Guid Id { get; } = Guid.NewGuid();
    public string Name { get; set; } = "NewProject";
    public List<TypeDefinition> Types { get; set; } = [];
}

public class TypeDefinition
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Namespace { get; set; } = "Generated";
    public string Name { get; set; } = "NewClass";
    public TypeRef? BaseType { get; set; }
    public List<MemberDefinition> Members { get; set; } = [];
    public List<MethodGraph> Methods { get; set; } = [];
}

public class MemberDefinition
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public AccessModifier Access { get; set; } = AccessModifier.Public;
    public MemberKind Kind { get; set; } = MemberKind.Field;
    public TypeRef Type { get; set; } = TypeRef.Int;
    public string Name { get; set; } = "NewMember";
    public string? InitializerExpression { get; set; }
}

public class ParameterDefinition
{
    public Guid Id { get; } = Guid.NewGuid();
    public TypeRef Type { get; set; } = TypeRef.Int;
    public string Name { get; set; } = "param";
}

// ==========================================
// Method Graph, Flat Nodes & Ports
// ==========================================

public class MethodGraph
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public AccessModifier Access { get; set; } = AccessModifier.Public;
    public bool IsConstructor { get; set; }
    public TypeRef ReturnType { get; set; } = TypeRef.Void;
    public string Name { get; set; } = "Execute";
    public List<ParameterDefinition> Parameters { get; set; } = [];
    public List<GraphNode> Nodes { get; set; } = [];
    public List<GraphEdge> Edges { get; set; } = [];
}

public class NodePort
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public PortDirection Direction { get; set; }
    public PortCategory Category { get; set; }
    public bool IsRequired { get; set; }

    public static NodePort FromKey(PortKey key, bool isRequired = false) => new()
    {
        Name = key.Name,
        Direction = key.Direction,
        Category = key.Category ?? throw new ArgumentException("PortCategory must be specified when creating a NodePort.", nameof(key)),
        IsRequired = isRequired
    };
}

public class GraphNode
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public float X { get; set; }
    public float Y { get; set; }
    public required INodePayload Payload { get; set; }
    public List<NodePort> Ports { get; set; } = [];
}

public class GraphEdge
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SourcePortId { get; set; }
    public Guid TargetPortId { get; set; }
}

// ==========================================
// Polymorphic Typed Payloads (Closed Union)
// ==========================================

[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(EntryPayload), "entry")]
[JsonDerivedType(typeof(ReturnPayload), "return")]
[JsonDerivedType(typeof(IfBranchPayload), "if")]
[JsonDerivedType(typeof(WhileLoopPayload), "while")]
[JsonDerivedType(typeof(ForEachLoopPayload), "foreach")]
[JsonDerivedType(typeof(DeclareVariablePayload), "declareVar")]
[JsonDerivedType(typeof(GetVariablePayload), "getVar")]
[JsonDerivedType(typeof(SetVariablePayload), "setVar")]
[JsonDerivedType(typeof(LiteralPayload), "literal")]
[JsonDerivedType(typeof(ListLiteralPayload), "list")]
[JsonDerivedType(typeof(BinaryOperatorPayload), "binaryOp")]
[JsonDerivedType(typeof(ConstructObjectPayload), "construct")]
[JsonDerivedType(typeof(InvokeMethodPayload), "invoke")]
[JsonDerivedType(typeof(MemberAccessPayload), "memberAccess")]
[JsonDerivedType(typeof(SetMemberPayload), "setMember")]
[JsonDerivedType(typeof(RawCodeFallbackPayload), "rawCode")]
public interface INodePayload
{
    // Prevents external assemblies from implementing INodePayload while keeping JSON serialization public
    internal void Seal() { }

    PortKey? PrimaryDataOut { get; }
    PortKey? ContinuationExecOut { get; }
    bool CanDelete { get; }
    string Title { get; }
    string? SettingLabel { get; }
    NodeSettingKind SettingKind { get; }
    string SettingValue { get; }
    string? DeclaredVariableName { get; }
    bool IsCollection { get; }
    int CollectionItemCount { get; }
    PortKey CollectionItemPort(int index);
    IEnumerable<TypeRef> ReferencedTypes { get; }
    TypeRef? LiteralType { get; }
    string LiteralRawValue { get; }
    INodePayload WithSettingValue(string value);
    INodePayload WithLiteralRawValue(string value);
    INodePayload WithCollectionItemCount(int count);
    INodePayload ReplaceTypeReference(TypeRef oldType, TypeRef newType);
}

public abstract record NodePayloadBase : INodePayload
{
    public virtual PortKey? PrimaryDataOut => null;
    public virtual PortKey? ContinuationExecOut => null;
    public virtual bool CanDelete => true;
    public abstract string Title { get; }
    public virtual string? SettingLabel => null;
    public virtual NodeSettingKind SettingKind => NodeSettingKind.None;
    public virtual string SettingValue => string.Empty;
    public virtual string? DeclaredVariableName => null;
    public virtual bool IsCollection => false;
    public virtual int CollectionItemCount => 0;
    public virtual PortKey CollectionItemPort(int index)
        => throw new InvalidOperationException($"{GetType().Name} does not have collection item ports.");
    public virtual IEnumerable<TypeRef> ReferencedTypes => [];
    public virtual TypeRef? LiteralType => null;
    public virtual string LiteralRawValue => string.Empty;
    public virtual INodePayload WithSettingValue(string value) => this;
    public virtual INodePayload WithLiteralRawValue(string value) => this;
    public virtual INodePayload WithCollectionItemCount(int count)
        => throw new InvalidOperationException($"{GetType().Name} is not a collection node.");
    public virtual INodePayload ReplaceTypeReference(TypeRef oldType, TypeRef newType) => this;
}

public sealed record EntryPayload : NodePayloadBase
{
    public static readonly PortKey ExecOut = PortKey.ExecOut();
    public override bool CanDelete => false;
    public override PortKey? ContinuationExecOut => ExecOut;
    public override string Title => "Entry";
}

public sealed record ReturnPayload(bool HasReturnValue) : NodePayloadBase
{
    public static readonly PortKey ExecIn = PortKey.ExecIn();
    public static readonly PortKey Value = PortKey.DataIn("Value");
    public override string Title => "Return";
}

public sealed record IfBranchPayload : NodePayloadBase
{
    public static readonly PortKey ExecIn = PortKey.ExecIn();
    public static readonly PortKey Condition = PortKey.DataIn("Condition");
    public static readonly PortKey True = PortKey.ExecOut("True");
    public static readonly PortKey False = PortKey.ExecOut("False");
    public static readonly PortKey ExecOut = PortKey.ExecOut();

    public override PortKey? ContinuationExecOut => ExecOut;
    public override string Title => "If Branch";
}

public sealed record WhileLoopPayload : NodePayloadBase
{
    public static readonly PortKey ExecIn = PortKey.ExecIn();
    public static readonly PortKey Condition = PortKey.DataIn("Condition");
    public static readonly PortKey Body = PortKey.ExecOut("Body");
    public static readonly PortKey Completed = PortKey.ExecOut("Completed");

    public override PortKey? ContinuationExecOut => Completed;
    public override string Title => "While Loop";
}

public sealed record ForEachLoopPayload(TypeRef ElementType, string ItemVariableName) : NodePayloadBase
{
    public static readonly PortKey ExecIn = PortKey.ExecIn();
    public static readonly PortKey Collection = PortKey.DataIn("Collection");
    public static readonly PortKey Body = PortKey.ExecOut("Body");
    public static readonly PortKey Completed = PortKey.ExecOut("Completed");
    public static readonly PortKey Item = PortKey.DataOut("Item");

    public override PortKey? PrimaryDataOut => Item;
    public override PortKey? ContinuationExecOut => Completed;
    public override string Title => $"ForEach({ItemVariableName})";
    public override string SettingLabel => "Item name";
    public override NodeSettingKind SettingKind => NodeSettingKind.Identifier;
    public override string SettingValue => ItemVariableName;
    public override string? DeclaredVariableName => ItemVariableName;
    public override IEnumerable<TypeRef> ReferencedTypes => [ElementType];
    public override INodePayload WithSettingValue(string value) => this with { ItemVariableName = value };
    public override INodePayload ReplaceTypeReference(TypeRef oldType, TypeRef newType)
        => ElementType == oldType ? this with { ElementType = newType } : this;
}

public sealed record DeclareVariablePayload(TypeRef Type, string VariableName) : NodePayloadBase
{
    public static readonly PortKey ExecIn = PortKey.ExecIn();
    public static readonly PortKey ExecOut = PortKey.ExecOut();
    public static readonly PortKey Value = PortKey.DataIn("Value");

    public override PortKey? ContinuationExecOut => ExecOut;
    public override string Title => $"Declare {Type} {VariableName}";
    public override string SettingLabel => "Variable name";
    public override NodeSettingKind SettingKind => NodeSettingKind.Identifier;
    public override string SettingValue => VariableName;
    public override string? DeclaredVariableName => VariableName;
    public override IEnumerable<TypeRef> ReferencedTypes => [Type];
    public override INodePayload WithSettingValue(string value) => this with { VariableName = value };
    public override INodePayload ReplaceTypeReference(TypeRef oldType, TypeRef newType)
        => Type == oldType ? this with { Type = newType } : this;
}

public sealed record GetVariablePayload(string VariableName) : NodePayloadBase
{
    public static readonly PortKey Value = PortKey.DataOut("Value");
    public override PortKey? PrimaryDataOut => Value;
    public override string Title => $"Get {VariableName}";
    public override string SettingLabel => "Variable name";
    public override NodeSettingKind SettingKind => NodeSettingKind.Identifier;
    public override string SettingValue => VariableName;
    public override INodePayload WithSettingValue(string value) => this with { VariableName = value };
}

public sealed record SetVariablePayload(string VariableName) : NodePayloadBase
{
    public static readonly PortKey ExecIn = PortKey.ExecIn();
    public static readonly PortKey ExecOut = PortKey.ExecOut();
    public static readonly PortKey Value = PortKey.DataIn("Value");

    public override PortKey? ContinuationExecOut => ExecOut;
    public override string Title => $"Set {VariableName}";
    public override string SettingLabel => "Variable name";
    public override NodeSettingKind SettingKind => NodeSettingKind.Identifier;
    public override string SettingValue => VariableName;
    public override INodePayload WithSettingValue(string value) => this with { VariableName = value };
}

public sealed record LiteralPayload(TypeRef Type, string RawLiteral) : NodePayloadBase
{
    public static readonly PortKey Value = PortKey.DataOut("Value");
    public override PortKey? PrimaryDataOut => Value;
    public override string Title => $"{Type} {RawLiteral}";
    public override IEnumerable<TypeRef> ReferencedTypes => [Type];
    public override TypeRef? LiteralType => Type;
    public override string LiteralRawValue => RawLiteral;
    public override INodePayload WithLiteralRawValue(string value) => this with { RawLiteral = value };
    public override INodePayload ReplaceTypeReference(TypeRef oldType, TypeRef newType)
        => Type == oldType ? this with { Type = newType } : this;
}

public sealed record BinaryOperatorPayload(BinaryOperatorKind Operator) : NodePayloadBase
{
    public static readonly PortKey A = PortKey.DataIn("A");
    public static readonly PortKey B = PortKey.DataIn("B");
    public static readonly PortKey Result = PortKey.DataOut("Result");

    public override PortKey? PrimaryDataOut => Result;
    public override string Title => Operator.ToString();
}

public sealed record ConstructObjectPayload(TypeRef TargetType, int ArgumentCount = 0) : NodePayloadBase
{
    public static readonly PortKey Instance = PortKey.DataOut("Instance");
    public static PortKey Arg(int index) => PortKey.Arg(index);

    public override PortKey? PrimaryDataOut => Instance;
    public override string Title => $"new() {TargetType}";
    public override string SettingLabel => "Target type";
    public override NodeSettingKind SettingKind => NodeSettingKind.TypeName;
    public override string SettingValue => TargetType.Name;
    public override IEnumerable<TypeRef> ReferencedTypes => [TargetType];
    public override INodePayload WithSettingValue(string value) => this with { TargetType = new TypeRef(value) };
    public override INodePayload ReplaceTypeReference(TypeRef oldType, TypeRef newType)
        => TargetType == oldType ? this with { TargetType = newType } : this;
}

public sealed record ListLiteralPayload(TypeRef ElementType, int ItemCount = 0) : NodePayloadBase
{
    public static readonly PortKey Value = PortKey.DataOut("Value");
    public static PortKey Item(int index) => PortKey.DataIn($"Item{index}");

    public override PortKey? PrimaryDataOut => Value;
    public override string Title => $"List<{ElementType}> ({ItemCount})";
    public override bool IsCollection => true;
    public override int CollectionItemCount => ItemCount;
    public override PortKey CollectionItemPort(int index) => Item(index);
    public override INodePayload WithCollectionItemCount(int count) => this with { ItemCount = count };
    public override IEnumerable<TypeRef> ReferencedTypes => [ElementType];
    public override INodePayload ReplaceTypeReference(TypeRef oldType, TypeRef newType)
        => ElementType == oldType ? this with { ElementType = newType } : this;
}

public sealed record InvokeMethodPayload(
    string MethodName,
    TypeRef? StaticTargetType = null,
    int ArgumentCount = 0) : NodePayloadBase
{
    public static readonly PortKey ExecIn = PortKey.ExecIn();
    public static readonly PortKey ExecOut = PortKey.ExecOut();
    public static readonly PortKey Target = PortKey.DataIn("Target");
    public static readonly PortKey Result = PortKey.DataOut("Result");
    public static PortKey Arg(int index) => PortKey.Arg(index);

    public override PortKey? PrimaryDataOut => Result;
    public override PortKey? ContinuationExecOut => ExecOut;
    public override string Title => MethodName;
    public override string SettingLabel => "Method name";
    public override NodeSettingKind SettingKind => NodeSettingKind.Identifier;
    public override string SettingValue => MethodName;
    public override IEnumerable<TypeRef> ReferencedTypes
        => StaticTargetType is { } type ? [type] : [];
    public override INodePayload WithSettingValue(string value) => this with { MethodName = value };
    public override INodePayload ReplaceTypeReference(TypeRef oldType, TypeRef newType)
        => StaticTargetType == oldType ? this with { StaticTargetType = newType } : this;
}

public sealed record MemberAccessPayload(string MemberName, TypeRef? StaticTargetType = null) : NodePayloadBase
{
    public static readonly PortKey Target = PortKey.DataIn("Target");
    public static readonly PortKey Value = PortKey.DataOut("Value");
    public override PortKey? PrimaryDataOut => Value;
    public override string Title => MemberName;
    public override string SettingLabel => "Member name";
    public override NodeSettingKind SettingKind => NodeSettingKind.Identifier;
    public override string SettingValue => MemberName;
    public override IEnumerable<TypeRef> ReferencedTypes
        => StaticTargetType is { } type ? [type] : [];
    public override INodePayload WithSettingValue(string value) => this with { MemberName = value };
    public override INodePayload ReplaceTypeReference(TypeRef oldType, TypeRef newType)
        => StaticTargetType == oldType ? this with { StaticTargetType = newType } : this;
}

public sealed record SetMemberPayload(string MemberName, TypeRef? StaticTargetType = null) : NodePayloadBase
{
    public static readonly PortKey ExecIn = PortKey.ExecIn();
    public static readonly PortKey ExecOut = PortKey.ExecOut();
    public static readonly PortKey Target = PortKey.DataIn("Target");
    public static readonly PortKey Value = PortKey.DataIn("Value");

    public override PortKey? ContinuationExecOut => ExecOut;
    public override string Title => $"Set {MemberName}";
    public override string SettingLabel => "Member name";
    public override NodeSettingKind SettingKind => NodeSettingKind.Identifier;
    public override string SettingValue => MemberName;
    public override IEnumerable<TypeRef> ReferencedTypes
        => StaticTargetType is { } type ? [type] : [];
    public override INodePayload WithSettingValue(string value) => this with { MemberName = value };
    public override INodePayload ReplaceTypeReference(TypeRef oldType, TypeRef newType)
        => StaticTargetType == oldType ? this with { StaticTargetType = newType } : this;
}

public sealed record RawCodeFallbackPayload(string CSharpCode, bool IsStatement) : NodePayloadBase
{
    public static readonly PortKey ExecIn = PortKey.ExecIn();
    public static readonly PortKey ExecOut = PortKey.ExecOut();
    public static readonly PortKey Result = PortKey.DataOut("Result");
    public override PortKey? PrimaryDataOut => IsStatement ? null : Result;
    public override PortKey? ContinuationExecOut => IsStatement ? ExecOut : null;
    public override string Title => "C# Code Block";
    public override string SettingLabel => "C# code";
    public override NodeSettingKind SettingKind
        => IsStatement ? NodeSettingKind.CSharpStatement : NodeSettingKind.CSharpExpression;
    public override string SettingValue => CSharpCode;
    public override INodePayload WithSettingValue(string value) => this with { CSharpCode = value };
}