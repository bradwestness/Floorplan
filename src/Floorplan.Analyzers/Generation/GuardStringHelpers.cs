using System.Text;

namespace Floorplan.Analyzers.Generation;

/// <summary>
/// Emits private static helper methods for VerifiedMark Core v0.2 string character-class predicates
/// inside generated <c>*Guards</c> classes when referenced by <c>- Given</c> clauses.
/// </summary>
internal static class GuardStringHelpers
{
    public static void Emit(StringBuilder sb)
    {
        sb.AppendLine();
        sb.AppendLine("    private static bool __FpIsAscii(string value)");
        sb.AppendLine("    {");
        sb.AppendLine("        for (int i = 0; i < value.Length; i++)");
        sb.AppendLine("        {");
        sb.AppendLine("            if (value[i] > '\\u007F') return false;");
        sb.AppendLine("        }");
        sb.AppendLine("        return true;");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    private static bool __FpIsAsciiPrintable(string value)");
        sb.AppendLine("    {");
        sb.AppendLine("        for (int i = 0; i < value.Length; i++)");
        sb.AppendLine("        {");
        sb.AppendLine("            if (value[i] < '\\u0020' || value[i] > '\\u007E') return false;");
        sb.AppendLine("        }");
        sb.AppendLine("        return true;");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    private static bool __FpIsAsciiAlphanumeric(string value)");
        sb.AppendLine("    {");
        sb.AppendLine("        for (int i = 0; i < value.Length; i++)");
        sb.AppendLine("        {");
        sb.AppendLine("            char c = value[i];");
        sb.AppendLine("            if (!((c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z'))) return false;");
        sb.AppendLine("        }");
        sb.AppendLine("        return true;");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    private static bool __FpHasControlChars(string value)");
        sb.AppendLine("    {");
        sb.AppendLine("        for (int i = 0; i < value.Length; i++)");
        sb.AppendLine("        {");
        sb.AppendLine("            char c = value[i];");
        sb.AppendLine("            if (c <= '\\u001F' || c == '\\u007F') return true;");
        sb.AppendLine("        }");
        sb.AppendLine("        return false;");
        sb.AppendLine("    }");
    }
}
