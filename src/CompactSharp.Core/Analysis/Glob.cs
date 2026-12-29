using System.Text;
using System.Text.RegularExpressions;

namespace CompactSharp.Core.Analysis;

/// <summary>
/// Converts shell-style glob patterns into anchored, case-insensitive regexes.
/// Supports <c>*</c>, <c>?</c>, character classes <c>[...]</c> and brace alternation <c>{a,b,c}</c>.
/// </summary>
public static class Glob
{
    public static Regex ToRegex(string pattern)
    {
        var sb = new StringBuilder("^");
        int i = 0;
        while (i < pattern.Length)
        {
            char c = pattern[i];
            switch (c)
            {
                case '*':
                    sb.Append(".*");
                    break;
                case '?':
                    sb.Append('.');
                    break;
                case '[':
                    // Copy the character class verbatim up to the closing ']'.
                    int close = pattern.IndexOf(']', i + 1);
                    if (close < 0)
                    {
                        sb.Append("\\[");
                    }
                    else
                    {
                        sb.Append(pattern, i, close - i + 1);
                        i = close;
                    }

                    break;
                case '{':
                    int end = pattern.IndexOf('}', i + 1);
                    if (end < 0)
                    {
                        sb.Append("\\{");
                    }
                    else
                    {
                        string[] parts = pattern[(i + 1)..end].Split(',');
                        sb.Append("(?:")
                          .Append(string.Join('|', parts.Select(Regex.Escape)))
                          .Append(')');
                        i = end;
                    }

                    break;
                default:
                    sb.Append(Regex.Escape(c.ToString()));
                    break;
            }

            i++;
        }

        sb.Append('$');
        return new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);
    }
}
