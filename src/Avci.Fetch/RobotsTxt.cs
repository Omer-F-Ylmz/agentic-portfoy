using System.Globalization;
using System.Text;

namespace Avci.Fetch;

/// <summary>robots.txt rules for one user agent (RFC 9309): longest match wins, Allow wins ties, * and $ supported.</summary>
public sealed class RobotsTxt
{
    public const int MaxRules = 1000;
    public const int MaxPatternLength = 512;

    private readonly List<(string Pattern, bool Allow)> _rules;

    private RobotsTxt(List<(string, bool)> rules, TimeSpan? crawlDelay)
    {
        _rules = rules;
        CrawlDelay = crawlDelay;
    }

    public static RobotsTxt AllowAll { get; } = new([], null);

    public static RobotsTxt DisallowAll { get; } = new([("/", false)], null);

    public TimeSpan? CrawlDelay { get; }

    private sealed class Group
    {
        public List<string> Agents { get; } = [];
        public List<(string, bool)> Rules { get; } = [];
        public TimeSpan? Delay { get; set; }
    }

    public static RobotsTxt Parse(string text, string productToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentException.ThrowIfNullOrWhiteSpace(productToken);
        var token = productToken.ToLowerInvariant();
        var groups = new List<Group>();
        Group? current = null;
        var lastWasAgent = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw;
            var hash = line.IndexOf('#', StringComparison.Ordinal);
            if (hash >= 0) line = line[..hash];
            line = line.Trim();
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0) continue;
            var key = line[..colon].Trim().ToLowerInvariant();
            var value = line[(colon + 1)..].Trim();
            if (key == "user-agent")
            {
                if (current is null || !lastWasAgent)
                {
                    current = new Group();
                    groups.Add(current);
                }
                current.Agents.Add(value.ToLowerInvariant());
                lastWasAgent = true;
                continue;
            }
            lastWasAgent = false;
            if (current is null) continue;
            if (key is "allow" or "disallow")
            {
                if (value.Length > 0 && value.Length <= MaxPatternLength && current.Rules.Count < MaxRules)
                    current.Rules.Add((value, key == "allow"));
            }
            else if (key == "crawl-delay" && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && s is >= 0 and <= 60)
            {
                current.Delay ??= TimeSpan.FromSeconds(s);
            }
        }
        var matched = groups.Where(g => g.Agents.Any(a => a != "*" && a.Length > 0 && token.StartsWith(a, StringComparison.Ordinal))).ToList();
        if (matched.Count == 0) matched = groups.Where(g => g.Agents.Contains("*")).ToList();
        return new RobotsTxt([.. matched.SelectMany(g => g.Rules).Take(MaxRules)], matched.Select(g => g.Delay).FirstOrDefault(d => d is not null));
    }

    public bool IsAllowed(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        var path = Normalize(url.PathAndQuery);
        if (path.Equals("/robots.txt", StringComparison.Ordinal)) return true;
        var best = -1;
        var allow = true;
        foreach (var (pattern, isAllow) in _rules)
        {
            if (!Matches(pattern, path)) continue;
            var len = pattern.Length;
            if (len > best || (len == best && isAllow))
            {
                best = len;
                allow = isAllow;
            }
        }
        return allow;
    }

    /// <summary>Prefix match with * wildcards and optional $ anchor, linear-time greedy algorithm.</summary>
    internal static bool Matches(string pattern, string path)
    {
        var anchored = pattern.EndsWith('$');
        var p = Normalize(anchored ? pattern[..^1] : pattern);
        if (!anchored) p += "*";
        var s = path;
        int pi = 0, si = 0, star = -1, mark = 0;
        while (si < s.Length)
        {
            if (pi < p.Length && p[pi] != '*' && p[pi] == s[si])
            {
                pi++;
                si++;
            }
            else if (pi < p.Length && p[pi] == '*')
            {
                star = pi++;
                mark = si;
            }
            else if (star >= 0)
            {
                pi = star + 1;
                si = ++mark;
            }
            else return false;
        }
        while (pi < p.Length && p[pi] == '*') pi++;
        return pi == p.Length;
    }

    private static string Normalize(string s)
    {
        var sb = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] == '%' && i + 2 < s.Length && Uri.IsHexDigit(s[i + 1]) && Uri.IsHexDigit(s[i + 2]))
            {
                sb.Append('%').Append(char.ToUpperInvariant(s[i + 1])).Append(char.ToUpperInvariant(s[i + 2]));
                i += 2;
            }
            else if (s[i] > 127)
            {
                foreach (var b in Encoding.UTF8.GetBytes(s[i].ToString())) sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
            else sb.Append(s[i]);
        }
        return sb.ToString();
    }
}
