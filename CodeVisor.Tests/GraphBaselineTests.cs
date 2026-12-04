using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using CodeVisor.Core.Model;
using CodeVisor.Core.Validation;
using CodeVisor.Core.CodeGen;
using CodeVisor.Core.Build;
using CodeVisor.Core.Persistence;
using CodeVisor.Core.Projects;
using CodeVisor.Core.Projection;
using CodeVisor.Core.Semantics;
using CodeVisor.Desktop.ViewModels;

namespace CodeVisor.Tests;

public class GraphBaselineTests
{
    [Fact]
    public void GeneratedPreviewUsesRoslynTokenClassification()
    {
        TypeDefinition owner = new() { Name = "Preview" };
        MethodGraph graph = MethodGraph.Create("GetText", TypeRef.String);
        GraphNode returnNode = GraphNode.Return(true);
        GraphNode literal = GraphNode.Literal(TypeRef.String, "\"hello\"");
        graph.AddNode(returnNode);
        graph.AddNode(literal);
        Assert.True(graph.TryConnect(
            graph.Entry.GetPort(EntryPayload.ExecOut).Id,
            returnNode.GetPort(ReturnPayload.ExecIn).Id,
            out _));
        Assert.True(graph.TryConnect(
            literal.GetPort(LiteralPayload.Value).Id,
            returnNode.GetPort(ReturnPayload.Value).Id,
            out _));
        owner.AddMethod(graph);

        MethodCanvasViewModel canvas = new(owner, graph, [owner]);
        GeneratedPreviewSegment[] segments = canvas.PreviewLines
            .SelectMany(line => line.Segments)
            .ToArray();

        Assert.All(
            canvas.PreviewLines,
            line => Assert.Equal(line.Text, string.Concat(line.Segments.Select(segment => segment.Text))));
        Assert.Contains(segments, segment => segment.Text == "class" && segment.Color == "#569CD6");
        Assert.Contains(
            segments,
            segment => segment.Text.Contains("Preview", StringComparison.Ordinal) &&
                       segment.Color == "#D4D4D4");
        Assert.Contains(segments, segment => segment.Text == "\"hello\"" && segment.Color == "#CE9178");

        NodeViewModel returnVm = Assert.Single(canvas.Nodes, node => node.Model.Id == returnNode.Id);
        NodeViewModel literalVm = Assert.Single(canvas.Nodes, node => node.Model.Id == literal.Id);
        Assert.Equal("return \"hello\";", returnVm.GeneratedCode);
        Assert.Equal("\"hello\"", literalVm.GeneratedCode);

        Assert.True(graph.TrySetLiteralValue(literal.Id, "updated", out _, out _));
        canvas.RunValidationPipeline();

        Assert.Equal("\"updated\"", literalVm.GeneratedCode);
    }

    [Fact]
    public void VariableRenameEditorCanCancelWithoutChangingTheSetting()
    {
        GraphNode node = GraphNode.DeclareVariable(TypeRef.Int, "count");
        NodeViewModel viewModel = new(
            node,
            new CommunityToolkit.Mvvm.Input.RelayCommand<NodeViewModel?>(_ => { }),
            (_, _) => { },
            (_, _) => false,
            _ => { },
            _ => { },
            (_, _) => { },
            _ => null,
            new Avalonia.Point(0, 0));

        Assert.False(viewModel.IsSettingEditorVisible);
        Assert.True(viewModel.IsInlineSettingLabelVisible);

        viewModel.BeginSettingEditCommand.Execute(null);
        viewModel.SettingValue = "not a valid identifier";
        Assert.True(viewModel.IsSettingEditorVisible);
        Assert.False(viewModel.IsInlineSettingLabelVisible);

        viewModel.CancelSettingEdit();

        Assert.Equal("count", viewModel.SettingValue);
        Assert.False(viewModel.IsSettingEditorVisible);
        Assert.True(viewModel.IsInlineSettingLabelVisible);
    }

    [Fact]
    public void AssemblyReferencesPersistRelativeToProjectAndSurviveSaveAs()
    {
        string tempDirectory = Path.Combine(Path.GetTempPath(), $"CodeVisor-{Guid.NewGuid():N}");
        string firstDirectory = Path.Combine(tempDirectory, "first");
        string secondDirectory = Path.Combine(tempDirectory, "second");
        string firstPath = Path.Combine(firstDirectory, "Project.cvproj");
        string secondPath = Path.Combine(secondDirectory, "Project.cvproj");
        string assemblyPath = typeof(GraphBaselineTests).Assembly.Location;
        try
        {
            Directory.CreateDirectory(firstDirectory);
            Directory.CreateDirectory(secondDirectory);
            ScriptProject project = new();
            Assert.True(project.AddAssemblyReference(assemblyPath));

            CodeVisorProjectStore.Save(project, firstPath);

            JsonObject serialized = JsonNode.Parse(File.ReadAllText(firstPath))!.AsObject();
            string storedReference = serialized["AssemblyReferences"]![0]!.GetValue<string>();
            Assert.False(Path.IsPathRooted(storedReference));

            ScriptProject loaded = CodeVisorProjectStore.Load(firstPath);
            Assert.Equal(Path.GetFullPath(assemblyPath), loaded.AssemblyReferences.Single());

            CodeVisorProjectStore.Save(loaded, secondPath);
            ScriptProject savedAs = CodeVisorProjectStore.Load(secondPath);
            Assert.Equal(Path.GetFullPath(assemblyPath), savedAs.AssemblyReferences.Single());

            ProjectViewModel projectViewModel = new(savedAs);
            Assert.Contains(typeof(GraphBaselineTests).FullName!, projectViewModel.ValueTypeNames);
            Assert.Contains(typeof(GraphBaselineTests).FullName!, projectViewModel.TypeReferenceNames);

            serialized["AssemblyReferences"]![0] = "missing.dll";
            File.WriteAllText(secondPath, serialized.ToJsonString());
            ProjectFileException exception = Assert.Throws<ProjectFileException>(
                () => CodeVisorProjectStore.Load(secondPath));
            Assert.Contains("does not exist", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
                Directory.Delete(tempDirectory, recursive: true);
        }
    }

    [Fact]
    public void GenericTypeArgumentsPersistInDeclarationsAndNodePayloads()
    {
        TypeRef dictionaryType = ClrTypeResolver.BindIdentity(new TypeRef(
            "System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<int>>"));
        Assert.Collection(
            dictionaryType.GenericArguments,
            argument => Assert.Equal("string", argument.Name),
            argument => Assert.Single(argument.GenericArguments));

        ScriptProject project = new();
        TypeDefinition owner = new() { Name = "GenericTypes" };
        MemberDefinition member = owner.AddMember(MemberKind.Field, "Items");
        member.Type = dictionaryType;
        MemberDefinition nullableMember = owner.AddMember(MemberKind.Field, "OptionalName");
        nullableMember.Type = ClrTypeResolver.BindIdentity(new TypeRef("string?"));
        MethodGraph method = MethodGraph.Create("GetItems", dictionaryType);
        method.AddParameter(new ParameterDefinition
        {
            Type = dictionaryType,
            Name = "items"
        });
        GraphNode variable = GraphNode.DeclareVariable(dictionaryType, "copy");
        GraphNode construction = GraphNode.ConstructObject(dictionaryType);
        GraphNode typeReference = GraphNode.TypeReference(dictionaryType);
        method.AddNode(variable);
        method.AddNode(construction);
        method.AddNode(typeReference);
        owner.AddMethod(method);
        project.AddType(owner);

        string tempPath = Path.Combine(
            Path.GetTempPath(),
            $"CodeVisor-{Guid.NewGuid():N}.cvproj");
        try
        {
            CodeVisorProjectStore.Save(project, tempPath);

            TypeDefinition loadedOwner = CodeVisorProjectStore.Load(tempPath).Types.Single();
            MethodGraph loadedMethod = loadedOwner.Methods.Single();
            Assert.Equal(dictionaryType, loadedOwner.Members.Single(member => member.Name == "Items").Type);
            Assert.Equal(nullableMember.Type, loadedOwner.Members.Single(member => member.Name == "OptionalName").Type);
            Assert.Equal(dictionaryType, loadedMethod.ReturnType);
            Assert.Equal(dictionaryType, loadedMethod.Parameters.Single().Type);
            Assert.Equal(
                dictionaryType,
                Assert.IsType<DeclareVariablePayload>(loadedMethod.Nodes
                    .Single(node => node.Id == variable.Id).Payload).Type);
            Assert.Equal(
                dictionaryType,
                Assert.IsType<ConstructObjectPayload>(loadedMethod.Nodes
                    .Single(node => node.Id == construction.Id).Payload).TargetType);
            Assert.Equal(
                dictionaryType,
                Assert.IsType<TypeReferencePayload>(loadedMethod.Nodes
                    .Single(node => node.Id == typeReference.Id).Payload).Type);

            string generated = loadedOwner.Generate().SourceCode;
            Assert.Contains("#nullable enable", generated, StringComparison.Ordinal);
            Assert.Contains("string? OptionalName;", generated, StringComparison.Ordinal);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    [Fact]
    public void ClrTypeReferencesDistinguishNullableReferencesAndValues()
    {
        TypeRef nonNullableString = ClrTypeResolver.BindIdentity(new TypeRef("string"));
        TypeRef nullableString = ClrTypeResolver.BindIdentity(new TypeRef("string?"));
        TypeRef nullableInt = ClrTypeResolver.BindIdentity(new TypeRef("int?"));
        TypeRef nullableArgument = ClrTypeResolver.BindIdentity(
            new TypeRef("System.Collections.Generic.List<string?>"));

        Assert.Equal(TypeNullability.NonNullable, nonNullableString.Nullability);
        Assert.Equal(TypeNullability.NullableReference, nullableString.Nullability);
        Assert.Equal(TypeNullability.NullableValue, nullableInt.Nullability);
        Assert.Equal("string?", nullableString.ToString());
        Assert.Equal("int?", nullableInt.ToString());
        Assert.Equal(nonNullableString.ClrTypeIdentity, nullableString.ClrTypeIdentity);
        Assert.NotEqual(ClrTypeResolver.Resolve("int").Identity, nullableInt.ClrTypeIdentity);
        Assert.Equal(
            TypeNullability.NullableReference,
            Assert.Single(nullableArgument.GenericArguments).Nullability);

        TypeDefinition projectType = new() { Name = "ReferenceType" };
        TypeRef nullableProjectType = new ProjectTypeResolver([projectType])
            .BindIdentity(new TypeRef("ReferenceType?"), projectType.Namespace);
        Assert.Equal(TypeNullability.NullableReference, nullableProjectType.Nullability);
        Assert.Equal("ReferenceType?", nullableProjectType.ToString());
    }

    [Fact]
    public void TypeKindsPersistGenerateAndBuildInterfacesStructsAndEnums()
    {
        ScriptProject project = new();
        TypeDefinition contract = new()
        {
            Name = "IResettable",
            Namespace = "Declarations",
            DeclarationKind = TypeDeclarationKind.Interface
        };
        contract.AddMethod(MethodGraph.Create("Reset", TypeRef.Void));

        TypeDefinition implementation = new()
        {
            Name = "Resettable",
            Namespace = "Declarations"
        };
        implementation.ReplaceInterfaces([new TypeRef("IResettable")]);
        implementation.AddMethod(MethodGraph.Create("Reset", TypeRef.Void));

        TypeDefinition valueType = new()
        {
            Name = "ResettableValue",
            Namespace = "Declarations",
            DeclarationKind = TypeDeclarationKind.Struct
        };
        valueType.ReplaceInterfaces([new TypeRef("IResettable")]);
        valueType.AddMethod(MethodGraph.Create("Reset", TypeRef.Void));

        TypeDefinition enumType = new()
        {
            Name = "ColorCode",
            Namespace = "Declarations",
            DeclarationKind = TypeDeclarationKind.Enum
        };
        EnumValueDefinition red = enumType.AddEnumValue("Red");
        enumType.AddEnumValue("Blue");
        project.AddType(contract);
        project.AddType(implementation);
        project.AddType(valueType);
        project.AddType(enumType);

        string projectPath = Path.Combine(
            Path.GetTempPath(),
            $"CodeVisor-{Guid.NewGuid():N}.cvproj");
        string assemblyPath = Path.ChangeExtension(projectPath, ".dll");
        try
        {
            CodeVisorProjectStore.Save(project, projectPath);
            ScriptProject loadedProject = CodeVisorProjectStore.Load(projectPath);

            TypeDefinition loadedContract = loadedProject.Types.Single(type => type.Name == "IResettable");
            TypeDefinition loadedImplementation = loadedProject.Types.Single(type => type.Name == "Resettable");
            TypeDefinition loadedValueType = loadedProject.Types.Single(type => type.Name == "ResettableValue");
            TypeDefinition loadedEnum = loadedProject.Types.Single(type => type.Name == "ColorCode");
            Assert.Equal(TypeDeclarationKind.Interface, loadedContract.DeclarationKind);
            Assert.Equal(TypeDeclarationKind.Struct, loadedValueType.DeclarationKind);
            Assert.Equal(TypeDeclarationKind.Enum, loadedEnum.DeclarationKind);
            Assert.Equal(loadedContract.Id, Assert.Single(loadedImplementation.Interfaces).ProjectTypeId);
            Assert.Equal(loadedContract.Id, Assert.Single(loadedValueType.Interfaces).ProjectTypeId);
            Assert.Equal(red.Id, loadedEnum.EnumValues[0].Id);

            string generated = loadedProject.Generate().SourceCode;
            Assert.Contains("public interface IResettable", generated, StringComparison.Ordinal);
            Assert.Contains("public struct ResettableValue : IResettable", generated, StringComparison.Ordinal);
            Assert.Contains("public class Resettable : IResettable", generated, StringComparison.Ordinal);
            Assert.Contains("public enum ColorCode", generated, StringComparison.Ordinal);
            Assert.Contains("Red,", generated, StringComparison.Ordinal);
            Assert.DoesNotContain(
                RoslynSemanticValidator.Validate([(generated, [])]),
                diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

            string legacyProjectPath = Path.ChangeExtension(projectPath, ".legacy.cvproj");
            JsonObject legacyJson = JsonNode.Parse(File.ReadAllText(projectPath))!.AsObject();
            legacyJson["SchemaVersion"] = 6;
            JsonObject legacyClass = legacyJson["Types"]!.AsArray()
                .Select(node => node!.AsObject())
                .Single(type => type["Name"]!.GetValue<string>() == "Resettable");
            legacyClass.Remove("DeclarationKind");
            legacyClass.Remove("Interfaces");
            legacyClass.Remove("EnumValues");
            File.WriteAllText(legacyProjectPath, legacyJson.ToJsonString());
            try
            {
                ScriptProject legacyLoaded = CodeVisorProjectStore.Load(legacyProjectPath);
                Assert.Equal(
                    TypeDeclarationKind.Class,
                    legacyLoaded.Types.Single(type => type.Name == "Resettable").DeclarationKind);
            }
            finally
            {
                if (File.Exists(legacyProjectPath))
                    File.Delete(legacyProjectPath);
            }

            BuildResult build = BuildExportService.BuildDll(loadedProject, assemblyPath);
            Assert.True(build.Success, string.Join(Environment.NewLine, build.Diagnostics));
            Assert.True(File.Exists(assemblyPath));
        }
        finally
        {
            if (File.Exists(projectPath))
                File.Delete(projectPath);
            if (File.Exists(assemblyPath))
                File.Delete(assemblyPath);
        }
    }

    [Fact]
    public void TypeDefinitionsRejectMembersThatConflictWithTheirKind()
    {
        TypeDefinition interfaceType = new()
        {
            DeclarationKind = TypeDeclarationKind.Interface
        };
        TypeDefinition enumType = new()
        {
            DeclarationKind = TypeDeclarationKind.Enum
        };

        Assert.Throws<InvalidOperationException>(
            () => interfaceType.AddMember(MemberKind.Field, "field"));
        Assert.Throws<InvalidOperationException>(
            () => enumType.AddMember(MemberKind.AutoProperty, "property"));
        Assert.Throws<InvalidOperationException>(
            () => enumType.AddMethod(MethodGraph.Create("Execute", TypeRef.Void)));
        Assert.Throws<InvalidOperationException>(
            () => enumType.ReplaceInterfaces([new TypeRef("IDisposable")]));
    }

    [Fact]
    public void TypeEditorCanConvertAnEmptyClassIntoAnEnum()
    {
        ProjectViewModel viewModel = new(new ScriptProject());
        TypeDefinition type = Assert.IsType<TypeDefinition>(viewModel.SelectedType);
        viewModel.SelectedTypeName = "Status";
        viewModel.SelectedTypeDeclarationKind = TypeDeclarationKind.Enum;
        viewModel.DeleteMethodCommand.Execute(null);

        viewModel.SaveTypeCommand.Execute(null);
        Assert.Equal(TypeDeclarationKind.Enum, type.DeclarationKind);
        Assert.Empty(type.Methods);

        viewModel.AddEnumValueCommand.Execute(null);
        viewModel.SelectedEnumValueName = "Ready";
        viewModel.SaveEnumValueCommand.Execute(null);
        Assert.Equal("Ready", Assert.Single(type.EnumValues).Name);
    }

    [Fact]
    public void TypeReferenceInputsDriveVariableCollectionAndCastTypes()
    {
        TypeDefinition owner = new() { Name = "TypeInputs" };
        MethodGraph method = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode typeReference = GraphNode.TypeReference(TypeRef.String);
        GraphNode declaration = GraphNode.DeclareVariable(TypeRef.Int, "text");
        GraphNode list = GraphNode.ListLiteral(TypeRef.Int);
        GraphNode array = GraphNode.ArrayLiteral(TypeRef.Int);
        GraphNode cast = GraphNode.Cast(TypeRef.Int);
        foreach (GraphNode node in new[] { typeReference, declaration, list, array, cast })
            method.AddNode(node);

        Assert.True(method.TryConnect(
            typeReference.GetPort(TypeReferencePayload.Value).Id,
            declaration.GetPort(DeclareVariablePayload.TypeInput).Id,
            out _));
        Assert.True(method.TryConnect(
            typeReference.GetPort(TypeReferencePayload.Value).Id,
            list.GetPort(ListLiteralPayload.TypeInput).Id,
            out _));
        Assert.True(method.TryConnect(
            typeReference.GetPort(TypeReferencePayload.Value).Id,
            array.GetPort(ArrayLiteralPayload.TypeInput).Id,
            out _));
        Assert.True(method.TryConnect(
            typeReference.GetPort(TypeReferencePayload.Value).Id,
            cast.GetPort(CastPayload.TypeInput).Id,
            out _));
        owner.AddMethod(method);

        StringBuilder generated = new();
        EmitContext emitContext = new(generated, method, []);
        emitContext.EmitStatement(declaration);

        Assert.Contains("string text;", generated.ToString(), StringComparison.Ordinal);
        Assert.Equal("new List<string> {  }", emitContext.EmitExpression(list));
        Assert.Equal("new string[] {  }", emitContext.EmitExpression(array));
        Assert.Equal("(string)default", emitContext.EmitExpression(cast));

        MethodCanvasViewModel canvas = new(owner, method, [owner]);
        NodeViewModel listViewModel = Assert.Single(canvas.Nodes, node => node.Model.Id == list.Id);
        NodeViewModel arrayViewModel = Assert.Single(canvas.Nodes, node => node.Model.Id == array.Id);
        NodeViewModel castViewModel = Assert.Single(canvas.Nodes, node => node.Model.Id == cast.Id);
        NodeViewModel declarationViewModel = Assert.Single(
            canvas.Nodes,
            node => node.Model.Id == declaration.Id);
        Assert.Equal("List<string>", Assert.Single(listViewModel.Outputs).ResolvedType?.ToString());
        Assert.Equal("string[]", Assert.Single(arrayViewModel.Outputs).ResolvedType?.ToString());
        Assert.Equal("string", Assert.Single(castViewModel.Outputs).ResolvedType?.ToString());
        Assert.Equal("Declare string text", declarationViewModel.Title);
    }

    [Fact]
    public void RuntimeMethodSignaturesPreserveGenericReturnArguments()
    {
        TypeDefinition owner = new() { Name = "GenericMethods" };
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode construct = GraphNode.ConstructObject(ClrTypeResolver.BindIdentity(
            new TypeRef("System.Collections.Generic.List<int>")));
        GraphNode invoke = GraphNode.InvokeMethod("Missing");
        graph.AddNode(construct);
        graph.AddNode(invoke);
        Assert.True(graph.TryConnect(
            construct.GetPort(ConstructObjectPayload.Instance).Id,
            invoke.GetPort(InvokeMethodPayload.Target).Id,
            out _));
        owner.AddMethod(graph);
        MethodCanvasViewModel canvas = new(owner, graph, [owner]);
        NodeViewModel invokeVm = Assert.Single(canvas.Nodes, node => node.Model.Id == invoke.Id);
        NodeSymbolOption method = Assert.Single(
            invokeVm.SymbolOptions,
            option => option.Name == "AsReadOnly");

        invokeVm.SelectedSymbol = method;

        InvokeMethodPayload selected = Assert.IsType<InvokeMethodPayload>(invoke.Payload);
        TypeRef returnType = Assert.IsType<TypeRef>(selected.ReturnType);
        TypeRef returnArgument = Assert.Single(returnType.GenericArguments);
        Assert.Equal("int", returnArgument.Name);
        Assert.NotNull(returnArgument.ClrTypeIdentity);
    }

    [Fact]
    public async Task ShadowSaveResolvesAssemblyReferencesAgainstOriginalProjectPath()
    {
        string tempDirectory = Path.Combine(Path.GetTempPath(), $"CodeVisor-{Guid.NewGuid():N}");
        string projectPath = Path.Combine(tempDirectory, "Project", "Project.cvproj");
        ProjectShadowSaveService shadowSaves = new(
            Path.Combine(tempDirectory, "Recovery"),
            quietPeriod: TimeSpan.FromMilliseconds(20),
            maximumWait: TimeSpan.FromMilliseconds(100));
        ScriptProject project = new();
        project.AddAssemblyReference(typeof(GraphBaselineTests).Assembly.Location);
        try
        {
            shadowSaves.Schedule(project, projectPath);
            await shadowSaves.FlushAsync();

            ScriptProject recovered = CodeVisorProjectStore.Load(
                shadowSaves.GetSnapshotPath(project.Id));
            Assert.Equal(
                Path.GetFullPath(typeof(GraphBaselineTests).Assembly.Location),
                recovered.AssemblyReferences.Single());
        }
        finally
        {
            await shadowSaves.DisposeAsync();
            if (Directory.Exists(tempDirectory))
                Directory.Delete(tempDirectory, recursive: true);
        }
    }

    [Fact]
    public void ReorderingMembersMethodsAndParametersUpdatesSourceAndPersists()
    {
        string path = Path.Combine(Path.GetTempPath(), $"CodeVisor-{Guid.NewGuid():N}.cvproj");
        try
        {
            TypeDefinition type = new() { Name = "OrderedType" };
            MemberDefinition firstMember = type.AddMember(MemberKind.Field, "FirstMember");
            type.AddMember(MemberKind.AutoProperty, "SecondProperty");

            MethodGraph firstMethod = MethodGraph.Create("FirstMethod", TypeRef.Void);
            ParameterDefinition firstParameter = new() { Name = "firstArgument" };
            ParameterDefinition secondParameter = new() { Name = "secondArgument" };
            firstMethod.AddParameter(firstParameter);
            firstMethod.AddParameter(secondParameter);
            type.AddMethod(firstMethod);
            type.AddMethod(MethodGraph.Create("SecondMethod", TypeRef.Void));

            ScriptProject project = new();
            project.AddType(type);
            ProjectViewModel viewModel = new(project);

            viewModel.SelectedMember = firstMember;
            Assert.False(viewModel.MoveMemberUpCommand.CanExecute(null));
            Assert.True(viewModel.MoveMemberDownCommand.CanExecute(null));
            viewModel.MoveMemberDownCommand.Execute(null);
            Assert.True(viewModel.MoveMemberUpCommand.CanExecute(null));
            Assert.False(viewModel.MoveMemberDownCommand.CanExecute(null));

            viewModel.SelectedMethod = firstMethod;
            viewModel.SelectedParameter = firstParameter;
            viewModel.MoveParameterDownCommand.Execute(null);
            Assert.True(viewModel.MoveParameterUpCommand.CanExecute(null));
            Assert.False(viewModel.MoveParameterDownCommand.CanExecute(null));
            viewModel.MoveMethodDownCommand.Execute(null);
            Assert.True(viewModel.MoveMethodUpCommand.CanExecute(null));
            Assert.False(viewModel.MoveMethodDownCommand.CanExecute(null));

            Assert.Equal(
                ["SecondProperty", "FirstMember"],
                type.Members.Select(member => member.Name));
            Assert.Equal(
                ["SecondMethod", "FirstMethod"],
                type.Methods.Select(method => method.Name));
            Assert.Equal(
                ["secondArgument", "firstArgument"],
                firstMethod.Parameters.Select(parameter => parameter.Name));

            string generated = type.Generate().SourceCode;
            Assert.True(generated.IndexOf("SecondProperty", StringComparison.Ordinal) <
                        generated.IndexOf("FirstMember", StringComparison.Ordinal));
            Assert.True(generated.IndexOf("void SecondMethod(", StringComparison.Ordinal) <
                        generated.IndexOf("void FirstMethod(", StringComparison.Ordinal));
            Assert.Contains(
                "void FirstMethod(int secondArgument, int firstArgument)",
                generated,
                StringComparison.Ordinal);

            CodeVisorProjectStore.Save(project, path);
            TypeDefinition reloaded = CodeVisorProjectStore.Load(path).Types.Single();
            Assert.Equal(
                ["SecondProperty", "FirstMember"],
                reloaded.Members.Select(member => member.Name));
            Assert.Equal(
                ["SecondMethod", "FirstMethod"],
                reloaded.Methods.Select(method => method.Name));
            Assert.Equal(
                ["secondArgument", "firstArgument"],
                reloaded.Methods.Single(method => method.Name == "FirstMethod")
                    .Parameters.Select(parameter => parameter.Name));
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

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
            GraphNode.NullLiteral(),
            GraphNode.Literal(TypeRef.Int, "0"),
            GraphNode.ListLiteral(TypeRef.Int),
            GraphNode.BinaryOperator(BinaryOperatorKind.Add),
            GraphNode.ConstructObject(TypeRef.String, 1),
            GraphNode.InvokeMethod("Run", argCount: 2),
            GraphNode.MemberAccess("Value"),
            GraphNode.SetMember("Value"),
            GraphNode.TypeReference(TypeRef.String),
            GraphNode.Is(),
            GraphNode.As(),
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
            diagnostic.PortId == returnNode.GetPort(ReturnPayload.Value).Id &&
            diagnostic.Category == GraphDiagnosticCategory.Structural &&
            diagnostic.Impact == GraphDiagnosticImpact.NonBlocking);
    }

    [Fact]
    public void PreviewRemainsAvailableForNonBlockingStructuralErrors()
    {
        TypeDefinition owner = new() { Name = "Preview" };
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Int);
        GraphNode returnNode = GraphNode.Return(true);
        graph.AddNode(returnNode);
        Assert.True(graph.TryConnect(
            graph.Entry.GetPort(EntryPayload.ExecOut).Id,
            returnNode.GetPort(ReturnPayload.ExecIn).Id,
            out _));
        owner.AddMethod(graph);

        MethodCanvasViewModel canvas = new(owner, graph, [owner]);

        Assert.Contains(canvas.Diagnostics, diagnostic =>
            diagnostic.Code == "GRAPH001" &&
            diagnostic.Impact == GraphDiagnosticImpact.NonBlocking);
        Assert.Contains("return default;", canvas.GeneratedCSharpPreview, StringComparison.Ordinal);
    }

    [Fact]
    public void CyclesAreMarkedAsBlockingCodeGeneration()
    {
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode first = GraphNode.BinaryOperator(BinaryOperatorKind.Add);
        GraphNode second = GraphNode.BinaryOperator(BinaryOperatorKind.Add);
        graph.AddNode(first);
        graph.AddNode(second);
        List<GraphEdge> edges = (List<GraphEdge>)typeof(MethodGraph)
            .GetField("_edges", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(graph)!;
        edges.Add(new GraphEdge
        {
            SourcePortId = first.GetPort(BinaryOperatorPayload.Result).Id,
            TargetPortId = second.GetPort(BinaryOperatorPayload.A).Id
        });
        edges.Add(new GraphEdge
        {
            SourcePortId = second.GetPort(BinaryOperatorPayload.Result).Id,
            TargetPortId = first.GetPort(BinaryOperatorPayload.A).Id
        });

        GraphDiagnostic[] cycles = new AcyclicGraphRule().Validate(graph).ToArray();

        Assert.Equal(2, cycles.Length);
        Assert.All(cycles, cycle =>
        {
            Assert.Equal(GraphDiagnosticCategory.Structural, cycle.Category);
            Assert.Equal(GraphDiagnosticImpact.BlocksCodeGeneration, cycle.Impact);
        });
    }

    [Fact]
    public void RoslynDiagnosticsHaveCompilationCategory()
    {
        List<GraphDiagnostic> diagnostics = RoslynSemanticValidator.Validate(
            [("public class Broken { public void Run() { Missing(); } }", [])]);

        Assert.Contains(diagnostics, diagnostic =>
            diagnostic.Code == "CS0103" &&
            diagnostic.Category == GraphDiagnosticCategory.Compilation &&
            diagnostic.Impact == GraphDiagnosticImpact.NonBlocking);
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
    public void PortKeyMatchingRequiresTheSameCategory()
    {
        NodePort dataPort = NodePort.FromKey(PortKey.DataIn("Value"));

        Assert.True(dataPort.Matches(PortKey.DataIn("Value")));
        Assert.False(dataPort.Matches(
            new PortKey("Value", PortDirection.Input, PortCategory.Execution)));
    }

    [Fact]
    public void InvalidConnectionIdsFailWithoutThrowing()
    {
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);

        Assert.False(graph.TryConnect(Guid.NewGuid(), Guid.NewGuid(), out _));
    }

    [Fact]
    public void TryConnectReportsCategoryAndCycleFailures()
    {
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode first = GraphNode.WhileLoop();
        GraphNode second = GraphNode.WhileLoop();
        graph.AddNode(first);
        graph.AddNode(second);

        Assert.False(graph.TryConnect(
            graph.Entry.GetPort(EntryPayload.ExecOut).Id,
            second.GetPort(WhileLoopPayload.Condition).Id,
            out _,
            out ConnectionFailureReason categoryFailure));
        Assert.Equal(ConnectionFailureReason.CategoryMismatch, categoryFailure);

        Assert.True(graph.TryConnect(
            first.GetPort(WhileLoopPayload.Completed).Id,
            second.GetPort(WhileLoopPayload.ExecIn).Id,
            out _,
            out ConnectionFailureReason successfulConnection));
        Assert.Equal(ConnectionFailureReason.None, successfulConnection);

        Assert.False(graph.TryConnect(
            second.GetPort(WhileLoopPayload.Completed).Id,
            first.GetPort(WhileLoopPayload.ExecIn).Id,
            out _,
            out ConnectionFailureReason cycleFailure));
        Assert.Equal(ConnectionFailureReason.WouldCreateCycle, cycleFailure);
    }

    [Fact]
    public void FailedCanvasConnectionDoesNotRefreshGraphCollections()
    {
        TypeDefinition owner = new() { Name = "ConnectionTest" };
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Int);
        GraphNode returnNode = GraphNode.Return(true);
        graph.AddNode(returnNode);
        owner.AddMethod(graph);
        MethodCanvasViewModel canvas = new(owner, graph, [owner]);

        int nodeCollectionChanges = 0;
        int diagnosticCollectionChanges = 0;
        int modelChanges = 0;
        canvas.Nodes.CollectionChanged += (_, _) => nodeCollectionChanges++;
        canvas.Diagnostics.CollectionChanged += (_, _) => diagnosticCollectionChanges++;
        canvas.ModelChanged += () => modelChanges++;

        NodeViewModel entry = Assert.Single(
            canvas.Nodes,
            node => node.Model.Payload is EntryPayload);
        NodeViewModel result = Assert.Single(
            canvas.Nodes,
            node => node.Model.Payload is ReturnPayload);
        canvas.ConnectPortsCommand.Execute((
            entry.Outputs.Single(port => port.Name == EntryPayload.ExecOut.Name),
            result.Inputs.Single(port => port.Name == ReturnPayload.Value.Name)));

        Assert.Equal("Connect ports of the same kind: data or execution.", canvas.StatusMessage);
        Assert.Equal(0, nodeCollectionChanges);
        Assert.Equal(0, diagnosticCollectionChanges);
        Assert.Equal(0, modelChanges);
    }

    [Fact]
    public void ConnectingAndDisconnectingPortsPreservesNodeViewModels()
    {
        TypeDefinition owner = new() { Name = "ConnectionTest" };
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode returnNode = GraphNode.Return(false);
        graph.AddNode(returnNode);
        owner.AddMethod(graph);
        MethodCanvasViewModel canvas = new(owner, graph, [owner]);
        NodeViewModel entry = Assert.Single(
            canvas.Nodes,
            node => node.Model.Payload is EntryPayload);
        NodeViewModel result = Assert.Single(
            canvas.Nodes,
            node => node.Model.Payload is ReturnPayload);

        canvas.ConnectPortsCommand.Execute((
            entry.Outputs.Single(port => port.Name == EntryPayload.ExecOut.Name),
            result.Inputs.Single(port => port.Name == ReturnPayload.ExecIn.Name)));

        Assert.Same(entry, Assert.Single(canvas.Nodes, node => node.Model.Payload is EntryPayload));
        Assert.Same(result, Assert.Single(canvas.Nodes, node => node.Model.Payload is ReturnPayload));
        EdgeViewModel edge = Assert.Single(canvas.Edges);
        canvas.DeleteConnectionCommand.Execute(edge);

        Assert.Same(entry, Assert.Single(canvas.Nodes, node => node.Model.Payload is EntryPayload));
        Assert.Same(result, Assert.Single(canvas.Nodes, node => node.Model.Payload is ReturnPayload));
        Assert.Empty(canvas.Edges);
    }

    [Fact]
    public void DeletingNodePreservesRemainingViewModelsAndDetachesDeletedNode()
    {
        TypeDefinition owner = new() { Name = "DeleteNodeTest" };
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode returnNode = GraphNode.Return(false);
        graph.AddNode(returnNode);
        owner.AddMethod(graph);
        MethodCanvasViewModel canvas = new(owner, graph, [owner]);
        NodeViewModel entry = Assert.Single(
            canvas.Nodes,
            node => node.Model.Payload is EntryPayload);
        NodeViewModel deleted = Assert.Single(
            canvas.Nodes,
            node => node.Model.Payload is ReturnPayload);
        canvas.ConnectPortsCommand.Execute((
            entry.Outputs.Single(port => port.Name == EntryPayload.ExecOut.Name),
            deleted.Inputs.Single(port => port.Name == ReturnPayload.ExecIn.Name)));

        canvas.DeleteNodeCommand.Execute(deleted);
        int workspaceChanges = 0;
        canvas.WorkspaceChanged += () => workspaceChanges++;
        deleted.Location = new Avalonia.Point(80, 90);

        Assert.Same(entry, Assert.Single(canvas.Nodes));
        Assert.DoesNotContain(canvas.Nodes, node => node.Model.Id == deleted.Model.Id);
        Assert.Empty(canvas.Edges);
        Assert.Equal(0, workspaceChanges);
    }

    [Fact]
    public void ArrangeNodesUpdatesPositionsWithoutRebuildingOrRevalidating()
    {
        TypeDefinition owner = new() { Name = "ArrangeNodesTest" };
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode returnNode = GraphNode.Return(false);
        graph.AddNode(returnNode);
        owner.AddMethod(graph);
        MethodCanvasViewModel canvas = new(owner, graph, [owner]);
        NodeViewModel entry = Assert.Single(
            canvas.Nodes,
            node => node.Model.Payload is EntryPayload);
        NodeViewModel result = Assert.Single(
            canvas.Nodes,
            node => node.Model.Payload is ReturnPayload);
        entry.Location = new Avalonia.Point(900, 900);
        result.Location = new Avalonia.Point(950, 950);

        int nodeCollectionChanges = 0;
        int diagnosticCollectionChanges = 0;
        int previewCollectionChanges = 0;
        int workspaceChanges = 0;
        canvas.Nodes.CollectionChanged += (_, _) => nodeCollectionChanges++;
        canvas.Diagnostics.CollectionChanged += (_, _) => diagnosticCollectionChanges++;
        canvas.PreviewLines.CollectionChanged += (_, _) => previewCollectionChanges++;
        canvas.WorkspaceChanged += () => workspaceChanges++;

        canvas.ArrangeNodesCommand.Execute(null);

        IReadOnlyDictionary<Guid, (float X, float Y)> layout = graph.CalculateSpineLayout();
        Assert.Same(entry, Assert.Single(canvas.Nodes, node => node.Model.Payload is EntryPayload));
        Assert.Same(result, Assert.Single(canvas.Nodes, node => node.Model.Payload is ReturnPayload));
        Assert.Equal(new Avalonia.Point(layout[entry.Model.Id].X, layout[entry.Model.Id].Y), entry.Location);
        Assert.Equal(new Avalonia.Point(layout[result.Model.Id].X, layout[result.Model.Id].Y), result.Location);
        Assert.Equal(0, nodeCollectionChanges);
        Assert.Equal(0, diagnosticCollectionChanges);
        Assert.Equal(0, previewCollectionChanges);
        Assert.Equal(1, workspaceChanges);
    }

    [Fact]
    public void AddingNodePreservesExistingNodeAndEdgeViewModels()
    {
        TypeDefinition owner = new() { Name = "AddNodeTest" };
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode returnNode = GraphNode.Return(false);
        graph.AddNode(returnNode);
        Assert.True(graph.TryConnect(
            graph.Entry.GetPort(EntryPayload.ExecOut).Id,
            returnNode.GetPort(ReturnPayload.ExecIn).Id,
            out _));
        owner.AddMethod(graph);
        MethodCanvasViewModel canvas = new(owner, graph, [owner]);
        NodeViewModel entry = Assert.Single(
            canvas.Nodes,
            node => node.Model.Payload is EntryPayload);
        NodeViewModel result = Assert.Single(
            canvas.Nodes,
            node => node.Model.Payload is ReturnPayload);
        EdgeViewModel edge = Assert.Single(canvas.Edges);
        canvas.SetNodeCreationLocation(new Avalonia.Point(500, 400));

        GraphNode literal = GraphNode.Literal(TypeRef.Int, "1");
        canvas.AddNode(literal);

        Assert.Same(entry, Assert.Single(canvas.Nodes, node => node.Model.Payload is EntryPayload));
        Assert.Same(result, Assert.Single(canvas.Nodes, node => node.Model.Payload is ReturnPayload));
        Assert.Same(edge, Assert.Single(canvas.Edges));
        NodeViewModel added = Assert.Single(
            canvas.Nodes,
            node => node.Model.Id == literal.Id);
        Assert.Equal(new Avalonia.Point(500, 400), added.Location);
    }

    [Fact]
    public void ChangingCollectionItemCountReplacesOnlyTheDynamicPortNode()
    {
        TypeDefinition owner = new() { Name = "CollectionNodeTest" };
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode list = GraphNode.Create(new ListLiteralPayload(TypeRef.Int, 1));
        GraphNode literal = GraphNode.Literal(TypeRef.Int, "1");
        graph.AddNode(list);
        graph.AddNode(literal);
        Assert.True(graph.TryConnect(
            literal.GetPort(LiteralPayload.Value).Id,
            list.GetPort(ListLiteralPayload.Item(0)).Id,
            out _));
        owner.AddMethod(graph);
        MethodCanvasViewModel canvas = new(owner, graph, [owner]);
        NodeViewModel originalList = Assert.Single(
            canvas.Nodes,
            node => node.Model.Id == list.Id);
        NodeViewModel literalViewModel = Assert.Single(
            canvas.Nodes,
            node => node.Model.Id == literal.Id);

        originalList.AddCollectionItemCommand.Execute(null);

        NodeViewModel updatedList = Assert.Single(
            canvas.Nodes,
            node => node.Model.Id == list.Id);
        Assert.NotSame(originalList, updatedList);
        Assert.Same(literalViewModel, Assert.Single(
            canvas.Nodes,
            node => node.Model.Id == literal.Id));
        Assert.Contains(updatedList.Inputs, port => port.Name == ListLiteralPayload.Item(1).Name);
        EdgeViewModel edge = Assert.Single(canvas.Edges);
        Assert.Same(literalViewModel.Outputs.Single(), edge.Source);
        Assert.Same(updatedList.Inputs.Single(port => port.Name == ListLiteralPayload.Item(0).Name), edge.Target);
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
    public void InvokeMethodSignatureChangeUpdatesArgumentPorts()
    {
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode invoke = GraphNode.InvokeMethod("DealDamage", argCount: 2);
        GraphNode arg0 = GraphNode.Literal(TypeRef.Int, "10");
        GraphNode arg1 = GraphNode.Literal(TypeRef.Int, "20");
        graph.AddNode(invoke);
        graph.AddNode(arg0);
        graph.AddNode(arg1);

        NodePort arg0Port = invoke.GetPort(InvokeMethodPayload.Arg(0));
        Guid arg0PortId = arg0Port.Id;
        NodePort arg1Port = invoke.GetPort(InvokeMethodPayload.Arg(1));
        Guid arg1PortId = arg1Port.Id;

        Assert.True(graph.TryConnect(
            arg0.GetPort(LiteralPayload.Value).Id,
            arg0Port.Id,
            out _));
        Assert.True(graph.TryConnect(
            arg1.GetPort(LiteralPayload.Value).Id,
            arg1Port.Id,
            out _));

        Assert.True(graph.TrySetInvokeMethodSignature(
            invoke.Id,
            "TakeDamage",
            argumentCount: 1,
            out string name,
            out string error));
        Assert.Empty(error);
        Assert.Equal("TakeDamage", name);

        InvokeMethodPayload payload =
            Assert.IsType<InvokeMethodPayload>(invoke.Payload);
        Assert.Equal(1, payload.ArgumentCount);
        Assert.Equal(arg0PortId, invoke.GetPort(InvokeMethodPayload.Arg(0)).Id);
        Assert.DoesNotContain(invoke.Ports,
            port => port.Matches(InvokeMethodPayload.Arg(1)));
        Assert.DoesNotContain(graph.Edges,
            edge => edge.IsConnectedToPort(arg1PortId));
    }

    [Fact]
    public void InvokeMethodNameIsCommittedWithoutRebuildingDuringTyping()
    {
        TypeDefinition owner = new() { Name = "Owner" };
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode invoke = GraphNode.InvokeMethod("Original");
        graph.AddNode(invoke);
        owner.AddMethod(graph);
        MethodCanvasViewModel canvas = new(owner, graph, [owner]);
        NodeViewModel invokeViewModel = Assert.Single(
            canvas.Nodes,
            node => node.Model.Id == invoke.Id);

        invokeViewModel.SettingValue = "Updated";

        Assert.Same(invokeViewModel, canvas.Nodes.Single(node => node.Model.Id == invoke.Id));
        Assert.Equal("Original", Assert.IsType<InvokeMethodPayload>(invoke.Payload).MethodName);

        invokeViewModel.CommitSettingCommand.Execute(null);

        Assert.Same(invokeViewModel, canvas.Nodes.Single(node => node.Model.Id == invoke.Id));
        Assert.Equal("Updated", Assert.IsType<InvokeMethodPayload>(invoke.Payload).MethodName);

        invokeViewModel.SettingValue = string.Empty;
        invokeViewModel.CommitSettingCommand.Execute(null);

        Assert.Equal("Updated", invokeViewModel.SettingValue);
        Assert.Equal("Updated", Assert.IsType<InvokeMethodPayload>(invoke.Payload).MethodName);
    }

    [Fact]
    public void TypeReferenceCanDriveIsAndAsExpressions()
    {
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode source = GraphNode.RawFallback("new object()", isStatement: false);
        GraphNode type = GraphNode.TypeReference(TypeRef.String);
        GraphNode isNode = GraphNode.Is();
        GraphNode asNode = GraphNode.As();
        graph.AddNode(source);
        graph.AddNode(type);
        graph.AddNode(isNode);
        graph.AddNode(asNode);
        Assert.True(graph.TryConnect(source.GetPort(RawCodeFallbackPayload.Result).Id,
            isNode.GetPort(IsPayload.Value).Id, out _));
        Assert.True(graph.TryConnect(type.GetPort(TypeReferencePayload.Value).Id,
            isNode.GetPort(IsPayload.Type).Id, out _));
        Assert.True(graph.TryConnect(source.GetPort(RawCodeFallbackPayload.Result).Id,
            asNode.GetPort(AsPayload.Value).Id, out _));
        Assert.True(graph.TryConnect(type.GetPort(TypeReferencePayload.Value).Id,
            asNode.GetPort(AsPayload.Type).Id, out _));

        EmitContext context = new(new StringBuilder(), graph, []);

        Assert.Equal("(new object() is string)", context.EmitExpression(isNode));
        Assert.Equal("(new object() as string)", context.EmitExpression(asNode));
    }

    [Fact]
    public void TypeReferenceInputsRejectNonTypeReferenceSources()
    {
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode source = GraphNode.RawFallback("new object()", isStatement: false);
        GraphNode invalidType = GraphNode.Literal(TypeRef.String, "\"text\"");
        GraphNode isNode = GraphNode.Is();
        GraphNode declaration = GraphNode.DeclareVariable(TypeRef.Int, "value");
        GraphNode list = GraphNode.ListLiteral(TypeRef.Int);
        GraphNode array = GraphNode.ArrayLiteral(TypeRef.Int);
        GraphNode cast = GraphNode.Cast(TypeRef.Int);
        graph.AddNode(source);
        graph.AddNode(invalidType);
        graph.AddNode(isNode);
        graph.AddNode(declaration);
        graph.AddNode(list);
        graph.AddNode(array);
        graph.AddNode(cast);
        Assert.True(graph.TryConnect(source.GetPort(RawCodeFallbackPayload.Result).Id,
            isNode.GetPort(IsPayload.Value).Id, out _));
        Assert.True(graph.TryConnect(invalidType.GetPort(LiteralPayload.Value).Id,
            isNode.GetPort(IsPayload.Type).Id, out _));
        Assert.True(graph.TryConnect(invalidType.GetPort(LiteralPayload.Value).Id,
            declaration.GetPort(DeclareVariablePayload.TypeInput).Id, out _));
        Assert.True(graph.TryConnect(invalidType.GetPort(LiteralPayload.Value).Id,
            list.GetPort(ListLiteralPayload.TypeInput).Id, out _));
        Assert.True(graph.TryConnect(invalidType.GetPort(LiteralPayload.Value).Id,
            array.GetPort(ArrayLiteralPayload.TypeInput).Id, out _));
        Assert.True(graph.TryConnect(invalidType.GetPort(LiteralPayload.Value).Id,
            cast.GetPort(CastPayload.TypeInput).Id, out _));

        GraphDiagnostic[] diagnostics = StructuralValidator.Validate(graph)
            .Where(diagnostic => diagnostic.Code == "GRAPH004")
            .ToArray();
        Assert.Equal(5, diagnostics.Length);
        Assert.Contains(diagnostics, diagnostic => diagnostic.NodeId == isNode.Id);
        Assert.Contains(diagnostics, diagnostic => diagnostic.NodeId == declaration.Id);
        Assert.Contains(diagnostics, diagnostic => diagnostic.NodeId == list.Id);
        Assert.Contains(diagnostics, diagnostic => diagnostic.NodeId == array.Id);
        Assert.Contains(diagnostics, diagnostic => diagnostic.NodeId == cast.Id);
    }

    [Fact]
    public void MethodSelectorUsesStaticTypeAndPreservesSymbolIdentity()
    {
        TypeDefinition owner = new() { Name = "Owner" };
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode type = GraphNode.TypeReference(new TypeRef("Math"));
        GraphNode invoke = GraphNode.InvokeMethod("Missing");
        graph.AddNode(type);
        graph.AddNode(invoke);
        Assert.True(graph.TryConnect(
            type.GetPort(TypeReferencePayload.Value).Id,
            invoke.GetPort(InvokeMethodPayload.Target).Id,
            out _));
        owner.AddMethod(graph);
        MethodCanvasViewModel canvas = new(owner, graph, [owner]);
        NodeViewModel entryVm = Assert.Single(
            canvas.Nodes,
            node => node.Model.Payload is EntryPayload);
        NodeViewModel invokeVm = Assert.Single(canvas.Nodes, node => node.Model.Id == invoke.Id);
        NodeSymbolOption abs = invokeVm.SymbolOptions.First(option => option.Name == "Abs");

        invokeVm.SelectedSymbol = abs;

        InvokeMethodPayload selected = Assert.IsType<InvokeMethodPayload>(
            graph.Nodes.Single(node => node.Id == invoke.Id).Payload);
        Assert.Equal("Abs", selected.MethodName);
        Assert.Equal(abs.SymbolKey, selected.MethodSymbolKey);
        Assert.Equal(1, selected.ArgumentCount);
        Assert.Contains(invoke.Ports, port => port.Matches(InvokeMethodPayload.Arg(0)));
        Assert.Same(entryVm, Assert.Single(
            canvas.Nodes,
            node => node.Model.Payload is EntryPayload));
        NodeViewModel refreshedInvoke = Assert.Single(canvas.Nodes, node => node.Model.Id == invoke.Id);
        Assert.NotSame(invokeVm, refreshedInvoke);
        Assert.Contains(refreshedInvoke.Inputs, port => port.Name == InvokeMethodPayload.Arg(0).Name);
    }

    [Fact]
    public void ProjectMemberAndMethodSelectorsRespectStaticTargetMode()
    {
        TypeDefinition owner = new() { Name = "Owner" };
        owner.AddMember(MemberKind.Field, "InstanceValue");
        MemberDefinition staticMember = owner.AddMember(MemberKind.Field, "StaticValue");
        staticMember.IsStatic = true;
        MethodGraph instanceMethod = MethodGraph.Create("InstanceCall", TypeRef.Void);
        MethodGraph staticMethod = MethodGraph.Create("StaticCall", TypeRef.Void);
        staticMethod.IsStatic = true;
        owner.AddMethod(instanceMethod);
        owner.AddMethod(staticMethod);

        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode type = GraphNode.TypeReference(new TypeRef("Owner"));
        GraphNode invoke = GraphNode.InvokeMethod("Missing");
        GraphNode access = GraphNode.MemberAccess("Missing");
        GraphNode set = GraphNode.SetMember("Missing");
        graph.AddNode(type);
        graph.AddNode(invoke);
        graph.AddNode(access);
        graph.AddNode(set);
        Assert.True(graph.TryConnect(type.GetPort(TypeReferencePayload.Value).Id,
            invoke.GetPort(InvokeMethodPayload.Target).Id, out _));
        Assert.True(graph.TryConnect(type.GetPort(TypeReferencePayload.Value).Id,
            access.GetPort(MemberAccessPayload.Target).Id, out _));
        Assert.True(graph.TryConnect(type.GetPort(TypeReferencePayload.Value).Id,
            set.GetPort(SetMemberPayload.Target).Id, out _));
        owner.AddMethod(graph);
        MethodCanvasViewModel canvas = new(owner, graph, [owner]);

        NodeViewModel invokeVm = Assert.Single(canvas.Nodes, node => node.Model.Id == invoke.Id);
        NodeViewModel accessVm = Assert.Single(canvas.Nodes, node => node.Model.Id == access.Id);
        NodeViewModel setVm = Assert.Single(canvas.Nodes, node => node.Model.Id == set.Id);
        Assert.Contains(invokeVm.SymbolOptions, option => option.Name == "StaticCall");
        Assert.DoesNotContain(invokeVm.SymbolOptions, option => option.Name == "InstanceCall");
        Assert.Contains(accessVm.SymbolOptions, option => option.Name == "StaticValue");
        Assert.DoesNotContain(accessVm.SymbolOptions, option => option.Name == "InstanceValue");
        Assert.Contains(setVm.SymbolOptions, option => option.Name == "StaticValue");
        Assert.DoesNotContain(setVm.SymbolOptions, option => option.Name == "InstanceValue");

        NodeSymbolOption staticValue = setVm.SymbolOptions.Single(option => option.Name == "StaticValue");
        setVm.SelectedSymbol = staticValue;
        Assert.Equal(staticMember.Id, Assert.IsType<SetMemberPayload>(set.Payload).MemberId);
    }

    [Fact]
    public void ProjectTypeResolutionUsesNamespaceAndReportsAmbiguousSimpleNames()
    {
        TypeDefinition alpha = new() { Namespace = "Alpha", Name = "Common" };
        TypeDefinition beta = new() { Namespace = "Beta", Name = "Common" };
        ProjectTypeResolver resolver = new([alpha, beta]);

        ProjectTypeResolution ambiguous = resolver.Resolve(new TypeRef("Common"));
        ProjectTypeResolution preferred = resolver.Resolve(new TypeRef("Common"), "Beta");
        ProjectTypeResolution qualified = resolver.Resolve(new TypeRef("Alpha.Common"));

        Assert.Equal(ProjectTypeResolutionStatus.Ambiguous, ambiguous.Status);
        Assert.Same(beta, preferred.Type);
        Assert.Same(alpha, qualified.Type);
    }

    [Fact]
    public void ClrTypeResolutionUsesRoslynSymbolsAndStableMetadataIdentity()
    {
        ClrTypeResolution alias = ClrTypeResolver.Resolve("int");
        ClrTypeResolution qualified = ClrTypeResolver.Resolve("System.Int32");
        ClrTypeResolution generic = ClrTypeResolver.Resolve("List<int>");
        ClrTypeResolution projectAssemblyType = ClrTypeResolver.Resolve(
            typeof(TypeDefinition).FullName!);
        ClrTypeResolution unknown = ClrTypeResolver.Resolve("Missing.Framework.Type");

        Assert.Equal(ClrTypeResolutionStatus.Resolved, alias.Status);
        Assert.Equal(typeof(int), alias.RuntimeType);
        Assert.NotNull(alias.Symbol);
        Assert.Equal(alias.Identity, qualified.Identity);
        Assert.Equal(ClrTypeResolutionStatus.Resolved, generic.Status);
        Assert.Equal(typeof(List<int>), generic.RuntimeType);
        Assert.IsAssignableFrom<Microsoft.CodeAnalysis.INamedTypeSymbol>(generic.Symbol);
        Assert.Equal(ClrTypeResolutionStatus.Resolved, projectAssemblyType.Status);
        Assert.Equal(typeof(TypeDefinition), projectAssemblyType.RuntimeType);
        Assert.Equal(ClrTypeResolutionStatus.NotFound, unknown.Status);

        string source = $"public class Consumer {{ public {typeof(TypeDefinition).FullName} Value; }}";
        List<GraphDiagnostic> diagnostics = RoslynSemanticValidator.Validate([(source, [])]);
        Assert.DoesNotContain(
            diagnostics,
            diagnostic => diagnostic.Severity == CodeVisor.Core.Validation.DiagnosticSeverity.Error);
    }

    [Fact]
    public void RuntimeMethodOptionsUseStableMetadataSymbolKeys()
    {
        TypeDefinition owner = new() { Name = "Owner" };
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode typeReference = GraphNode.TypeReference(new TypeRef("Math"));
        GraphNode invoke = GraphNode.InvokeMethod("Missing");
        graph.AddNode(typeReference);
        graph.AddNode(invoke);
        Assert.True(graph.TryConnect(
            typeReference.GetPort(TypeReferencePayload.Value).Id,
            invoke.GetPort(InvokeMethodPayload.Target).Id,
            out _));
        owner.AddMethod(graph);
        MethodCanvasViewModel canvas = new(owner, graph, [owner]);
        NodeViewModel invokeViewModel = Assert.Single(
            canvas.Nodes,
            node => node.Model.Id == invoke.Id);
        string symbolKey = invokeViewModel.SymbolOptions
            .First(option => option.Name == "Abs")
            .SymbolKey;

        canvas.RefreshSymbolOptions();

        Assert.StartsWith("clr:", symbolKey, StringComparison.Ordinal);
        Assert.Contains(invokeViewModel.SymbolOptions, option => option.SymbolKey == symbolKey);
    }

    [Fact]
    public void ProjectTypeReferencesBindAndPersistStableDeclarationIds()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"CodeVisor-{Guid.NewGuid():N}.cvproj");
        try
        {
            ScriptProject project = new();
            TypeDefinition target = new() { Namespace = "Domain", Name = "Widget" };
            TypeDefinition consumer = new() { Namespace = "App", Name = "Consumer" };
            MemberDefinition member = consumer.AddMember(MemberKind.Field, "Current");
            member.Type = new TypeRef("Domain.Widget");
            MethodGraph method = MethodGraph.Create("Execute", TypeRef.Void);
            GraphNode typeReference = GraphNode.TypeReference(new TypeRef("Domain.Widget"));
            method.AddNode(typeReference);
            consumer.AddMethod(method);
            project.AddType(target);
            project.AddType(consumer);

            CodeVisorProjectStore.Save(project, tempPath);
            ScriptProject loaded = CodeVisorProjectStore.Load(tempPath);
            TypeDefinition loadedTarget = loaded.Types.Single(type => type.Name == "Widget");
            TypeDefinition loadedConsumer = loaded.Types.Single(type => type.Name == "Consumer");
            TypeRef loadedMemberType = loadedConsumer.Members.Single().Type;
            TypeRef loadedNodeType = Assert.IsType<TypeReferencePayload>(
                loadedConsumer.Methods.Single().Nodes.Single(node =>
                    node.Payload is TypeReferencePayload).Payload).Type;

            Assert.Equal(loadedTarget.Id, loadedMemberType.ProjectTypeId);
            Assert.Equal(loadedTarget.Id, loadedNodeType.ProjectTypeId);
            Assert.Same(
                loadedTarget,
                new ProjectTypeResolver(loaded.Types).Resolve(loadedMemberType).Type);

            CodeVisorProjectStore.Save(loaded, tempPath);
            ScriptProject reloaded = CodeVisorProjectStore.Load(tempPath);
            Assert.Equal(
                reloaded.Types.Single(type => type.Name == "Widget").Id,
                reloaded.Types.Single(type => type.Name == "Consumer").Members.Single()
                    .Type.ProjectTypeId);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    [Fact]
    public void ClrTypeIdentitiesPersistAndBindFromSchemaFour()
    {
        string path = Path.Combine(Path.GetTempPath(), $"CodeVisor-{Guid.NewGuid():N}.cvproj");
        try
        {
            ScriptProject project = new();
            TypeDefinition type = new() { Name = "TimeHolder" };
            MemberDefinition member = type.AddMember(MemberKind.Field, "CreatedAt");
            member.Type = new TypeRef("System.DateTime");
            type.AddMethod(MethodGraph.Create("Execute", TypeRef.Void));
            project.AddType(type);

            CodeVisorProjectStore.Save(project, path);

            string identity = Assert.IsType<string>(member.Type.ClrTypeIdentity);
            JsonObject serialized = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            Assert.Equal(7, serialized["SchemaVersion"]!.GetValue<int>());
            Assert.Equal(
                identity,
                serialized["Types"]![0]!["Members"]![0]!["Type"]!["ClrTypeIdentity"]!
                    .GetValue<string>());

            serialized["SchemaVersion"] = 4;
            serialized["Types"]![0]!["Members"]![0]!["Type"]!.AsObject()
                .Remove("ClrTypeIdentity");
            File.WriteAllText(path, serialized.ToJsonString());

            TypeRef loadedType = CodeVisorProjectStore.Load(path)
                .Types.Single()
                .Members.Single()
                .Type;
            Assert.Equal(identity, loadedType.ClrTypeIdentity);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void VariableReferencesBindAndPersistDeclarationIdentity()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"CodeVisor-{Guid.NewGuid():N}.cvproj");
        try
        {
            ScriptProject project = new();
            TypeDefinition type = new() { Name = "Variables" };
            MethodGraph method = MethodGraph.Create("Execute", TypeRef.Void);
            GraphNode declaration = GraphNode.DeclareVariable(TypeRef.Int, "value");
            Guid variableId = Assert.IsType<DeclareVariablePayload>(declaration.Payload).VariableId!.Value;
            GraphNode get = GraphNode.GetVariable("value", variableId);
            GraphNode set = GraphNode.SetVariable("value", variableId);
            method.AddNode(declaration);
            method.AddNode(get);
            method.AddNode(set);
            type.AddMethod(method);
            project.AddType(type);

            CodeVisorProjectStore.Save(project, tempPath);
            JsonObject root = JsonNode.Parse(File.ReadAllText(tempPath))!.AsObject();
            JsonArray nodes = root["Types"]![0]!["Methods"]![0]!["Nodes"]!.AsArray();
            foreach (JsonObject node in nodes.Select(item => item!.AsObject()))
                node["Payload"]!.AsObject().Remove("VariableId");
            root["SchemaVersion"] = 3;
            File.WriteAllText(tempPath, root.ToJsonString());

            ScriptProject loaded = CodeVisorProjectStore.Load(tempPath);
            MethodGraph loadedMethod = loaded.Types.Single().Methods.Single();
            Guid loadedVariableId = Assert.IsType<DeclareVariablePayload>(
                loadedMethod.Nodes.Single(node => node.Payload is DeclareVariablePayload).Payload)
                .VariableId!.Value;
            Assert.Equal(loadedVariableId, Assert.IsType<GetVariablePayload>(
                loadedMethod.Nodes.Single(node => node.Payload is GetVariablePayload).Payload).VariableId);
            Assert.Equal(loadedVariableId, Assert.IsType<SetVariablePayload>(
                loadedMethod.Nodes.Single(node => node.Payload is SetVariablePayload).Payload).VariableId);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    [Fact]
    public void GetVariableNodeDefaultsToTheLastDeclarationInExecutionScope()
    {
        TypeDefinition type = new() { Name = "VariableScope" };
        MethodGraph method = MethodGraph.Create("Execute", TypeRef.Void);
        ParameterDefinition parameter = new() { Name = "input" };
        method.AddParameter(parameter);

        GraphNode branch = GraphNode.IfBranch();
        GraphNode branchOnly = GraphNode.DeclareVariable(TypeRef.Int, "branchOnly");
        GraphNode visible = GraphNode.DeclareVariable(TypeRef.Int, "visible");
        GraphNode disconnected = GraphNode.DeclareVariable(TypeRef.Int, "disconnected");
        method.AddNode(branch);
        method.AddNode(branchOnly);
        method.AddNode(visible);
        method.AddNode(disconnected);
        Assert.True(method.TryConnect(
            method.Entry.GetPort(EntryPayload.ExecOut).Id,
            branch.GetPort(IfBranchPayload.ExecIn).Id,
            out _));
        Assert.True(method.TryConnect(
            branch.GetPort(IfBranchPayload.True).Id,
            branchOnly.GetPort(DeclareVariablePayload.ExecIn).Id,
            out _));
        Assert.True(method.TryConnect(
            branch.GetPort(IfBranchPayload.ExecOut).Id,
            visible.GetPort(DeclareVariablePayload.ExecIn).Id,
            out _));
        type.AddMethod(method);

        ScriptProject project = new();
        project.AddType(type);
        ProjectViewModel viewModel = new(project);
        viewModel.Canvas!.AddGetVariableNodeCommand.Execute(null);

        GetVariablePayload get = Assert.IsType<GetVariablePayload>(
            method.Nodes.Single(node => node.Payload is GetVariablePayload).Payload);
        DeclareVariablePayload declaration = Assert.IsType<DeclareVariablePayload>(visible.Payload);
        Assert.Equal("visible", get.VariableName);
        Assert.Equal(declaration.VariableId, get.VariableId);
        Assert.NotEqual(parameter.Id, get.VariableId);
    }

    [Fact]
    public void GetVariableNodeFallsBackToAParameterWhenNoLocalIsInScope()
    {
        TypeDefinition type = new() { Name = "ParameterScope" };
        MethodGraph method = MethodGraph.Create("Execute", TypeRef.Void);
        ParameterDefinition parameter = new() { Name = "input" };
        method.AddParameter(parameter);
        GraphNode loop = GraphNode.ForEachLoop(TypeRef.Int, "item");
        method.AddNode(loop);
        Assert.True(method.TryConnect(
            method.Entry.GetPort(EntryPayload.ExecOut).Id,
            loop.GetPort(ForEachLoopPayload.ExecIn).Id,
            out _));
        type.AddMethod(method);

        ScriptProject project = new();
        project.AddType(type);
        ProjectViewModel viewModel = new(project);
        viewModel.Canvas!.AddGetVariableNodeCommand.Execute(null);

        GetVariablePayload get = Assert.IsType<GetVariablePayload>(
            method.Nodes.Single(node => node.Payload is GetVariablePayload).Payload);
        Assert.Equal(parameter.Name, get.VariableName);
        Assert.Equal(parameter.Id, get.VariableId);
    }

    [Fact]
    public void GetAndSetVariableNodesAreNotAddedWhenNoVariableIsInScope()
    {
        TypeDefinition type = new() { Name = "EmptyScope" };
        MethodGraph method = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode loop = GraphNode.ForEachLoop(TypeRef.Int, "item");
        method.AddNode(loop);
        Assert.True(method.TryConnect(
            method.Entry.GetPort(EntryPayload.ExecOut).Id,
            loop.GetPort(ForEachLoopPayload.ExecIn).Id,
            out _));
        type.AddMethod(method);
        ScriptProject project = new();
        project.AddType(type);
        ProjectViewModel viewModel = new(project);
        int originalNodeCount = method.Nodes.Count;

        viewModel.Canvas!.AddGetVariableNodeCommand.Execute(null);
        viewModel.Canvas.AddSetVariableNodeCommand.Execute(null);

        Assert.Equal(originalNodeCount, method.Nodes.Count);
        Assert.Contains("No variables are available", viewModel.Canvas.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void RenamingVariableDeclarationsAndParametersUpdatesIdentityReferences()
    {
        ScriptProject project = new();
        TypeDefinition type = new() { Name = "Variables" };
        MethodGraph method = MethodGraph.Create("Execute", TypeRef.Void);
        ParameterDefinition parameter = new() { Name = "argument" };
        method.AddParameter(parameter);
        GraphNode declaration = GraphNode.DeclareVariable(TypeRef.Int, "value");
        Guid variableId = Assert.IsType<DeclareVariablePayload>(declaration.Payload).VariableId!.Value;
        GraphNode getLocal = GraphNode.GetVariable("value", variableId);
        GraphNode setLocal = GraphNode.SetVariable("value", variableId);
        GraphNode getParameter = GraphNode.GetVariable("argument", parameter.Id);
        method.AddNode(declaration);
        method.AddNode(getLocal);
        method.AddNode(setLocal);
        method.AddNode(getParameter);
        type.AddMethod(method);
        project.AddType(type);
        ProjectViewModel viewModel = new(project);
        MethodCanvasViewModel canvas = Assert.IsType<MethodCanvasViewModel>(viewModel.Canvas);

        NodeViewModel declarationViewModel = Assert.Single(
            canvas.Nodes,
            node => node.Model.Id == declaration.Id);
        declarationViewModel.BeginSettingEditCommand.Execute(null);
        declarationViewModel.SettingValue = "renamedValue";
        declarationViewModel.CommitSettingCommand.Execute(null);

        viewModel.SelectedParameterName = "renamedArgument";
        viewModel.SaveParameterCommand.Execute(null);

        Assert.Equal("renamedValue", Assert.IsType<GetVariablePayload>(getLocal.Payload).VariableName);
        Assert.Equal(variableId, Assert.IsType<GetVariablePayload>(getLocal.Payload).VariableId);
        Assert.Equal("renamedValue", Assert.IsType<SetVariablePayload>(setLocal.Payload).VariableName);
        Assert.Equal(variableId, Assert.IsType<SetVariablePayload>(setLocal.Payload).VariableId);
        Assert.Equal("renamedArgument", Assert.IsType<GetVariablePayload>(getParameter.Payload).VariableName);
        Assert.Equal(parameter.Id, Assert.IsType<GetVariablePayload>(getParameter.Payload).VariableId);
    }

    [Fact]
    public void VariableValidationRejectsMissingOrStaleDeclarationIdentity()
    {
        MethodGraph method = MethodGraph.Create("Execute", TypeRef.Void);
        method.AddNode(GraphNode.DeclareVariable(TypeRef.Int, "value"));
        GraphNode unbound = GraphNode.GetVariable("value");
        GraphNode stale = GraphNode.GetVariable("value", Guid.NewGuid());
        method.AddNode(unbound);
        method.AddNode(stale);

        GraphDiagnostic[] diagnostics = StructuralValidator.Validate(method)
            .Where(diagnostic => diagnostic.Code == "GRAPH005")
            .ToArray();

        Assert.Equal(2, diagnostics.Length);
        Assert.Contains(diagnostics, diagnostic => diagnostic.NodeId == unbound.Id);
        Assert.Contains(diagnostics, diagnostic => diagnostic.NodeId == stale.Id);
    }

    [Fact]
    public void MemberSelectorsDoNotGuessBetweenAmbiguousProjectTypes()
    {
        TypeDefinition owner = new() { Namespace = "Host", Name = "Owner" };
        TypeDefinition alpha = new() { Namespace = "Alpha", Name = "Common" };
        TypeDefinition beta = new() { Namespace = "Beta", Name = "Common" };
        MethodGraph alphaMethod = MethodGraph.Create("AlphaCall", TypeRef.Void);
        MethodGraph betaMethod = MethodGraph.Create("BetaCall", TypeRef.Void);
        alphaMethod.IsStatic = true;
        betaMethod.IsStatic = true;
        alpha.AddMethod(alphaMethod);
        beta.AddMethod(betaMethod);

        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode type = GraphNode.TypeReference(new TypeRef("Common"));
        GraphNode invoke = GraphNode.InvokeMethod("Missing");
        graph.AddNode(type);
        graph.AddNode(invoke);
        Assert.True(graph.TryConnect(
            type.GetPort(TypeReferencePayload.Value).Id,
            invoke.GetPort(InvokeMethodPayload.Target).Id,
            out _));
        owner.AddMethod(graph);
        MethodCanvasViewModel canvas = new(owner, graph, [owner, alpha, beta]);
        NodeViewModel invokeVm = Assert.Single(canvas.Nodes, node => node.Model.Id == invoke.Id);

        Assert.DoesNotContain(invokeVm.SymbolOptions, option => option.Name == "AlphaCall");
        Assert.DoesNotContain(invokeVm.SymbolOptions, option => option.Name == "BetaCall");
        Assert.DoesNotContain(invokeVm.SymbolOptions, option => option.Name == "RuntimeCall");
        Assert.Contains(canvas.Diagnostics, diagnostic =>
            diagnostic.Code == "GRAPH007" && diagnostic.NodeId == type.Id);

        graph.ReplaceNodePayload(type.Id, new TypeReferencePayload(new TypeRef("Alpha.Common")));
        canvas.RefreshSymbolOptions();

        Assert.Contains(invokeVm.SymbolOptions, option => option.Name == "AlphaCall");
        Assert.DoesNotContain(invokeVm.SymbolOptions, option => option.Name == "BetaCall");
    }

    [Fact]
    public void MissingProjectTypeIdentityDoesNotFallBackToRuntimeTypeByName()
    {
        TypeDefinition owner = new() { Name = "Owner" };
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode type = GraphNode.TypeReference(new TypeRef("Math", Guid.NewGuid()));
        GraphNode invoke = GraphNode.InvokeMethod("Missing");
        graph.AddNode(type);
        graph.AddNode(invoke);
        Assert.True(graph.TryConnect(
            type.GetPort(TypeReferencePayload.Value).Id,
            invoke.GetPort(InvokeMethodPayload.Target).Id,
            out _));
        owner.AddMethod(graph);
        MethodCanvasViewModel canvas = new(owner, graph, [owner]);
        NodeViewModel invokeVm = Assert.Single(canvas.Nodes, node => node.Model.Id == invoke.Id);

        Assert.DoesNotContain(invokeVm.SymbolOptions, option => option.Name == "Abs");
        Assert.Contains(invokeVm.SymbolOptions, option =>
            option.DisplayName.Contains("unavailable", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(canvas.Diagnostics, diagnostic =>
            diagnostic.Code == "GRAPH007" && diagnostic.NodeId == type.Id);
    }

    [Fact]
    public void MissingClrTypeIdentityDoesNotFallBackToRuntimeTypeByName()
    {
        TypeDefinition owner = new() { Name = "Owner" };
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode type = GraphNode.TypeReference(new TypeRef("Math", ClrTypeIdentity: "stale-identity"));
        GraphNode invoke = GraphNode.InvokeMethod("Missing");
        graph.AddNode(type);
        graph.AddNode(invoke);
        Assert.True(graph.TryConnect(
            type.GetPort(TypeReferencePayload.Value).Id,
            invoke.GetPort(InvokeMethodPayload.Target).Id,
            out _));
        owner.AddMethod(graph);
        MethodCanvasViewModel canvas = new(owner, graph, [owner]);
        NodeViewModel invokeVm = Assert.Single(canvas.Nodes, node => node.Model.Id == invoke.Id);

        Assert.DoesNotContain(invokeVm.SymbolOptions, option => option.Name == "Abs");
        Assert.Contains(invokeVm.SymbolOptions, option =>
            option.DisplayName.Contains("unavailable", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(canvas.Diagnostics, diagnostic =>
            diagnostic.Code == "GRAPH009" && diagnostic.NodeId == type.Id);
    }

    [Fact]
    public void StaleClrIdentityInTypeDeclarationIsDiagnosed()
    {
        TypeDefinition owner = new() { Name = "Owner" };
        MemberDefinition member = owner.AddMember(MemberKind.Field, "Timestamp");
        member.Type = new TypeRef("System.DateTime", ClrTypeIdentity: "stale-identity");
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        owner.AddMethod(graph);
        MethodCanvasViewModel canvas = new(owner, graph, [owner]);

        Assert.Contains(canvas.Diagnostics, diagnostic =>
            diagnostic.Code == "GRAPH009" &&
            diagnostic.NodeId is null &&
            diagnostic.Message.Contains("System.DateTime", StringComparison.Ordinal));
    }

    [Fact]
    public void StaticFrameworkTypesAreAvailableOnlyForTypeReferences()
    {
        Assert.Contains("Math", RoslynSemanticValidator.GetImportedTypeNames(includeStaticTypes: true));
        Assert.DoesNotContain("Math", RoslynSemanticValidator.GetImportedTypeNames());

        ProjectViewModel project = new(new ScriptProject());
        Assert.Contains("Math", project.TypeReferenceNames);
        Assert.DoesNotContain("Math", project.ValueTypeNames);
    }

    [Fact]
    public void DeletedMemberRemainsVisibleAsUnavailable()
    {
        TypeDefinition owner = new() { Name = "Owner" };
        MemberDefinition member = owner.AddMember(MemberKind.Field, "Value");
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode access = GraphNode.Create(new MemberAccessPayload(
            member.Name,
            MemberId: member.Id,
            MemberSymbolKey: $"member:{member.Id:N}"));
        graph.AddNode(access);
        owner.AddMethod(graph);
        MethodCanvasViewModel canvas = new(owner, graph, [owner]);

        owner.RemoveMember(member);
        canvas.RefreshSymbolOptions();
        canvas.RunValidationPipeline();

        NodeViewModel accessVm = Assert.Single(canvas.Nodes, node => node.Model.Id == access.Id);
        Assert.True(accessVm.SelectedSymbol?.IsUnavailable);
        Assert.Contains("unavailable", accessVm.SelectedSymbol!.DisplayName, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(member.Id, Assert.IsType<MemberAccessPayload>(access.Payload).MemberId);
        Assert.Contains(canvas.Diagnostics, diagnostic =>
            diagnostic.Code == "GRAPH008" && diagnostic.NodeId == access.Id);
    }

    [Fact]
    public void DeletedMethodReferenceIsReportedAsUnavailable()
    {
        TypeDefinition owner = new() { Name = "Owner" };
        MethodGraph target = MethodGraph.Create("Target", TypeRef.Void);
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode invoke = GraphNode.Create(new InvokeMethodPayload(
            target.Name,
            MethodId: target.Id,
            MethodSymbolKey: $"method:{target.Id:N}",
            ReturnType: target.ReturnType));
        graph.AddNode(invoke);
        owner.AddMethod(target);
        owner.AddMethod(graph);
        MethodCanvasViewModel canvas = new(owner, graph, [owner]);

        owner.RemoveMethod(target);
        canvas.RefreshSymbolOptions();
        canvas.RunValidationPipeline();

        Assert.Contains(canvas.Diagnostics, diagnostic =>
            diagnostic.Code == "GRAPH008" && diagnostic.NodeId == invoke.Id);
    }

    [Fact]
    public void MemberRenameUpdatesReferencesByStableIdentity()
    {
        ScriptProject project = new();
        TypeDefinition owner = new() { Name = "Owner" };
        MemberDefinition member = owner.AddMember(MemberKind.Field, "Original");
        MethodGraph method = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode access = GraphNode.Create(new MemberAccessPayload(
            member.Name,
            MemberId: member.Id,
            MemberSymbolKey: $"member:{member.Id:N}",
            MemberType: member.Type));
        method.AddNode(access);
        owner.AddMethod(method);
        project.AddType(owner);
        ProjectViewModel projectVm = new(project);

        projectVm.SelectedMemberName = "Renamed";
        projectVm.SaveMemberCommand.Execute(null);

        MemberAccessPayload updated = Assert.IsType<MemberAccessPayload>(access.Payload);
        Assert.Equal("Renamed", updated.MemberName);
        Assert.Equal(member.Id, updated.MemberId);
    }

    [Fact]
    public void StaticMemberAndMethodSettingsSurvivePersistenceAndEmit()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"CodeVisor-{Guid.NewGuid():N}.cvproj");
        try
        {
            ScriptProject project = new();
            TypeDefinition type = new() { Name = "StaticType", Namespace = "StaticTest" };
            MemberDefinition member = type.AddMember(MemberKind.Field, "Count");
            member.IsStatic = true;
            MethodGraph method = MethodGraph.Create("GetCount", TypeRef.Int);
            method.IsStatic = true;
            type.AddMethod(method);
            project.AddType(type);

            CodeVisorProjectStore.Save(project, tempPath);
            ScriptProject loaded = CodeVisorProjectStore.Load(tempPath);
            TypeDefinition loadedType = Assert.Single(loaded.Types);

            Assert.True(loadedType.Members.Single().IsStatic);
            Assert.True(loadedType.Methods.Single().IsStatic);
            string generated = loadedType.Generate().SourceCode;
            Assert.Contains("public static int Count;", generated);
            Assert.Contains("public static int GetCount()", generated);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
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
    public void NullLiteralEmitterProducesAnUntypedNullExpression()
    {
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode node = GraphNode.NullLiteral();
        graph.AddNode(node);
        EmitContext context = new(new StringBuilder(), graph, []);

        Assert.True(CodeEmitterRegistry.TryEmitExpression(context, node, out string expression));
        Assert.Equal("null", expression);
        Assert.IsType<NullLiteralPayload>(node.Payload);
    }

    [Theory]
    [InlineData(BinaryOperatorKind.BitwiseAnd, "&")]
    [InlineData(BinaryOperatorKind.BitwiseOr, "|")]
    [InlineData(BinaryOperatorKind.ExclusiveOr, "^")]
    [InlineData(BinaryOperatorKind.LeftShift, "<<")]
    [InlineData(BinaryOperatorKind.RightShift, ">>")]
    [InlineData(BinaryOperatorKind.UnsignedRightShift, ">>>")]
    public void BitwiseOperatorsEmitTheirCSharpOperators(
        BinaryOperatorKind operatorKind,
        string expectedOperator)
    {
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode binary = GraphNode.BinaryOperator(operatorKind);
        graph.AddNode(binary);
        EmitContext context = new(new StringBuilder(), graph, []);

        Assert.True(CodeEmitterRegistry.TryEmitExpression(context, binary, out string expression));
        Assert.Contains($" {expectedOperator} ", expression);
    }

    [Fact]
    public void ProjectorRecognizesBitwiseOperators()
    {
        const string source = """
            namespace Bitwise;
            public class Flags
            {
                public int Combine(int left, int right)
                {
                    return left ^ right;
                }
            }
            """;

        ProjectionResult result = CSharpProjector.ProjectFromSource(source, "Bitwise");

        Assert.True(result.Succeeded);
        GraphNode binary = Assert.Single(
            result.Project!.Types.Single().Methods.Single().Nodes,
            node => node.Payload is BinaryOperatorPayload);
        Assert.Equal(
            BinaryOperatorKind.ExclusiveOr,
            Assert.IsType<BinaryOperatorPayload>(binary.Payload).Operator);
    }

    [Fact]
    public void ProjectorPreservesNullLiteralsAsUntypedNodes()
    {
        const string source = """
            namespace Nulls;
            public class NullableValue
            {
                public object GetValue()
                {
                    return null;
                }
            }
            """;

        ProjectionResult result = CSharpProjector.ProjectFromSource(source, "Nulls");

        Assert.True(result.Succeeded);
        GraphNode nullLiteral = Assert.Single(
            result.Project!.Types.Single().Methods.Single().Nodes,
            node => node.Payload is NullLiteralPayload);
        Assert.Equal("null", nullLiteral.Payload.Title);
    }

    [Fact]
    public void PortsUseCategoryShapesAndResolvedDataColors()
    {
        TypeDefinition type = new() { Name = "PortVisuals" };
        MethodGraph method = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode boolean = GraphNode.Literal(TypeRef.Bool, "true");
        GraphNode text = GraphNode.Literal(TypeRef.String, "\"value\"");
        GraphNode number = GraphNode.Literal(TypeRef.Int, "1");
        GraphNode list = GraphNode.ListLiteral(TypeRef.Int);
        GraphNode variable = GraphNode.DeclareVariable(TypeRef.String, "text");
        foreach (GraphNode node in new[] { boolean, text, number, list, variable })
            method.AddNode(node);
        Assert.True(method.TryConnect(
            text.GetPort(LiteralPayload.Value).Id,
            variable.GetPort(DeclareVariablePayload.Value).Id,
            out _));
        type.AddMethod(method);
        ScriptProject project = new();
        project.AddType(type);
        ProjectViewModel viewModel = new(project);
        MethodCanvasViewModel canvas = Assert.IsType<MethodCanvasViewModel>(viewModel.Canvas);

        NodeViewModel booleanNode = Assert.Single(
            canvas.Nodes,
            node => node.Model.Payload is LiteralPayload { Type: var literalType } &&
                    literalType.Name == TypeRef.Bool.Name);
        NodeViewModel textNode = Assert.Single(
            canvas.Nodes,
            node => node.Model.Payload is LiteralPayload { Type: var literalType } &&
                    literalType.Name == TypeRef.String.Name);
        NodeViewModel numberNode = Assert.Single(
            canvas.Nodes,
            node => node.Model.Payload is LiteralPayload { Type: var literalType } &&
                    literalType.Name == TypeRef.Int.Name);
        NodeViewModel listNode = Assert.Single(
            canvas.Nodes,
            node => node.Model.Payload is ListLiteralPayload);
        NodeViewModel entryNode = Assert.Single(
            canvas.Nodes,
            node => node.Model.Payload is EntryPayload);
        EdgeViewModel edge = Assert.Single(canvas.Edges);

        Assert.Equal(PortShape.Triangle, entryNode.Outputs.Single().Shape);
        Assert.Equal(PortShape.Circle, booleanNode.Outputs.Single().Shape);
        Assert.Equal(PortShape.CollectionGrid, listNode.Outputs.Single().Shape);
        Assert.Same(NodeVisualPalette.BooleanPort, booleanNode.Outputs.Single().PortBrush);
        Assert.Same(NodeVisualPalette.StringPort, textNode.Outputs.Single().PortBrush);
        Assert.Same(NodeVisualPalette.NumericPort, numberNode.Outputs.Single().PortBrush);
        Assert.Same(NodeVisualPalette.StringPort, edge.Source.PortBrush);
        Assert.Same(NodeVisualPalette.DataHeader, listNode.HeaderBrush);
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
            GraphNode nullLiteral = GraphNode.NullLiteral();
            GraphNode returnNode = GraphNode.Return(true);
            method.AddNode(literal);
            method.AddNode(nullLiteral);
            method.AddNode(returnNode);
            Assert.True(method.TryConnect(
                method.Entry.GetPort(EntryPayload.ExecOut).Id,
                returnNode.GetPort(ReturnPayload.ExecIn).Id,
                out _));
            Assert.True(method.TryConnect(
                literal.GetPort(LiteralPayload.Value).Id,
                returnNode.GetPort(ReturnPayload.Value).Id,
                out _));
            type.AddMethod(method);
            project.AddType(type);

            CodeVisorProjectStore.Save(project, tempPath);
            ScriptProject loaded = CodeVisorProjectStore.Load(tempPath);
            MethodGraph loadedMethod = loaded.Types[0].Methods[0];

            Assert.Equal(project.Id, loaded.Id);
            Assert.Equal("RoundTrip", loaded.Name);
            Assert.Single(loaded.Types);
            Assert.Equal("RoundTripType", loaded.Types[0].Name);
            Assert.Equal(method.Id, loadedMethod.Id);
            Assert.Equal(literal.Id, loadedMethod.Nodes
                .First(node => node.Payload is LiteralPayload).Id);
            Assert.Equal(nullLiteral.Id, loadedMethod.Nodes
                .First(node => node.Payload is NullLiteralPayload).Id);
            GraphNode loadedEntry = loadedMethod.Entry;
            GraphNode loadedLiteral = loadedMethod.Nodes
                .First(node => node.Payload is LiteralPayload);
            GraphNode loadedReturn = loadedMethod.Nodes
                .First(node => node.Payload is ReturnPayload);
            Assert.Equal(
                method.Entry.GetPort(EntryPayload.ExecOut).Id,
                loadedEntry.GetPort(EntryPayload.ExecOut).Id);
            Assert.Equal(
                literal.GetPort(LiteralPayload.Value).Id,
                loadedLiteral.GetPort(LiteralPayload.Value).Id);
            Assert.Equal(
                returnNode.GetPort(ReturnPayload.Value).Id,
                loadedReturn.GetPort(ReturnPayload.Value).Id);
            Assert.Equal(method.Edges.Count, loadedMethod.Edges.Count);
            foreach (GraphEdge edge in method.Edges)
            {
                GraphEdge restored = Assert.Single(
                    loadedMethod.Edges,
                    candidate => candidate.Id == edge.Id);
                Assert.Equal(edge.SourcePortId, restored.SourcePortId);
                Assert.Equal(edge.TargetPortId, restored.TargetPortId);
            }
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    [Fact]
    public void ProjectLoadRejectsUnknownSerializedPortKeys()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"CodeVisor-{Guid.NewGuid():N}.cvproj");
        try
        {
            ScriptProject project = new();
            TypeDefinition type = new();
            MethodGraph method = MethodGraph.Create("Execute", TypeRef.Void);
            GraphNode literal = GraphNode.Literal(TypeRef.Int, "1");
            method.AddNode(literal);
            type.AddMethod(method);
            project.AddType(type);
            CodeVisorProjectStore.Save(project, tempPath);

            JsonObject root = JsonNode.Parse(File.ReadAllText(tempPath))!.AsObject();
            JsonArray nodes = root["Types"]![0]!["Methods"]![0]!["Nodes"]!.AsArray();
            JsonObject serializedLiteral = nodes
                .Select(node => node!.AsObject())
                .Single(node => node["Id"]!.GetValue<Guid>() == literal.Id);
            serializedLiteral["Ports"]![0]!["Name"] = "MissingPort";
            File.WriteAllText(tempPath, root.ToJsonString());

            ProjectFileException exception = Assert.Throws<ProjectFileException>(
                () => CodeVisorProjectStore.Load(tempPath));
            Assert.Contains("port key", exception.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    [Fact]
    public void ProjectLoadRejectsEdgesWithMissingPorts()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"CodeVisor-{Guid.NewGuid():N}.cvproj");
        try
        {
            ScriptProject project = new();
            TypeDefinition type = new();
            MethodGraph method = MethodGraph.Create("Execute", TypeRef.Void);
            GraphNode returnNode = GraphNode.Return(false);
            method.AddNode(returnNode);
            Assert.True(method.TryConnect(
                method.Entry.GetPort(EntryPayload.ExecOut).Id,
                returnNode.GetPort(ReturnPayload.ExecIn).Id,
                out _));
            type.AddMethod(method);
            project.AddType(type);
            CodeVisorProjectStore.Save(project, tempPath);

            JsonObject root = JsonNode.Parse(File.ReadAllText(tempPath))!.AsObject();
            JsonObject serializedEdge = root["Types"]![0]!["Methods"]![0]!["Edges"]![0]!.AsObject();
            serializedEdge["SourcePortId"] = Guid.NewGuid();
            File.WriteAllText(tempPath, root.ToJsonString());

            ProjectFileException exception = Assert.Throws<ProjectFileException>(
                () => CodeVisorProjectStore.Load(tempPath));
            Assert.Contains("missing port", exception.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    [Fact]
    public void SchemaTwoOmitsNodePositionsAndMigratesLegacyCoordinates()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"CodeVisor-{Guid.NewGuid():N}.cvproj");
        try
        {
            ScriptProject project = new() { Name = "WorkspaceMigration" };
            TypeDefinition type = new() { Name = "WorkspaceType" };
            MethodGraph method = MethodGraph.Create("Execute", TypeRef.Void);
            GraphNode literal = GraphNode.Literal(TypeRef.Int, "1");
            method.AddNode(literal);
            type.AddMethod(method);
            project.AddType(type);

            CodeVisorProjectStore.Save(project, tempPath);

            JsonObject root = JsonNode.Parse(File.ReadAllText(tempPath))!.AsObject();
            Assert.Equal(7, root["SchemaVersion"]!.GetValue<int>());
            JsonArray nodes = root["Types"]![0]!["Methods"]![0]!["Nodes"]!.AsArray();
            JsonObject serializedLiteral = nodes
                .Select(node => node!.AsObject())
                .Single(node => node["Id"]!.GetValue<Guid>() == literal.Id);
            Assert.Null(serializedLiteral["X"]);
            Assert.Null(serializedLiteral["Y"]);

            root["SchemaVersion"] = 1;
            serializedLiteral["X"] = 120;
            serializedLiteral["Y"] = 245;
            File.WriteAllText(tempPath, root.ToJsonString());

            ProjectLoadResult migrated = CodeVisorProjectStore.LoadWithWorkspaceState(tempPath);
            WorkspacePoint migratedPosition = migrated.LegacyWorkspaceState
                .Methods[method.Id]
                .NodePositions[literal.Id];
            Assert.Equal(new WorkspacePoint(120, 245), migratedPosition);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    [Fact]
    public async Task ShadowSaveFlushWritesTheLatestProjectSnapshot()
    {
        string tempDirectory = Path.Combine(Path.GetTempPath(), $"CodeVisor-{Guid.NewGuid():N}");
        ProjectShadowSaveService shadowSaves = new(
            tempDirectory,
            quietPeriod: TimeSpan.FromSeconds(1),
            maximumWait: TimeSpan.FromSeconds(2));
        try
        {
            ScriptProject project = new() { Name = "FirstVersion" };
            shadowSaves.Schedule(project, "saved-project.cvproj");

            project.Name = "LatestVersion";
            shadowSaves.Schedule(project, "saved-project.cvproj");
            await shadowSaves.FlushAsync();

            ScriptProject recovered = CodeVisorProjectStore.Load(
                shadowSaves.GetSnapshotPath(project.Id));
            Assert.Equal("LatestVersion", recovered.Name);
            Assert.Equal(
                "saved-project.cvproj",
                Assert.Single(shadowSaves.GetSnapshots()).ProjectFilePath);
        }
        finally
        {
            await shadowSaves.DisposeAsync();
            if (Directory.Exists(tempDirectory))
                Directory.Delete(tempDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task WorkspaceCachePersistsNodeAndViewportState()
    {
        string tempDirectory = Path.Combine(Path.GetTempPath(), $"CodeVisor-{Guid.NewGuid():N}");
        WorkspaceStateStore workspaceStates = new(
            tempDirectory,
            quietPeriod: TimeSpan.FromSeconds(1),
            maximumWait: TimeSpan.FromSeconds(2));
        Guid projectId = Guid.NewGuid();
        Guid methodId = Guid.NewGuid();
        Guid nodeId = Guid.NewGuid();
        try
        {
            WorkspaceProjectState state = WorkspaceProjectState.Create(projectId);
            MethodWorkspaceState method = state.GetMethod(methodId);
            method.NodePositions[nodeId] = new WorkspacePoint(110, 220);
            method.ViewportLocation = new WorkspacePoint(40, 50);
            method.ViewportZoom = 1.75;
            workspaceStates.Schedule(state);
            await workspaceStates.FlushAsync();

            MethodWorkspaceState restored = workspaceStates.Load(projectId).Methods[methodId];
            Assert.Equal(new WorkspacePoint(110, 220), restored.NodePositions[nodeId]);
            Assert.Equal(new WorkspacePoint(40, 50), restored.ViewportLocation);
            Assert.Equal(1.75, restored.ViewportZoom);
        }
        finally
        {
            await workspaceStates.DisposeAsync();
            if (Directory.Exists(tempDirectory))
                Directory.Delete(tempDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task WorkspaceCacheSaveFailureIsReported()
    {
        string tempDirectory = Path.Combine(Path.GetTempPath(), $"CodeVisor-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDirectory);
        string directoryBlocker = Path.Combine(tempDirectory, "not-a-directory");
        File.WriteAllText(directoryBlocker, "block");
        WorkspaceStateStore workspaceStates = new(
            directoryBlocker,
            quietPeriod: TimeSpan.FromSeconds(1),
            maximumWait: TimeSpan.FromSeconds(2));
        WorkspaceStateSaveFailedEventArgs? failure = null;
        workspaceStates.SaveFailed += (_, args) => failure = args;
        Guid projectId = Guid.NewGuid();

        try
        {
            workspaceStates.Schedule(WorkspaceProjectState.Create(projectId));
            AggregateException exception = await Assert.ThrowsAsync<AggregateException>(
                () => workspaceStates.FlushAsync());

            Assert.NotNull(failure);
            Assert.Equal(projectId, failure.ProjectId);
            Assert.IsType<WorkspaceStateException>(Assert.Single(exception.InnerExceptions));
        }
        finally
        {
            await workspaceStates.DisposeAsync();
            Directory.Delete(tempDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task ProjectOpenRestoresWorkspaceAndPrefersItToLegacyPositions()
    {
        string tempDirectory = Path.Combine(Path.GetTempPath(), $"CodeVisor-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDirectory);
        string projectPath = Path.Combine(tempDirectory, "Workspace.cvproj");
        ProjectShadowSaveService shadowSaves = new(
            Path.Combine(tempDirectory, "Recovery"),
            quietPeriod: TimeSpan.FromSeconds(1),
            maximumWait: TimeSpan.FromSeconds(2));
        WorkspaceStateStore workspaceStates = new(
            Path.Combine(tempDirectory, "Workspace"),
            quietPeriod: TimeSpan.FromSeconds(1),
            maximumWait: TimeSpan.FromSeconds(2));

        ScriptProject project = new() { Name = "WorkspaceRestore" };
        TypeDefinition type = new() { Name = "WorkspaceType" };
        MethodGraph method = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode entry = method.Entry;
        GraphNode literal = GraphNode.Literal(TypeRef.Int, "1");
        method.AddNode(literal);
        type.AddMethod(method);
        project.AddType(type);
        CodeVisorProjectStore.Save(project, projectPath);

        JsonObject legacyProject = JsonNode.Parse(File.ReadAllText(projectPath))!.AsObject();
        legacyProject["SchemaVersion"] = 1;
        JsonArray serializedNodes = legacyProject["Types"]![0]!["Methods"]![0]!["Nodes"]!.AsArray();
        foreach (JsonObject node in serializedNodes.Select(item => item!.AsObject()))
        {
            Guid nodeId = node["Id"]!.GetValue<Guid>();
            node["X"] = nodeId == literal.Id ? 100 : 10;
            node["Y"] = nodeId == literal.Id ? 200 : 20;
        }
        File.WriteAllText(projectPath, legacyProject.ToJsonString());

        WorkspaceProjectState workspace = WorkspaceProjectState.Create(project.Id);
        MethodWorkspaceState workspaceMethod = workspace.GetMethod(method.Id);
        workspaceMethod.NodePositions[entry.Id] = new WorkspacePoint(300, 400);
        workspaceMethod.NodePositions[literal.Id] = new WorkspacePoint(500, 600);
        workspaceMethod.ViewportLocation = new WorkspacePoint(70, 80);
        workspaceMethod.ViewportZoom = 1.5;
        workspaceStates.Schedule(workspace);

        try
        {
            await workspaceStates.FlushAsync();
            ProjectManager manager = new(shadowSaves, workspaceStates);
            ProjectViewModel opened = manager.Open(projectPath)
                ?? throw new InvalidOperationException(manager.LastError);
            MethodCanvasViewModel canvas = Assert.IsType<MethodCanvasViewModel>(opened.Canvas);

            Assert.False(opened.IsDirty);
            Assert.Equal(new Avalonia.Point(300, 400), Assert.Single(
                canvas.Nodes, node => node.Model.Payload is EntryPayload).Location);
            Assert.Equal(new Avalonia.Point(500, 600), Assert.Single(
                canvas.Nodes, node => node.Model.Id == literal.Id).Location);
            Assert.Equal(new Avalonia.Point(70, 80), canvas.ViewportLocation);
            Assert.Equal(1.5, canvas.ViewportZoom);
        }
        finally
        {
            await shadowSaves.DisposeAsync();
            await workspaceStates.DisposeAsync();
            Directory.Delete(tempDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task WorkspaceEditsDoNotDirtyTheProject()
    {
        string tempDirectory = Path.Combine(Path.GetTempPath(), $"CodeVisor-{Guid.NewGuid():N}");
        ProjectShadowSaveService shadowSaves = new(
            Path.Combine(tempDirectory, "Recovery"),
            quietPeriod: TimeSpan.FromSeconds(1),
            maximumWait: TimeSpan.FromSeconds(2));
        WorkspaceStateStore workspaceStates = new(
            Path.Combine(tempDirectory, "Workspace"),
            quietPeriod: TimeSpan.FromSeconds(1),
            maximumWait: TimeSpan.FromSeconds(2));
        ProjectManager manager = new(shadowSaves, workspaceStates);
        try
        {
            ProjectViewModel project = manager.CreateNew();
            project.IsDirty = false;
            MethodCanvasViewModel canvas = Assert.IsType<MethodCanvasViewModel>(project.Canvas);
            NodeViewModel entry = Assert.Single(
                canvas.Nodes,
                node => node.Model.Payload is EntryPayload);
            entry.Location = new Avalonia.Point(275, 315);
            canvas.ViewportLocation = new Avalonia.Point(90, 120);
            canvas.ViewportZoom = 1.4;
            Assert.False(project.IsDirty);

            await manager.FlushWorkspaceStatesAsync();
            MethodWorkspaceState restored = workspaceStates.Load(project.Model.Id)
                .Methods[project.SelectedMethod!.Id];
            Assert.Equal(
                new WorkspacePoint(275, 315),
                restored.NodePositions[entry.Model.Id]);
            Assert.Equal(new WorkspacePoint(90, 120), restored.ViewportLocation);
            Assert.Equal(1.4, restored.ViewportZoom);
        }
        finally
        {
            await shadowSaves.DisposeAsync();
            await workspaceStates.DisposeAsync();
            if (Directory.Exists(tempDirectory))
                Directory.Delete(tempDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task ShadowSaveEnforcesMaximumWaitDuringContinuousChanges()
    {
        string tempDirectory = Path.Combine(Path.GetTempPath(), $"CodeVisor-{Guid.NewGuid():N}");
        ProjectShadowSaveService shadowSaves = new(
            tempDirectory,
            quietPeriod: TimeSpan.FromMilliseconds(160),
            maximumWait: TimeSpan.FromMilliseconds(450));
        ScriptProject project = new() { Name = "Version0" };
        try
        {
            for (int version = 1; version <= 10; version++)
            {
                project.Name = $"Version{version}";
                shadowSaves.Schedule(project);
                await Task.Delay(60);
            }

            Assert.True(File.Exists(shadowSaves.GetSnapshotPath(project.Id)));
            await shadowSaves.FlushAsync();
            ScriptProject recovered = CodeVisorProjectStore.Load(
                shadowSaves.GetSnapshotPath(project.Id));
            Assert.Equal("Version10", recovered.Name);
        }
        finally
        {
            await shadowSaves.DisposeAsync();
            if (Directory.Exists(tempDirectory))
                Directory.Delete(tempDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task ManualSaveCleanupCancelsPendingShadowWrite()
    {
        string tempDirectory = Path.Combine(Path.GetTempPath(), $"CodeVisor-{Guid.NewGuid():N}");
        ProjectShadowSaveService shadowSaves = new(
            tempDirectory,
            quietPeriod: TimeSpan.FromMilliseconds(80),
            maximumWait: TimeSpan.FromMilliseconds(200));
        ScriptProject project = new() { Name = "SavedManually" };
        try
        {
            shadowSaves.Schedule(project);
            shadowSaves.DeleteSnapshot(project.Id);
            await Task.Delay(150);
            await shadowSaves.FlushAsync();

            Assert.False(File.Exists(shadowSaves.GetSnapshotPath(project.Id)));
        }
        finally
        {
            await shadowSaves.DisposeAsync();
            if (Directory.Exists(tempDirectory))
                Directory.Delete(tempDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task ProjectManagerShadowSavesDirtyProjectsAndClearsAfterManualSave()
    {
        string tempDirectory = Path.Combine(Path.GetTempPath(), $"CodeVisor-{Guid.NewGuid():N}");
        string projectPath = Path.Combine(tempDirectory, "Saved.cvproj");
        ProjectShadowSaveService shadowSaves = new(
            Path.Combine(tempDirectory, "Recovery"),
            quietPeriod: TimeSpan.FromSeconds(1),
            maximumWait: TimeSpan.FromSeconds(2));
        WorkspaceStateStore workspaceStates = new(
            Path.Combine(tempDirectory, "Workspace"),
            quietPeriod: TimeSpan.FromSeconds(1),
            maximumWait: TimeSpan.FromSeconds(2));
        ProjectManager manager = new(shadowSaves, workspaceStates);
        try
        {
            ProjectViewModel project = manager.CreateNew();
            await manager.FlushShadowSavesAsync();
            await manager.FlushWorkspaceStatesAsync();
            Assert.True(File.Exists(shadowSaves.GetSnapshotPath(project.Model.Id)));

            Assert.True(project.SaveProject(projectPath));
            Assert.False(File.Exists(shadowSaves.GetSnapshotPath(project.Model.Id)));
        }
        finally
        {
            await shadowSaves.DisposeAsync();
            await workspaceStates.DisposeAsync();
            if (Directory.Exists(tempDirectory))
                Directory.Delete(tempDirectory, recursive: true);
        }
    }

    [Fact]
    public void MalformedProjectJsonThrowsUserFacingException()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"CodeVisor-{Guid.NewGuid():N}.cvproj");
        try
        {
            File.WriteAllText(tempPath, "{ definitely-not-json");
            ProjectFileException exception = Assert.Throws<ProjectFileException>(
                () => CodeVisorProjectStore.Load(tempPath));
            Assert.Contains("JSON", exception.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    [Fact]
    public void UnsupportedProjectSchemaThrowsUserFacingException()
    {
        string tempPath = Path.Combine(Path.GetTempPath(), $"CodeVisor-{Guid.NewGuid():N}.cvproj");
        try
        {
            File.WriteAllText(tempPath, """{"SchemaVersion":999,"Name":"Old","Types":[]}""");
            ProjectFileException exception = Assert.Throws<ProjectFileException>(
                () => CodeVisorProjectStore.Load(tempPath));
            Assert.Contains("schema version", exception.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    [Fact]
    public void SpineLayoutSeparatesExecutionAndDataNodes()
    {
        MethodGraph graph = MethodGraph.Create("Execute", TypeRef.Void);
        GraphNode entry = graph.Entry;
        GraphNode ifNode = GraphNode.IfBranch();
        GraphNode trueReturn = GraphNode.Return(false);
        GraphNode falseReturn = GraphNode.Return(false);
        GraphNode literal = GraphNode.Literal(TypeRef.Bool, "true");

        graph.AddNode(ifNode);
        graph.AddNode(trueReturn);
        graph.AddNode(falseReturn);
        graph.AddNode(literal);

        graph.TryConnect(entry.GetPort(EntryPayload.ExecOut).Id,
            ifNode.GetPort(IfBranchPayload.ExecIn).Id, out _);
        graph.TryConnect(ifNode.GetPort(IfBranchPayload.True).Id,
            trueReturn.GetPort(ReturnPayload.ExecIn).Id, out _);
        graph.TryConnect(ifNode.GetPort(IfBranchPayload.False).Id,
            falseReturn.GetPort(ReturnPayload.ExecIn).Id, out _);
        graph.TryConnect(literal.GetPort(LiteralPayload.Value).Id,
            ifNode.GetPort(IfBranchPayload.Condition).Id, out _);

        IReadOnlyDictionary<Guid, (float X, float Y)> layout = graph.CalculateSpineLayout();

        Assert.Equal(layout[entry.Id].X + 340f, layout[ifNode.Id].X);
        Assert.NotEqual(layout[trueReturn.Id].Y, layout[falseReturn.Id].Y);
        Assert.True(Math.Abs(layout[literal.Id].X - layout[ifNode.Id].X) >= 240f);
        Assert.True(Math.Abs(layout[literal.Id].Y - layout[ifNode.Id].Y) >= 40f);
    }

    [Fact]
    public void ProjectViewModelTracksProjectAndGraphEditsAsDirty()
    {
        ScriptProject project = new() { Name = "DirtyTracking" };
        TypeDefinition type = new() { Name = "DirtyType" };
        type.AddMethod(MethodGraph.Create("Execute", TypeRef.Void));
        project.AddType(type);

        ProjectViewModel viewModel = new(project);
        Assert.False(viewModel.IsDirty);

        viewModel.ProjectName = "RenamedProject";
        Assert.True(viewModel.IsDirty);

        viewModel.IsDirty = false;
        MethodCanvasViewModel canvas = Assert.IsType<MethodCanvasViewModel>(viewModel.Canvas);
        canvas.SetNodeCreationLocation(new Avalonia.Point(120, 140));
        Assert.False(viewModel.IsDirty);

        canvas.AddLiteralNodeCommand.Execute("int");
        Assert.True(viewModel.IsDirty);

        viewModel.IsDirty = false;
        canvas.AddNullLiteralNodeCommand.Execute(null);
        Assert.True(viewModel.IsDirty);

        viewModel.IsDirty = false;
        NodeViewModel entryNode = Assert.Single(canvas.Nodes, node => node.Model.Payload is EntryPayload);
        entryNode.Location = new Avalonia.Point(180, 220);
        Assert.False(viewModel.IsDirty);
        Assert.Equal(
            new WorkspacePoint(180, 220),
            viewModel.WorkspaceState.Methods[viewModel.SelectedMethod!.Id]
                .NodePositions[entryNode.Model.Id]);
    }

    [Theory]
    [InlineData("int", "0")]
    [InlineData("float", "0f")]
    [InlineData("bool", "false")]
    [InlineData("string", "\"\"")]
    public void LiteralNodeCreationUsesSharedDefaults(string typeName, string expectedLiteral)
    {
        ScriptProject project = new();
        TypeDefinition type = new() { Name = "LiteralDefaults" };
        MethodGraph method = MethodGraph.Create("Execute", TypeRef.Void);
        type.AddMethod(method);
        project.AddType(type);
        ProjectViewModel viewModel = new(project);

        viewModel.Canvas!.AddLiteralNodeCommand.Execute(typeName);

        GraphNode node = Assert.Single(method.Nodes, candidate => candidate.Payload is LiteralPayload);
        LiteralPayload payload = Assert.IsType<LiteralPayload>(node.Payload);
        Assert.Equal(typeName, payload.Type.Name);
        Assert.NotNull(payload.Type.ClrTypeIdentity);
        Assert.Equal(expectedLiteral, payload.RawLiteral);
    }

    [Fact]
    public void LiteralNodeCreationRejectsUnsupportedTypes()
    {
        ScriptProject project = new();
        TypeDefinition type = new() { Name = "InvalidLiteral" };
        MethodGraph method = MethodGraph.Create("Execute", TypeRef.Void);
        type.AddMethod(method);
        project.AddType(type);
        ProjectViewModel viewModel = new(project);

        viewModel.Canvas!.AddLiteralNodeCommand.Execute("decimal");

        Assert.DoesNotContain(method.Nodes, node => node.Payload is LiteralPayload);
        Assert.Contains("does not have a supported literal default", viewModel.Canvas.StatusMessage);
    }

    [Fact]
    public void TypeRenameUpdatesOnlyReferencesResolvedInItsNamespace()
    {
        ScriptProject project = new();
        TypeDefinition renamedType = new() { Name = "Shared", Namespace = "Old" };
        renamedType.AddMethod(MethodGraph.Create("Execute", TypeRef.Void));

        TypeDefinition sameNamespaceConsumer = new() { Name = "OldConsumer", Namespace = "Old" };
        MemberDefinition unqualifiedMember = sameNamespaceConsumer.AddMember(
            MemberKind.Field,
            "Unqualified");
        unqualifiedMember.Type = new TypeRef("Shared");
        MethodGraph sameNamespaceMethod = MethodGraph.Create("Use", TypeRef.Void);
        GraphNode sameNamespaceTypeReference = GraphNode.TypeReference(new TypeRef("Shared"));
        sameNamespaceMethod.AddNode(sameNamespaceTypeReference);
        sameNamespaceConsumer.AddMethod(sameNamespaceMethod);

        TypeDefinition otherNamespaceConsumer = new() { Name = "OtherConsumer", Namespace = "Other" };
        MemberDefinition unrelatedMember = otherNamespaceConsumer.AddMember(
            MemberKind.Field,
            "Unrelated");
        unrelatedMember.Type = new TypeRef("Shared");
        MethodGraph otherNamespaceMethod = MethodGraph.Create("Use", TypeRef.Void);
        GraphNode unrelatedTypeReference = GraphNode.TypeReference(new TypeRef("Shared"));
        otherNamespaceMethod.AddNode(unrelatedTypeReference);
        otherNamespaceConsumer.AddMethod(otherNamespaceMethod);

        TypeDefinition qualifiedConsumer = new() { Name = "QualifiedConsumer", Namespace = "Other" };
        MemberDefinition qualifiedMember = qualifiedConsumer.AddMember(
            MemberKind.Field,
            "Qualified");
        qualifiedMember.Type = new TypeRef("Old.Shared");
        MemberDefinition identityMember = qualifiedConsumer.AddMember(
            MemberKind.Field,
            "ByIdentity");
        identityMember.Type = new TypeRef("Legacy.Spelling", renamedType.Id);
        MemberDefinition otherIdentityMember = qualifiedConsumer.AddMember(
            MemberKind.Field,
            "OtherIdentity");
        otherIdentityMember.Type = new TypeRef("Old.Shared", Guid.NewGuid());

        project.AddType(renamedType);
        project.AddType(sameNamespaceConsumer);
        project.AddType(otherNamespaceConsumer);
        project.AddType(qualifiedConsumer);
        ProjectViewModel viewModel = new(project);

        viewModel.SelectedTypeName = "Renamed";
        viewModel.SelectedTypeNamespace = "New";
        viewModel.SaveTypeCommand.Execute(null);

        Assert.Equal("New.Renamed", unqualifiedMember.Type.Name);
        Assert.Equal(renamedType.Id, unqualifiedMember.Type.ProjectTypeId);
        TypeRef renamedNodeType = Assert.IsType<TypeReferencePayload>(
            sameNamespaceTypeReference.Payload).Type;
        Assert.Equal("New.Renamed", renamedNodeType.Name);
        Assert.Equal(renamedType.Id, renamedNodeType.ProjectTypeId);
        Assert.Equal(new TypeRef("Shared"), unrelatedMember.Type);
        Assert.Equal(new TypeRef("Shared"),
            Assert.IsType<TypeReferencePayload>(unrelatedTypeReference.Payload).Type);
        Assert.Equal("New.Renamed", qualifiedMember.Type.Name);
        Assert.Equal(renamedType.Id, qualifiedMember.Type.ProjectTypeId);
        Assert.Equal("New.Renamed", identityMember.Type.Name);
        Assert.Equal(renamedType.Id, identityMember.Type.ProjectTypeId);
        Assert.Equal("Old.Shared", otherIdentityMember.Type.Name);
        Assert.NotEqual(renamedType.Id, otherIdentityMember.Type.ProjectTypeId);
    }

    [Fact]
    public void ImportsCharacterDamageSource()
    {
        const string source = """
            using System;
            using System.Collections.Generic;
            using System.Linq;

            namespace MyRpgSim;

            public class Character
            {
                public int Health = 100;

                public bool TakeDamage(int damage)
                {
                    if ((damage > 0))
                    {
                        this.Health = (this.Health - damage);
                        return true;
                    }
                    return false;
                }
            }
            """;

        ProjectionResult result = CSharpProjector.ProjectFromSource(source, "MyRpgSim");

        Assert.True(result.Succeeded);
        Assert.NotNull(result.Project);
        Assert.Contains(result.Project!.Types, type => type.Name == "Character");
        Assert.Contains(
            result.Project.Types.Single(type => type.Name == "Character").Methods,
            method => method.Name == "TakeDamage");

        ProjectViewModel projectView = new(result.Project);
        Assert.NotNull(projectView.SelectedMethod);
        projectView.SelectedMethod = projectView.SelectedMethod!;
        Assert.NotNull(projectView.Canvas);
        projectView.Canvas.AddInvokeMethodNodeCommand.Execute(null);
        Assert.Contains(projectView.Canvas.Nodes,
            node => node.Model.Payload is InvokeMethodPayload);
    }

    private static class Common
    {
        public static void RuntimeCall()
        {
        }
    }
}
