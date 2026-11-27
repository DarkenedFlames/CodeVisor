using System.Globalization;
using Microsoft.CodeAnalysis.CSharp;

namespace CodeVisor.Core.Model;

public static class LiteralValue
{
    public static bool TryFormat(TypeRef type, string value, out string rawLiteral)
    {
        rawLiteral = string.Empty;
        if (type == TypeRef.Int)
        {
            if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                return false;
            rawLiteral = parsed.ToString(CultureInfo.InvariantCulture);
            return true;
        }
        if (type == TypeRef.Float)
        {
            if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed) ||
                !float.IsFinite(parsed))
                return false;
            rawLiteral = parsed.ToString("R", CultureInfo.InvariantCulture) + "f";
            return true;
        }
        if (type == TypeRef.Bool)
        {
            if (!bool.TryParse(value, out bool parsed))
                return false;
            rawLiteral = parsed ? "true" : "false";
            return true;
        }
        if (type == TypeRef.String)
        {
            rawLiteral = SymbolDisplay.FormatLiteral(value, quote: true);
            return true;
        }

        ExpressionSyntax expression = SyntaxFactory.ParseExpression(value);
        if (expression.IsMissing || expression.ContainsDiagnostics)
            return false;
        rawLiteral = value;
        return true;
    }
}
