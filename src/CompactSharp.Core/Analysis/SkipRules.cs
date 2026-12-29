using System.Text.RegularExpressions;

namespace CompactSharp.Core.Analysis;

/// <summary>
/// A set of glob patterns that decide which paths to exclude entirely (system locations) and
/// which files to treat as already-compressed. Path patterns (those containing a directory
/// separator) match against the full path; the rest match against the file name.
/// </summary>
public sealed class SkipRules
{
    private readonly Regex[] _pathExcludes;
    private readonly Regex[] _incompressible;

    private SkipRules(Regex[] pathExcludes, Regex[] incompressible)
    {
        _pathExcludes = pathExcludes;
        _incompressible = incompressible;
    }

    /// <summary>Builds rules from a flat list of glob patterns, classifying each automatically.</summary>
    public static SkipRules FromPatterns(IEnumerable<string> patterns)
    {
        var pathExcludes = new List<Regex>();
        var incompressible = new List<Regex>();
        foreach (string raw in patterns)
        {
            string pattern = raw.Trim();
            if (pattern.Length == 0)
            {
                continue;
            }

            if (pattern.Contains('\\') || pattern.Contains(":\\"))
            {
                pathExcludes.Add(Glob.ToRegex(pattern));
            }
            else
            {
                incompressible.Add(Glob.ToRegex(pattern));
            }
        }

        return new SkipRules([.. pathExcludes], [.. incompressible]);
    }

    /// <summary>Rules that exclude nothing — used when the user disables skipping.</summary>
    public static SkipRules None { get; } = new([], []);

    /// <summary>True if the path lives under an excluded (e.g. system) location and must not be touched.</summary>
    public bool IsPathExcluded(string fullPath)
    {
        foreach (Regex r in _pathExcludes)
        {
            if (r.IsMatch(fullPath))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True if the file name matches an already-compressed extension pattern.</summary>
    public bool IsIncompressible(string fileName)
    {
        foreach (Regex r in _incompressible)
        {
            if (r.IsMatch(fileName))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Rules that always apply path exclusions but ignore the extension skip list.</summary>
    public SkipRules PathExcludesOnly() => new(_pathExcludes, []);

    /// <summary>The default patterns: protected system paths plus common already-compressed formats.</summary>
    public static IReadOnlyList<string> DefaultPatterns { get; } =
    [
        // Protected system locations — never compress these.
        @"*:\Windows*",
        @"*:\System Volume Information*",
        @"*:\$*",

        // Already-compressed or churn-heavy files. Matching is case-insensitive (Windows paths
        // are), so a single lowercase entry covers .JPG, .Mp4, etc.
        "*.7z", "*.aac", "*.arw", "*.avi", "*.avif", "*.ba",
        "*.{bik,bk2,bnk,pc_binkvid}", "*.br", "*.bz2", "*.cab", "*.dl_", "*.docx",
        "*.flac", "*.flv", "*.gif", "*.gz", "*.jpeg", "*.jpg",
        "*.log", "*.lz4", "*.lzma", "*.lzx", "*.m[24]v", "*.m4a", "*.mkv",
        "*.mp[234]", "*.mpeg", "*.mpg", "*.ogg", "*.onepkg", "*.opus",
        "*.png", "*.pptx", "*.rar", "*.upk", "*.vob", "*.vs[st]x", "*.wem",
        "*.webm", "*.wm[afv]", "*.xap", "*.xnb", "*.xlsx", "*.xz", "*.zst", "*.zstd",
    ];

    /// <summary>The default rule set.</summary>
    public static SkipRules Default { get; } = FromPatterns(DefaultPatterns);
}
