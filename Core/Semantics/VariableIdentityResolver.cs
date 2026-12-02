using CodeVisor.Core.Model;

namespace CodeVisor.Core.Semantics;

public static class VariableIdentityResolver
{
    public static void BindUnambiguousReferences(MethodGraph method)
    {
        foreach (GraphNode node in method.Nodes)
        {
            if (node.Payload is not IReferencedVariablePayload reference ||
                reference.VariableId is not null)
                continue;

            Guid? variableId = Resolve(method, reference.VariableName);
            if (variableId is { } id)
                method.ReplaceNodePayload(node.Id, reference.WithVariableId(id));
        }
    }

    public static Guid? Resolve(MethodGraph method, string variableName)
    {
        Guid[] matches =
        [
            .. method.Parameters
                .Where(parameter => parameter.Name == variableName)
                .Select(parameter => parameter.Id)
                .Concat(method.Nodes
                    .Select(node => node.Payload)
                    .OfType<IDeclaredVariablePayload>()
                    .Where(declaration => declaration.DeclaredVariableName == variableName)
                    .Select(declaration => declaration.VariableId)
                    .OfType<Guid>())
                .Distinct()
        ];
        return matches.Length == 1 ? matches[0] : null;
    }
}
