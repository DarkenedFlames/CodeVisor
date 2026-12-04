using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace CodeVisor.Core.Model;

// ==========================================
// Enums & Value Objects
// ==========================================

public enum AccessModifier { Public, Private, Protected, Internal }
public enum MemberKind { Field, AutoProperty }
public enum TypeDeclarationKind { Class, Struct, Interface, Enum }
public enum PortDirection { Input, Output }
public enum PortCategory { Execution, Data }
public enum ConnectionFailureReason
{
    None,
    SamePort,
    MissingPort,
    DirectionMismatch,
    CategoryMismatch,
    SameNode,
    DuplicateConnection,
    WouldCreateCycle
}

public enum BinaryOperatorKind
{
    Add, Subtract, Multiply, Divide,
    Equal, NotEqual, LessThan, GreaterThan, LessOrEqual, GreaterOrEqual,
    And, Or,
    BitwiseAnd, BitwiseOr, ExclusiveOr,
    LeftShift, RightShift, UnsignedRightShift
}

public enum UnaryOperatorKind
{
    Not, Negate, Positive, Complement,
    PreIncrement, PreDecrement, PostIncrement, PostDecrement
}

public enum TypeNullability
{
    Unspecified,
    NonNullable,
    NullableReference,
    NullableValue
}

public readonly record struct TypeRef(
    string Name,
    Guid? ProjectTypeId = null,
    string? ClrTypeIdentity = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ImmutableArray<TypeRef> GenericArguments { get; init; } = [];
    public TypeNullability Nullability { get; init; }

    public static readonly TypeRef Void = new("void");
    public static readonly TypeRef Int = new("int");
    public static readonly TypeRef Float = new("float");
    public static readonly TypeRef Bool = new("bool");
    public static readonly TypeRef String = new("string");

    public static TypeRef Constructed(string name, params TypeRef[] genericArguments)
        => new(name) { GenericArguments = [.. genericArguments] };

    public bool Equals(TypeRef other)
        => Name == other.Name &&
           ProjectTypeId == other.ProjectTypeId &&
           ClrTypeIdentity == other.ClrTypeIdentity &&
           Nullability == other.Nullability &&
           GetGenericArguments().SequenceEqual(other.GetGenericArguments());

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(Name, StringComparer.Ordinal);
        hash.Add(ProjectTypeId);
        hash.Add(ClrTypeIdentity, StringComparer.Ordinal);
        hash.Add(Nullability);
        foreach (TypeRef argument in GetGenericArguments())
            hash.Add(argument);
        return hash.ToHashCode();
    }

    public override string ToString()
        => Nullability is TypeNullability.NullableReference or TypeNullability.NullableValue &&
           !Name.EndsWith('?')
            ? $"{Name}?"
            : Name;

    private ImmutableArray<TypeRef> GetGenericArguments()
        => GenericArguments.IsDefault ? [] : GenericArguments;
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
    PortCategory Category)
{
    public static PortKey DataIn(string name) => new(name, PortDirection.Input, PortCategory.Data);
    public static PortKey DataOut(string name) => new(name, PortDirection.Output, PortCategory.Data);
    public static PortKey ExecIn(string name = "ExecIn") => new(name, PortDirection.Input, PortCategory.Execution);
    public static PortKey ExecOut(string name = "ExecOut") => new(name, PortDirection.Output, PortCategory.Execution);

    public static PortKey Arg(int index) => DataIn($"Arg{index}");
}

public readonly record struct PortDefinition(
    PortKey Key,
    bool IsRequired = false);

// ==========================================
// Project, Type & Member Definitions
// ==========================================

public class ScriptProject
{
    private readonly List<TypeDefinition> _types = [];
    private readonly List<string> _assemblyReferences = [];
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "NewProject";
    public IReadOnlyList<TypeDefinition> Types => _types;
    public IReadOnlyList<string> AssemblyReferences => _assemblyReferences;
    public void AddType(TypeDefinition type) => _types.Add(type);
    public bool RemoveType(TypeDefinition type) => _types.Remove(type);

    public bool AddAssemblyReference(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"Assembly reference '{fullPath}' does not exist.", fullPath);
        if (_assemblyReferences.Contains(fullPath, StringComparer.OrdinalIgnoreCase))
            return false;

        _assemblyReferences.Add(fullPath);
        return true;
    }

    public bool RemoveAssemblyReference(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = Path.GetFullPath(path);
        int index = _assemblyReferences.FindIndex(reference =>
            string.Equals(reference, fullPath, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
            return false;

        _assemblyReferences.RemoveAt(index);
        return true;
    }
}

internal static class ModelCollectionOrdering
{
    public static bool Move<T>(List<T> items, T item, int targetIndex)
    {
        int currentIndex = items.IndexOf(item);
        if (currentIndex < 0 ||
            targetIndex < 0 ||
            targetIndex >= items.Count ||
            currentIndex == targetIndex)
            return false;

        items.RemoveAt(currentIndex);
        items.Insert(targetIndex, item);
        return true;
    }
}

public class TypeDefinition
{
    private readonly List<MemberDefinition> _members = [];
    private readonly List<MethodGraph> _methods = [];
    private readonly List<TypeRef> _interfaces = [];
    private readonly List<EnumValueDefinition> _enumValues = [];
    private TypeDeclarationKind _declarationKind;
    private TypeRef? _baseType;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Namespace { get; set; } = "Generated";
    public string Name { get; set; } = "NewClass";
    public TypeDeclarationKind DeclarationKind
    {
        get => _declarationKind;
        set
        {
            ValidateDeclarationKind(value);
            _declarationKind = value;
        }
    }

    public TypeRef? BaseType
    {
        get => _baseType;
        set
        {
            if (value is not null && DeclarationKind != TypeDeclarationKind.Class)
                throw new InvalidOperationException(
                    $"{DeclarationKind} declarations cannot have a base class.");
            _baseType = value;
        }
    }

    public IReadOnlyList<MemberDefinition> Members => _members;
    public IReadOnlyList<MethodGraph> Methods => _methods;
    public IReadOnlyList<TypeRef> Interfaces => _interfaces;
    public IReadOnlyList<EnumValueDefinition> EnumValues => _enumValues;

    public MemberDefinition AddMember(MemberKind kind, string name)
    {
        if (DeclarationKind == TypeDeclarationKind.Enum ||
            DeclarationKind == TypeDeclarationKind.Interface && kind == MemberKind.Field)
            throw new InvalidOperationException(
                $"{DeclarationKind} declarations cannot contain {kind} members.");

        MemberDefinition member = new() { Name = name, Kind = kind };
        _members.Add(member);
        return member;
    }
    public bool RemoveMember(MemberDefinition member) => _members.Remove(member);
    public bool MoveMember(MemberDefinition member, int targetIndex)
        => ModelCollectionOrdering.Move(_members, member, targetIndex);
    public MethodGraph AddMethod(MethodGraph method)
    {
        ArgumentNullException.ThrowIfNull(method);
        if (DeclarationKind == TypeDeclarationKind.Enum ||
            DeclarationKind == TypeDeclarationKind.Interface && method.IsConstructor)
            throw new InvalidOperationException(
                $"{DeclarationKind} declarations cannot contain this method.");

        _methods.Add(method);
        return method;
    }

    public bool RemoveMethod(MethodGraph method) => _methods.Remove(method);
    public bool MoveMethod(MethodGraph method, int targetIndex)
        => ModelCollectionOrdering.Move(_methods, method, targetIndex);

    public void ReplaceInterfaces(IEnumerable<TypeRef> interfaces)
    {
        ArgumentNullException.ThrowIfNull(interfaces);
        TypeRef[] updatedInterfaces = [.. interfaces];
        if (DeclarationKind == TypeDeclarationKind.Enum && updatedInterfaces.Length > 0)
            throw new InvalidOperationException("Enum declarations cannot implement interfaces.");
        _interfaces.Clear();
        _interfaces.AddRange(updatedInterfaces);
    }

    public EnumValueDefinition AddEnumValue(string name)
    {
        if (DeclarationKind != TypeDeclarationKind.Enum)
            throw new InvalidOperationException("Only enum declarations can contain enum values.");

        EnumValueDefinition value = new() { Name = name };
        _enumValues.Add(value);
        return value;
    }

    public bool RemoveEnumValue(EnumValueDefinition value) => _enumValues.Remove(value);

    private void ValidateDeclarationKind(TypeDeclarationKind declarationKind)
    {
        if (!Enum.IsDefined(declarationKind))
            throw new ArgumentOutOfRangeException(nameof(declarationKind));
        if (declarationKind == _declarationKind)
            return;

        if (declarationKind == TypeDeclarationKind.Enum &&
            (_baseType is not null || _interfaces.Count > 0 ||
             _members.Count > 0 || _methods.Count > 0))
            throw new InvalidOperationException(
                "Remove class members, methods, base types, and interfaces before changing to an enum.");
        if (declarationKind != TypeDeclarationKind.Enum && _enumValues.Count > 0)
            throw new InvalidOperationException(
                "Remove enum values before changing to a non-enum declaration.");
        if (declarationKind is TypeDeclarationKind.Struct or TypeDeclarationKind.Interface &&
            _baseType is not null)
            throw new InvalidOperationException(
                $"{declarationKind} declarations cannot have a base class.");
        if (declarationKind == TypeDeclarationKind.Interface &&
            (_members.Any(member => member.Kind == MemberKind.Field) ||
             _methods.Any(method => method.IsConstructor)))
            throw new InvalidOperationException(
                "Remove fields and constructors before changing to an interface.");
    }
}

public class EnumValueDefinition
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "Value";
}

public class MemberDefinition
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public AccessModifier Access { get; set; } = AccessModifier.Public;
    public bool IsStatic { get; set; }
    public MemberKind Kind { get; set; } = MemberKind.Field;
    public TypeRef Type { get; set; } = TypeRef.Int;
    public string Name { get; set; } = "NewMember";
    public string? InitializerExpression { get; set; }
}

public class ParameterDefinition
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public TypeRef Type { get; set; } = TypeRef.Int;
    public string Name { get; set; } = "param";
}

// ==========================================
// Method Graph, Flat Nodes & Ports
// ==========================================

public partial class MethodGraph
{
    private readonly List<ParameterDefinition> _parameters = [];
    private readonly List<GraphNode> _nodes = [];
    private readonly List<GraphEdge> _edges = [];

    public Guid Id { get; set; } = Guid.NewGuid();
    public AccessModifier Access { get; set; } = AccessModifier.Public;
    public bool IsStatic { get; set; }
    public bool IsConstructor { get; set; }
    public TypeRef ReturnType { get; set; } = TypeRef.Void;
    public string Name { get; set; } = "Execute";
    public IReadOnlyList<ParameterDefinition> Parameters => _parameters;
    public IReadOnlyList<GraphNode> Nodes => _nodes;
    public IReadOnlyList<GraphEdge> Edges => _edges;

    public static MethodGraph Create(
        string name,
        TypeRef returnType,
        AccessModifier access = AccessModifier.Public,
        bool isConstructor = false)
    {
        MethodGraph graph = new()
        {
            Name = name,
            ReturnType = returnType,
            Access = access,
            IsConstructor = isConstructor
        };
        GraphNode entry = GraphNode.Create(new EntryPayload());
        graph.AddNode(entry);
        return graph;
    }

    public void AddParameter(ParameterDefinition parameter) => _parameters.Add(parameter);
    public bool RemoveParameter(ParameterDefinition parameter) => _parameters.Remove(parameter);
    public bool MoveParameter(ParameterDefinition parameter, int targetIndex)
        => ModelCollectionOrdering.Move(_parameters, parameter, targetIndex);
    public bool AddNode(GraphNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.Payload is EntryPayload &&
            _nodes.Any(candidate => candidate.Payload is EntryPayload))
            return false;
        _nodes.Add(node);
        return true;
    }
    public bool RemoveNode(GraphNode node) => _nodes.Remove(node);
    public void AddEdge(GraphEdge edge) => _edges.Add(edge);
    public bool RemoveEdge(GraphEdge edge) => _edges.Remove(edge);
    public bool RemoveEdges(Predicate<GraphEdge> match) => _edges.RemoveAll(match) > 0;

}

public partial class NodePort
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public PortDirection Direction { get; set; }
    public PortCategory Category { get; set; }
    public bool IsRequired { get; set; }

    public bool IsData => Category == PortCategory.Data;
    public bool IsExecution => Category == PortCategory.Execution;
    public bool IsInputPort => Direction == PortDirection.Input;
    public bool IsOutputPort => Direction == PortDirection.Output;

    public bool Matches(PortKey key) =>
        Name == key.Name &&
        Direction == key.Direction &&
        Category == key.Category;

    public static NodePort FromKey(PortKey key, bool isRequired = false) => new()
    {
        Name = key.Name,
        Direction = key.Direction,
        Category = key.Category,
        IsRequired = isRequired
    };
}

public partial class GraphNode
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required INodePayload Payload { get; set; }
    private List<NodePort> _ports = [];
    public IReadOnlyList<NodePort> Ports => _ports;

    public NodePort GetPort(PortKey key) =>
        Ports.First(port => port.Matches(key));

    public IEnumerable<NodePort> RequiredInputPorts =>
        Ports.Where(port => port.IsInputPort && port.IsRequired);

    public static GraphNode Create(INodePayload payload)
    {
        payload = payload switch
        {
            ForEachLoopPayload loop when loop.VariableId is null || loop.VariableId == Guid.Empty =>
                loop with { VariableId = Guid.NewGuid() },
            DeclareVariablePayload declaration when
                declaration.VariableId is null || declaration.VariableId == Guid.Empty =>
                declaration with { VariableId = Guid.NewGuid() },
            ForLoopPayload loop when loop.VariableId is null || loop.VariableId == Guid.Empty =>
                loop with { VariableId = Guid.NewGuid() },
            _ => payload
        };
        GraphNode node = new() { Payload = payload };
        node.ReconcilePorts();
        return node;
    }

    public static GraphNode Entry() => Create(new EntryPayload());
    public static GraphNode Return(bool hasReturnValue) => Create(new ReturnPayload(hasReturnValue));
    public static GraphNode IfBranch() => Create(new IfBranchPayload());
    public static GraphNode WhileLoop() => Create(new WhileLoopPayload());
    public static GraphNode ForEachLoop(TypeRef elementType, string itemName) =>
        Create(new ForEachLoopPayload(elementType, itemName, Guid.NewGuid()));
    public static GraphNode DeclareVariable(TypeRef type, string name) =>
        Create(new DeclareVariablePayload(type, name, Guid.NewGuid()));
    public static GraphNode GetVariable(string name, Guid? variableId = null) =>
        Create(new GetVariablePayload(name, variableId));
    public static GraphNode SetVariable(string name, Guid? variableId = null) =>
        Create(new SetVariablePayload(name, variableId));
    public static GraphNode NullLiteral() => Create(new NullLiteralPayload());
    public static GraphNode Literal(TypeRef type, string rawLiteral) => Create(new LiteralPayload(type, rawLiteral));
    public static GraphNode ListLiteral(TypeRef elementType) => Create(new ListLiteralPayload(elementType));
    public static GraphNode BinaryOperator(BinaryOperatorKind op) => Create(new BinaryOperatorPayload(op));
    public static GraphNode ConstructObject(TypeRef targetType, int argCount = 0) => Create(new ConstructObjectPayload(targetType, argCount));
    public static GraphNode InvokeMethod(string methodName, TypeRef? staticType = null, int argCount = 0) => Create(new InvokeMethodPayload(methodName, staticType, argCount));
    public static GraphNode MemberAccess(string memberName, TypeRef? staticType = null) => Create(new MemberAccessPayload(memberName, staticType));
    public static GraphNode SetMember(string memberName, TypeRef? staticType = null) => Create(new SetMemberPayload(memberName, staticType));
    public static GraphNode UnaryOperator(UnaryOperatorKind op) => Create(new UnaryOperatorPayload(op));
    public static GraphNode Ternary() => Create(new TernaryPayload());
    public static GraphNode NullCoalescing() => Create(new NullCoalescingPayload());
    public static GraphNode Cast(TypeRef targetType) => Create(new CastPayload(targetType));
    public static GraphNode TypeReference(TypeRef type) => Create(new TypeReferencePayload(type));
    public static GraphNode Is() => Create(new IsPayload());
    public static GraphNode As() => Create(new AsPayload());
    public static GraphNode ArrayLiteral(TypeRef elementType) => Create(new ArrayLiteralPayload(elementType));
    public static GraphNode ArrayAccess() => Create(new ArrayAccessPayload());
    public static GraphNode CollectionAdd() => Create(new CollectionAddPayload());
    public static GraphNode CollectionRemove() => Create(new CollectionRemovePayload());
    public static GraphNode ForLoop(string indexName) =>
        Create(new ForLoopPayload(indexName, Guid.NewGuid()));
    public static GraphNode DoWhileLoop() => Create(new DoWhileLoopPayload());
    public static GraphNode Break() => Create(new BreakPayload());
    public static GraphNode Continue() => Create(new ContinuePayload());
    public static GraphNode Throw() => Create(new ThrowPayload());
    public static GraphNode RawFallback(string code, bool isStatement) => Create(new RawCodeFallbackPayload(code, isStatement));

    public void ReplacePayload(INodePayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        Payload = payload;
        ReconcilePorts();
    }

    public void ReconcilePorts()
    {
        Dictionary<PortKey, NodePort> existing = Ports.ToDictionary(
            port => new PortKey(port.Name, port.Direction, port.Category));

        List<NodePort> reconciled = [];
        foreach (PortDefinition definition in Payload.Ports)
        {
            if (existing.Remove(definition.Key, out NodePort? port))
            {
                port.IsRequired = definition.IsRequired;
                reconciled.Add(port);
            }
            else
            {
                reconciled.Add(NodePort.FromKey(definition.Key, definition.IsRequired));
            }
        }

        _ports = reconciled;
    }
}

public class GraphEdge
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SourcePortId { get; set; }
    public Guid TargetPortId { get; set; }

    public bool IsConnectedToPort(Guid portId) =>
        SourcePortId == portId || TargetPortId == portId;

    public bool IsConnectedToNode(GraphNode node) =>
        node.Ports.Any(port => IsConnectedToPort(port.Id));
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
[JsonDerivedType(typeof(NullLiteralPayload), "nullLiteral")]
[JsonDerivedType(typeof(LiteralPayload), "literal")]
[JsonDerivedType(typeof(ListLiteralPayload), "list")]
[JsonDerivedType(typeof(BinaryOperatorPayload), "binaryOp")]
[JsonDerivedType(typeof(ConstructObjectPayload), "construct")]
[JsonDerivedType(typeof(InvokeMethodPayload), "invoke")]
[JsonDerivedType(typeof(MemberAccessPayload), "memberAccess")]
[JsonDerivedType(typeof(SetMemberPayload), "setMember")]
[JsonDerivedType(typeof(UnaryOperatorPayload), "unaryOp")]
[JsonDerivedType(typeof(TernaryPayload), "ternary")]
[JsonDerivedType(typeof(NullCoalescingPayload), "nullCoalesce")]
[JsonDerivedType(typeof(CastPayload), "cast")]
[JsonDerivedType(typeof(TypeReferencePayload), "typeReference")]
[JsonDerivedType(typeof(IsPayload), "is")]
[JsonDerivedType(typeof(AsPayload), "as")]
[JsonDerivedType(typeof(ArrayLiteralPayload), "arrayLiteral")]
[JsonDerivedType(typeof(ArrayAccessPayload), "arrayAccess")]
[JsonDerivedType(typeof(CollectionAddPayload), "collectionAdd")]
[JsonDerivedType(typeof(CollectionRemovePayload), "collectionRemove")]
[JsonDerivedType(typeof(ForLoopPayload), "for")]
[JsonDerivedType(typeof(DoWhileLoopPayload), "doWhile")]
[JsonDerivedType(typeof(BreakPayload), "break")]
[JsonDerivedType(typeof(ContinuePayload), "continue")]
[JsonDerivedType(typeof(ThrowPayload), "throw")]
[JsonDerivedType(typeof(RawCodeFallbackPayload), "rawCode")]
public interface INodePayload
{
    // Prevents external assemblies from implementing INodePayload while keeping JSON serialization public
    internal void Seal() { }

    IReadOnlyList<PortDefinition> Ports { get; }
    bool CanDelete { get; }
    string Title { get; }
    INodePayload ReplaceTypeReference(TypeRef oldType, TypeRef newType);
}

public interface IEditableSettingPayload : INodePayload
{
    string? SettingLabel { get; }
    NodeSettingKind SettingKind { get; }
    string SettingValue { get; }
    INodePayload WithSettingValue(string value);
}

public interface ILiteralValuePayload : INodePayload
{
    TypeRef? LiteralType { get; }
    string LiteralRawValue { get; }
    INodePayload WithLiteralRawValue(string value);
}

public interface ICollectionPayload : INodePayload
{
    int CollectionItemCount { get; }
    INodePayload WithCollectionItemCount(int count);
}

public interface IDeclaredVariablePayload : INodePayload
{
    string? DeclaredVariableName { get; }
    Guid? VariableId { get; }
}

public interface IReferencedVariablePayload : INodePayload
{
    string VariableName { get; }
    Guid? VariableId { get; }
    INodePayload WithVariableId(Guid? variableId);
    INodePayload WithVariableName(string variableName);
}

public interface IReferencedTypePayload : INodePayload
{
    IEnumerable<TypeRef> ReferencedTypes { get; }
}

public interface IExecutionContinuationPayload : INodePayload
{
    PortKey? ContinuationExecOut { get; }
}

public interface IPrimaryDataOutputPayload : INodePayload
{
    PortKey? PrimaryDataOut { get; }
}

public abstract record NodePayloadBase : INodePayload
{
    public virtual PortKey? PrimaryDataOut => null;
    public virtual PortKey? ContinuationExecOut => null;
    public virtual IReadOnlyList<PortDefinition> PortDefinitions => [];
    public virtual IReadOnlyList<PortDefinition> Ports => PortDefinitions;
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

public sealed record EntryPayload : NodePayloadBase, IExecutionContinuationPayload
{
    public static readonly PortKey ExecOut = PortKey.ExecOut();
    public override bool CanDelete => false;
    public override PortKey? ContinuationExecOut => ExecOut;
    public override IReadOnlyList<PortDefinition> PortDefinitions =>
        [new(ExecOut)];
    public override string Title => "Entry";
}

public sealed record ReturnPayload(bool HasReturnValue) : NodePayloadBase
{
    public static readonly PortKey ExecIn = PortKey.ExecIn();
    public static readonly PortKey Value = PortKey.DataIn("Value");
    public override IReadOnlyList<PortDefinition> PortDefinitions =>
        HasReturnValue
            ? [new(ExecIn), new(Value, true)]
            : [new(ExecIn)];
    public override string Title => "Return";
}

public sealed record IfBranchPayload : NodePayloadBase, IExecutionContinuationPayload
{
    public static readonly PortKey ExecIn = PortKey.ExecIn();
    public static readonly PortKey Condition = PortKey.DataIn("Condition");
    public static readonly PortKey True = PortKey.ExecOut("True");
    public static readonly PortKey False = PortKey.ExecOut("False");
    public static readonly PortKey ExecOut = PortKey.ExecOut();

    public override PortKey? ContinuationExecOut => ExecOut;
    public override IReadOnlyList<PortDefinition> PortDefinitions =>
        [new(ExecIn), new(Condition, true), new(True), new(False), new(ExecOut)];
    public override string Title => "If Branch";
}

public sealed record WhileLoopPayload : NodePayloadBase, IExecutionContinuationPayload
{
    public static readonly PortKey ExecIn = PortKey.ExecIn();
    public static readonly PortKey Condition = PortKey.DataIn("Condition");
    public static readonly PortKey Body = PortKey.ExecOut("Body");
    public static readonly PortKey Completed = PortKey.ExecOut("Completed");

    public override PortKey? ContinuationExecOut => Completed;
    public override IReadOnlyList<PortDefinition> PortDefinitions =>
        [new(ExecIn), new(Condition, true), new(Body), new(Completed)];
    public override string Title => "While Loop";
}

public sealed record ForEachLoopPayload(
    TypeRef ElementType,
    string ItemVariableName,
    Guid? VariableId = null) : NodePayloadBase,
    IPrimaryDataOutputPayload, IExecutionContinuationPayload, IEditableSettingPayload,
    IDeclaredVariablePayload, IReferencedTypePayload
{
    public static readonly PortKey ExecIn = PortKey.ExecIn();
    public static readonly PortKey Collection = PortKey.DataIn("Collection");
    public static readonly PortKey Body = PortKey.ExecOut("Body");
    public static readonly PortKey Completed = PortKey.ExecOut("Completed");
    public static readonly PortKey Item = PortKey.DataOut("Item");

    public override PortKey? PrimaryDataOut => Item;
    public override PortKey? ContinuationExecOut => Completed;
    public override IReadOnlyList<PortDefinition> PortDefinitions =>
        [new(ExecIn), new(Collection, true), new(Body), new(Item), new(Completed)];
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

public sealed record DeclareVariablePayload(
    TypeRef Type,
    string VariableName,
    Guid? VariableId = null) : NodePayloadBase,
    IExecutionContinuationPayload, IEditableSettingPayload, IDeclaredVariablePayload, IReferencedTypePayload
{
    public static readonly PortKey ExecIn = PortKey.ExecIn();
    public static readonly PortKey ExecOut = PortKey.ExecOut();
    public static readonly PortKey TypeInput = PortKey.DataIn("Type");
    public static readonly PortKey Value = PortKey.DataIn("Value");

    public override PortKey? ContinuationExecOut => ExecOut;
    public override IReadOnlyList<PortDefinition> PortDefinitions =>
        [new(ExecIn), new(TypeInput), new(Value), new(ExecOut)];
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

public sealed record GetVariablePayload(
    string VariableName,
    Guid? VariableId = null) : NodePayloadBase,
    IPrimaryDataOutputPayload, IEditableSettingPayload, IReferencedVariablePayload
{
    public static readonly PortKey Value = PortKey.DataOut("Value");
    public override PortKey? PrimaryDataOut => Value;
    public override IReadOnlyList<PortDefinition> PortDefinitions => [new(Value)];
    public override string Title => $"Get {VariableName}";
    public override string SettingLabel => "Variable name";
    public override NodeSettingKind SettingKind => NodeSettingKind.Identifier;
    public override string SettingValue => VariableName;
    public override INodePayload WithSettingValue(string value) => this with { VariableName = value };
    public INodePayload WithVariableId(Guid? variableId) => this with { VariableId = variableId };
    public INodePayload WithVariableName(string variableName) => this with { VariableName = variableName };
}

public sealed record SetVariablePayload(
    string VariableName,
    Guid? VariableId = null) : NodePayloadBase,
    IExecutionContinuationPayload, IEditableSettingPayload, IReferencedVariablePayload
{
    public static readonly PortKey ExecIn = PortKey.ExecIn();
    public static readonly PortKey ExecOut = PortKey.ExecOut();
    public static readonly PortKey Value = PortKey.DataIn("Value");

    public override PortKey? ContinuationExecOut => ExecOut;
    public override IReadOnlyList<PortDefinition> PortDefinitions =>
        [new(ExecIn), new(Value, true), new(ExecOut)];
    public override string Title => $"Set {VariableName}";
    public override string SettingLabel => "Variable name";
    public override NodeSettingKind SettingKind => NodeSettingKind.Identifier;
    public override string SettingValue => VariableName;
    public override INodePayload WithSettingValue(string value) => this with { VariableName = value };
    public INodePayload WithVariableId(Guid? variableId) => this with { VariableId = variableId };
    public INodePayload WithVariableName(string variableName) => this with { VariableName = variableName };
}

public sealed record NullLiteralPayload : NodePayloadBase, IPrimaryDataOutputPayload
{
    public static readonly PortKey Value = PortKey.DataOut("Value");
    public override PortKey? PrimaryDataOut => Value;
    public override IReadOnlyList<PortDefinition> PortDefinitions => [new(Value)];
    public override string Title => "null";
}

public sealed record LiteralPayload(TypeRef Type, string RawLiteral) : NodePayloadBase,
    IPrimaryDataOutputPayload, ILiteralValuePayload, IReferencedTypePayload
{
    public static readonly PortKey Value = PortKey.DataOut("Value");
    public override PortKey? PrimaryDataOut => Value;
    public override IReadOnlyList<PortDefinition> PortDefinitions => [new(Value)];
    public override string Title => $"{Type} {RawLiteral}";
    public override IEnumerable<TypeRef> ReferencedTypes => [Type];
    public override TypeRef? LiteralType => Type;
    public override string LiteralRawValue => RawLiteral;
    public override INodePayload WithLiteralRawValue(string value) => this with { RawLiteral = value };
    public override INodePayload ReplaceTypeReference(TypeRef oldType, TypeRef newType)
        => Type == oldType ? this with { Type = newType } : this;
}

public sealed record BinaryOperatorPayload(BinaryOperatorKind Operator) : NodePayloadBase,
    IPrimaryDataOutputPayload
{
    public static readonly PortKey A = PortKey.DataIn("A");
    public static readonly PortKey B = PortKey.DataIn("B");
    public static readonly PortKey Result = PortKey.DataOut("Result");

    public override PortKey? PrimaryDataOut => Result;
    public override IReadOnlyList<PortDefinition> PortDefinitions =>
        [new(A, true), new(B, true), new(Result)];
    public override string Title => Operator.ToString();
}

public sealed record ConstructObjectPayload(TypeRef TargetType, int ArgumentCount = 0) : NodePayloadBase,
    IPrimaryDataOutputPayload, IEditableSettingPayload, IReferencedTypePayload
{
    public static readonly PortKey Instance = PortKey.DataOut("Instance");
    public static PortKey Arg(int index) => PortKey.Arg(index);

    public override PortKey? PrimaryDataOut => Instance;
    public override IReadOnlyList<PortDefinition> PortDefinitions
    {
        get
        {
            List<PortDefinition> definitions = [new(Instance)];
            for (int i = 0; i < ArgumentCount; i++)
                definitions.Add(new(Arg(i), true));
            return definitions;
        }
    }
    public override string Title => $"new() {TargetType}";
    public override string SettingLabel => "Target type";
    public override NodeSettingKind SettingKind => NodeSettingKind.TypeName;
    public override string SettingValue => TargetType.ToString();
    public override IEnumerable<TypeRef> ReferencedTypes => [TargetType];
    public override INodePayload WithSettingValue(string value) => this with { TargetType = new TypeRef(value) };
    public override INodePayload ReplaceTypeReference(TypeRef oldType, TypeRef newType)
        => TargetType == oldType ? this with { TargetType = newType } : this;
}

public sealed record ListLiteralPayload(TypeRef ElementType, int ItemCount = 0) : NodePayloadBase,
    IPrimaryDataOutputPayload, ICollectionPayload, IReferencedTypePayload
{
    public static readonly PortKey TypeInput = PortKey.DataIn("Type");
    public static readonly PortKey Value = PortKey.DataOut("Value");
    public static PortKey Item(int index) => PortKey.DataIn($"Item{index}");

    public override PortKey? PrimaryDataOut => Value;
    public override string Title => $"List<{ElementType}> ({ItemCount})";
    public override bool IsCollection => true;
    public override int CollectionItemCount => ItemCount;
    public override PortKey CollectionItemPort(int index) => Item(index);
    public override IReadOnlyList<PortDefinition> PortDefinitions
    {
        get
        {
            List<PortDefinition> definitions = [new(TypeInput), new(Value)];
            for (int i = 0; i < ItemCount; i++)
                definitions.Add(new(Item(i), true));
            return definitions;
        }
    }
    public override INodePayload WithCollectionItemCount(int count) => this with { ItemCount = count };
    public override IEnumerable<TypeRef> ReferencedTypes => [ElementType];
    public override INodePayload ReplaceTypeReference(TypeRef oldType, TypeRef newType)
        => ElementType == oldType ? this with { ElementType = newType } : this;
}

public sealed record InvokeMethodPayload(
    string MethodName,
    TypeRef? StaticTargetType = null,
    int ArgumentCount = 0,
    Guid? MethodId = null,
    string? MethodSymbolKey = null,
    TypeRef? ReturnType = null) : NodePayloadBase,
    IPrimaryDataOutputPayload, IExecutionContinuationPayload, IEditableSettingPayload, IReferencedTypePayload
{
    public static readonly PortKey ExecIn = PortKey.ExecIn();
    public static readonly PortKey ExecOut = PortKey.ExecOut();
    public static readonly PortKey Target = PortKey.DataIn("Target");
    public static readonly PortKey Result = PortKey.DataOut("Result");
    public static PortKey Arg(int index) => PortKey.Arg(index);

    public override PortKey? PrimaryDataOut => Result;
    public override PortKey? ContinuationExecOut => ExecOut;
    public override IReadOnlyList<PortDefinition> PortDefinitions
    {
        get
        {
            List<PortDefinition> definitions =
            [
                new(ExecIn),
                new(ExecOut),
                new(Result)
            ];
            if (StaticTargetType is null)
                definitions.Add(new(Target));
            for (int i = 0; i < ArgumentCount; i++)
                definitions.Add(new(Arg(i), true));
            return definitions;
        }
    }
    public override string Title => MethodName;
    public override string SettingLabel => "Method name";
    public override NodeSettingKind SettingKind => NodeSettingKind.Identifier;
    public override string SettingValue => MethodName;
    public override IEnumerable<TypeRef> ReferencedTypes
        => new[] { StaticTargetType, ReturnType }.OfType<TypeRef>();
    public override INodePayload WithSettingValue(string value) => this with { MethodName = value };
    public override INodePayload ReplaceTypeReference(TypeRef oldType, TypeRef newType)
        => this with
        {
            StaticTargetType = StaticTargetType == oldType ? newType : StaticTargetType,
            ReturnType = ReturnType == oldType ? newType : ReturnType
        };
}

public sealed record MemberAccessPayload(
    string MemberName,
    TypeRef? StaticTargetType = null,
    Guid? MemberId = null,
    string? MemberSymbolKey = null,
    TypeRef? MemberType = null) : NodePayloadBase,
    IPrimaryDataOutputPayload, IEditableSettingPayload, IReferencedTypePayload
{
    public static readonly PortKey Target = PortKey.DataIn("Target");
    public static readonly PortKey Value = PortKey.DataOut("Value");
    public override PortKey? PrimaryDataOut => Value;
    public override IReadOnlyList<PortDefinition> PortDefinitions
    {
        get
        {
            List<PortDefinition> definitions = [new(Value)];
            if (StaticTargetType is null)
                definitions.Add(new(Target));
            return definitions;
        }
    }
    public override string Title => MemberName;
    public override string SettingLabel => "Member name";
    public override NodeSettingKind SettingKind => NodeSettingKind.Identifier;
    public override string SettingValue => MemberName;
    public override IEnumerable<TypeRef> ReferencedTypes
        => new[] { StaticTargetType, MemberType }.OfType<TypeRef>();
    public override INodePayload WithSettingValue(string value) => this with { MemberName = value };
    public override INodePayload ReplaceTypeReference(TypeRef oldType, TypeRef newType)
        => this with
        {
            StaticTargetType = StaticTargetType == oldType ? newType : StaticTargetType,
            MemberType = MemberType == oldType ? newType : MemberType
        };
}

public sealed record SetMemberPayload(
    string MemberName,
    TypeRef? StaticTargetType = null,
    Guid? MemberId = null,
    string? MemberSymbolKey = null) : NodePayloadBase,
    IExecutionContinuationPayload, IEditableSettingPayload, IReferencedTypePayload
{
    public static readonly PortKey ExecIn = PortKey.ExecIn();
    public static readonly PortKey ExecOut = PortKey.ExecOut();
    public static readonly PortKey Target = PortKey.DataIn("Target");
    public static readonly PortKey Value = PortKey.DataIn("Value");

    public override PortKey? ContinuationExecOut => ExecOut;
    public override IReadOnlyList<PortDefinition> PortDefinitions
    {
        get
        {
            List<PortDefinition> definitions =
            [
                new(ExecIn),
                new(Value, true),
                new(ExecOut)
            ];
            if (StaticTargetType is null)
                definitions.Add(new(Target));
            return definitions;
        }
    }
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

public sealed record UnaryOperatorPayload(UnaryOperatorKind Operator) : NodePayloadBase, IPrimaryDataOutputPayload
{
    public static readonly PortKey Input = PortKey.DataIn("Input");
    public static readonly PortKey Result = PortKey.DataOut("Result");
    public override PortKey? PrimaryDataOut => Result;
    public override IReadOnlyList<PortDefinition> PortDefinitions =>
        [new(Input, true), new(Result)];
    public override string Title => Operator.ToString();
}

public sealed record TernaryPayload : NodePayloadBase, IPrimaryDataOutputPayload
{
    public static readonly PortKey Condition = PortKey.DataIn("Condition");
    public static readonly PortKey TrueValue = PortKey.DataIn("TrueValue");
    public static readonly PortKey FalseValue = PortKey.DataIn("FalseValue");
    public static readonly PortKey Result = PortKey.DataOut("Result");
    public override PortKey? PrimaryDataOut => Result;
    public override IReadOnlyList<PortDefinition> PortDefinitions =>
        [new(Condition, true), new(TrueValue, true), new(FalseValue, true), new(Result)];
    public override string Title => "Conditional";
}

public sealed record NullCoalescingPayload : NodePayloadBase, IPrimaryDataOutputPayload
{
    public static readonly PortKey Value = PortKey.DataIn("Value");
    public static readonly PortKey Fallback = PortKey.DataIn("Fallback");
    public static readonly PortKey Result = PortKey.DataOut("Result");
    public override PortKey? PrimaryDataOut => Result;
    public override IReadOnlyList<PortDefinition> PortDefinitions =>
        [new(Value, true), new(Fallback, true), new(Result)];
    public override string Title => "Null Coalescing";
}

public sealed record CastPayload(TypeRef TargetType) : NodePayloadBase,
    IPrimaryDataOutputPayload, IReferencedTypePayload
{
    public static readonly PortKey TypeInput = PortKey.DataIn("Type");
    public static readonly PortKey Value = PortKey.DataIn("Value");
    public static readonly PortKey Result = PortKey.DataOut("Result");
    public override PortKey? PrimaryDataOut => Result;
    public override IReadOnlyList<PortDefinition> PortDefinitions =>
        [new(TypeInput), new(Value, true), new(Result)];
    public override string Title => $"Cast({TargetType})";
    public override IEnumerable<TypeRef> ReferencedTypes => [TargetType];
}

public sealed record TypeReferencePayload(TypeRef Type) : NodePayloadBase,
    IPrimaryDataOutputPayload, IEditableSettingPayload, IReferencedTypePayload
{
    public static readonly PortKey Value = PortKey.DataOut("Type");
    public override PortKey? PrimaryDataOut => Value;
    public override IReadOnlyList<PortDefinition> PortDefinitions => [new(Value)];
    public override string Title => $"Type: {Type}";
    public override string SettingLabel => "Type";
    public override NodeSettingKind SettingKind => NodeSettingKind.TypeName;
    public override string SettingValue => Type.ToString();
    public override IEnumerable<TypeRef> ReferencedTypes => [Type];
    public override INodePayload WithSettingValue(string value) => this with { Type = new TypeRef(value) };
    public override INodePayload ReplaceTypeReference(TypeRef oldType, TypeRef newType)
        => Type == oldType ? this with { Type = newType } : this;
}

public sealed record IsPayload : NodePayloadBase, IPrimaryDataOutputPayload
{
    public static readonly PortKey Value = PortKey.DataIn("Value");
    public static readonly PortKey Type = PortKey.DataIn("Type");
    public static readonly PortKey Result = PortKey.DataOut("Result");
    public override PortKey? PrimaryDataOut => Result;
    public override IReadOnlyList<PortDefinition> PortDefinitions =>
        [new(Value, true), new(Type, true), new(Result)];
    public override string Title => "Is";
}

public sealed record AsPayload : NodePayloadBase, IPrimaryDataOutputPayload
{
    public static readonly PortKey Value = PortKey.DataIn("Value");
    public static readonly PortKey Type = PortKey.DataIn("Type");
    public static readonly PortKey Result = PortKey.DataOut("Result");
    public override PortKey? PrimaryDataOut => Result;
    public override IReadOnlyList<PortDefinition> PortDefinitions =>
        [new(Value, true), new(Type, true), new(Result)];
    public override string Title => "As";
}

public sealed record ArrayLiteralPayload(TypeRef ElementType, int ItemCount = 0) : NodePayloadBase,
    IPrimaryDataOutputPayload, ICollectionPayload, IReferencedTypePayload
{
    public static readonly PortKey TypeInput = PortKey.DataIn("Type");
    public static readonly PortKey Value = PortKey.DataOut("Value");
    public static PortKey Item(int index) => PortKey.DataIn($"Item{index}");
    public override PortKey? PrimaryDataOut => Value;
    public override bool IsCollection => true;
    public override int CollectionItemCount => ItemCount;
    public override IReadOnlyList<PortDefinition> PortDefinitions
    {
        get
        {
            List<PortDefinition> definitions = [new(TypeInput), new(Value)];
            for (int i = 0; i < ItemCount; i++)
                definitions.Add(new(Item(i), true));
            return definitions;
        }
    }
    public override INodePayload WithCollectionItemCount(int count) => this with { ItemCount = count };
    public override string Title => $"{ElementType}[]";
    public override IEnumerable<TypeRef> ReferencedTypes => [ElementType];
}

public sealed record ArrayAccessPayload : NodePayloadBase, IPrimaryDataOutputPayload
{
    public static readonly PortKey Array = PortKey.DataIn("Array");
    public static readonly PortKey Index = PortKey.DataIn("Index");
    public static readonly PortKey Result = PortKey.DataOut("Result");
    public override PortKey? PrimaryDataOut => Result;
    public override IReadOnlyList<PortDefinition> PortDefinitions =>
        [new(Array, true), new(Index, true), new(Result)];
    public override string Title => "Array Access";
}

public sealed record CollectionAddPayload : NodePayloadBase, IExecutionContinuationPayload
{
    public static readonly PortKey ExecIn = PortKey.ExecIn();
    public static readonly PortKey ExecOut = PortKey.ExecOut();
    public static readonly PortKey Collection = PortKey.DataIn("Collection");
    public static readonly PortKey Item = PortKey.DataIn("Item");
    public override PortKey? ContinuationExecOut => ExecOut;
    public override IReadOnlyList<PortDefinition> PortDefinitions =>
        [new(ExecIn), new(Collection, true), new(Item, true), new(ExecOut)];
    public override string Title => "Collection Add";
}

public sealed record CollectionRemovePayload : NodePayloadBase, IExecutionContinuationPayload
{
    public static readonly PortKey ExecIn = PortKey.ExecIn();
    public static readonly PortKey ExecOut = PortKey.ExecOut();
    public static readonly PortKey Collection = PortKey.DataIn("Collection");
    public static readonly PortKey Item = PortKey.DataIn("Item");
    public override PortKey? ContinuationExecOut => ExecOut;
    public override IReadOnlyList<PortDefinition> PortDefinitions =>
        [new(ExecIn), new(Collection, true), new(Item, true), new(ExecOut)];
    public override string Title => "Collection Remove";
}

public sealed record ForLoopPayload(
    string IndexVariableName,
    Guid? VariableId = null) : NodePayloadBase, IExecutionContinuationPayload,
    IEditableSettingPayload, IDeclaredVariablePayload
{
    public static readonly PortKey ExecIn = PortKey.ExecIn();
    public static readonly PortKey Initial = PortKey.DataIn("Initial");
    public static readonly PortKey Condition = PortKey.DataIn("Condition");
    public static readonly PortKey Increment = PortKey.DataIn("Increment");
    public static readonly PortKey Body = PortKey.ExecOut("Body");
    public static readonly PortKey Completed = PortKey.ExecOut("Completed");
    public override PortKey? ContinuationExecOut => Completed;
    public override IReadOnlyList<PortDefinition> PortDefinitions =>
        [new(ExecIn), new(Initial), new(Condition, true), new(Increment), new(Body), new(Completed)];
    public override string Title => "For Loop";
    public override string SettingLabel => "Index variable";
    public override NodeSettingKind SettingKind => NodeSettingKind.Identifier;
    public override string SettingValue => IndexVariableName;
    public override string? DeclaredVariableName => IndexVariableName;
    public override INodePayload WithSettingValue(string value) => this with { IndexVariableName = value };
}

public sealed record DoWhileLoopPayload : NodePayloadBase, IExecutionContinuationPayload
{
    public static readonly PortKey ExecIn = PortKey.ExecIn();
    public static readonly PortKey Condition = PortKey.DataIn("Condition");
    public static readonly PortKey Body = PortKey.ExecOut("Body");
    public static readonly PortKey Completed = PortKey.ExecOut("Completed");
    public override PortKey? ContinuationExecOut => Completed;
    public override IReadOnlyList<PortDefinition> PortDefinitions =>
        [new(ExecIn), new(Condition, true), new(Body), new(Completed)];
    public override string Title => "Do While Loop";
}

public sealed record BreakPayload : NodePayloadBase
{
    public static readonly PortKey ExecIn = PortKey.ExecIn();
    public override IReadOnlyList<PortDefinition> PortDefinitions => [new(ExecIn)];
    public override string Title => "Break";
}

public sealed record ContinuePayload : NodePayloadBase
{
    public static readonly PortKey ExecIn = PortKey.ExecIn();
    public override IReadOnlyList<PortDefinition> PortDefinitions => [new(ExecIn)];
    public override string Title => "Continue";
}

public sealed record ThrowPayload : NodePayloadBase
{
    public static readonly PortKey ExecIn = PortKey.ExecIn();
    public static readonly PortKey Exception = PortKey.DataIn("Exception");
    public override IReadOnlyList<PortDefinition> PortDefinitions =>
        [new(ExecIn), new(Exception, true)];
    public override string Title => "Throw";
}

public sealed record RawCodeFallbackPayload(string CSharpCode, bool IsStatement) : NodePayloadBase,
    IPrimaryDataOutputPayload, IExecutionContinuationPayload, IEditableSettingPayload
{
    public static readonly PortKey ExecIn = PortKey.ExecIn();
    public static readonly PortKey ExecOut = PortKey.ExecOut();
    public static readonly PortKey Result = PortKey.DataOut("Result");
    public override PortKey? PrimaryDataOut => IsStatement ? null : Result;
    public override PortKey? ContinuationExecOut => IsStatement ? ExecOut : null;
    public override IReadOnlyList<PortDefinition> PortDefinitions =>
        IsStatement
            ? [new(ExecIn), new(ExecOut)]
            : [new(Result)];
    public override string Title => "C# Code Block";
    public override string SettingLabel => "C# code";
    public override NodeSettingKind SettingKind
        => IsStatement ? NodeSettingKind.CSharpStatement : NodeSettingKind.CSharpExpression;
    public override string SettingValue => CSharpCode;
    public override INodePayload WithSettingValue(string value) => this with { CSharpCode = value };
}