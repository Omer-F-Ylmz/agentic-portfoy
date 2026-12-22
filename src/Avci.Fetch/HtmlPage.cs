using System.Text.Json;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using Avci.Core;

namespace Avci.Fetch;

public sealed record PageLink(Uri Url, string Text, string? Rel);

/// <summary>Parsed view of a fetched page used by the detectors. Script text is kept as data, never executed.</summary>
public sealed class HtmlPage
{
    private static readonly HtmlParser Parser = new(new HtmlParserOptions { IsScripting = false, IsNotConsumingCharacterReferences = false });

    private HtmlPage(PageSnapshot snapshot, IHtmlDocument document)
    {
        Snapshot = snapshot;
        Document = document;
        Base = snapshot.FinalUrl;
        if (document.QuerySelector("base[href]")?.GetAttribute("href") is { } b && Uri.TryCreate(snapshot.FinalUrl, b, out var bu) && bu.Scheme is "http" or "https")
            Base = bu;
        Title = document.Title?.Trim() ?? "";
        Lang = document.DocumentElement.GetAttribute("lang")?.Trim() ?? "";
        Links = [.. document.QuerySelectorAll("a[href], area[href]")
            .Select(a => Resolve(a.GetAttribute("href")!) is { } u ? new PageLink(u, Squash(ShortText(a, 500)), a.GetAttribute("rel")) : null)
            .OfType<PageLink>()
            .Take(MaxLinks)];
        Embeds = [.. EmbeddedUrls(document).Take(1000)];
        ScriptSources = [.. document.QuerySelectorAll("script[src]").Select(s => Resolve(s.GetAttribute("src")!)).OfType<Uri>().Take(500)];
        InlineScripts = [.. document.QuerySelectorAll("script:not([src])")
            .Where(s => !(s.GetAttribute("type") ?? "").Contains("json", StringComparison.OrdinalIgnoreCase))
            .Select(s => s.TextContent)
            .Where(t => t.Length > 0)
            .Select(t => t.Length > 100_000 ? t[..100_000] : t)
            .Take(200)];
        var data = ParseJsonLd(document).ToList();
        JsonLd = [.. data.Where(d => d.Root is not null).Select(d => d.Root!.Value)];
        BrokenJsonLd = data.Count(d => !d.Valid);
        VisibleText = TextOf(document.Body);
    }

    private const int MaxText = 200_000;
    private const int MaxLinks = 5000;

    /// <summary>More links than are kept: a link missing from <see cref="Links"/> may still be on the page.</summary>
    public bool LinksCut => Links.Count >= MaxLinks;

    /// <summary>
    /// Text of an element, read no further than a label needs. Elements can be nested thousands deep, and reading the whole
    /// subtree of each one would cost quadratic time.
    /// </summary>
    public static string ShortText(INode root, int maxChars, int maxNodes = 2000)
    {
        ArgumentNullException.ThrowIfNull(root);
        var sb = new System.Text.StringBuilder();
        foreach (var node in Walk(root, maxNodes))
        {
            if (node is IText t) sb.Append(t.Data);
            if (sb.Length > maxChars) return sb.ToString(0, maxChars);
        }
        return sb.ToString();
    }

    /// <summary>Descendants in document order without recursion, at most <paramref name="maxNodes"/> of them.</summary>
    public static IEnumerable<INode> Walk(INode root, int maxNodes = int.MaxValue, Func<INode, bool>? enter = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        var node = root.FirstChild;
        for (var n = 0; node is not null && n < maxNodes; n++)
        {
            yield return node;
            var next = enter is null || enter(node) ? node.FirstChild : null;
            while (next is null && node is not null && node != root)
            {
                next = node.NextSibling;
                if (next is null) node = node.Parent;
            }
            node = next;
        }
    }

    private static readonly HashSet<string> NotShown = new(StringComparer.OrdinalIgnoreCase) { "script", "style", "noscript", "template", "svg" };

    /// <summary>Text a visitor sees, in one pass over the tree. Asking every text node for its ancestors is quadratic on deeply nested markup.</summary>
    private static string TextOf(INode? root)
    {
        if (root is null) return "";
        var sb = new System.Text.StringBuilder();
        foreach (var node in Walk(root, enter: n => n is not IElement e || !NotShown.Contains(e.LocalName)))
        {
            if (node is IText t) sb.Append(' ').Append(t.Data);
            if (sb.Length > MaxText * 4) break;
        }
        var text = Squash(sb.ToString());
        return text.Length > MaxText ? text[..MaxText] : text;
    }

    public PageSnapshot Snapshot { get; }

    public IHtmlDocument Document { get; }

    public Uri Base { get; }

    public string Title { get; }

    public string Lang { get; }

    public IReadOnlyList<PageLink> Links { get; }

    /// <summary>URLs that are not anchors but still point somewhere: iframes, embeds, form actions, data-href and onclick targets.</summary>
    public IReadOnlyList<PageLink> Embeds { get; }

    public IReadOnlyList<Uri> ScriptSources { get; }

    public IReadOnlyList<string> InlineScripts { get; }

    /// <summary>Read leniently: a trailing comma does not hide what the owner wanted to say.</summary>
    public IReadOnlyList<JsonElement> JsonLd { get; }

    /// <summary>Blocks that are not valid JSON. A search engine does not read them, but the site is not without structured data either.</summary>
    public int BrokenJsonLd { get; }

    public string VisibleText { get; }

    public static HtmlPage Parse(PageSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new HtmlPage(snapshot, Parser.ParseDocument(snapshot.Html));
    }

    public string? Meta(string name) =>
        Document.QuerySelectorAll("meta")
            .Where(m => string.Equals(m.GetAttribute("name") ?? m.GetAttribute("property"), name, StringComparison.OrdinalIgnoreCase))
            .Select(m => m.GetAttribute("content")?.Trim())
            .FirstOrDefault(c => !string.IsNullOrEmpty(c));

    private IEnumerable<PageLink> EmbeddedUrls(IHtmlDocument doc)
    {
        foreach (var e in doc.QuerySelectorAll("iframe[src], iframe[data-src], embed[src], object[data], form[action], [data-href], [onclick]"))
        {
            var label = Squash((e.GetAttribute("title") ?? "") + " " + (e.GetAttribute("aria-label") ?? "") + " " + ShortText(e, 400));
            foreach (var raw in new[] { e.GetAttribute("src"), e.GetAttribute("data-src"), e.GetAttribute("data"), e.GetAttribute("action"), e.GetAttribute("data-href") })
                if (!string.IsNullOrWhiteSpace(raw) && Resolve(raw) is { } u) yield return new PageLink(u, label.Length > 200 ? label[..200] : label, e.LocalName);
            if (e.GetAttribute("onclick") is { } click)
                foreach (System.Text.RegularExpressions.Match m in OnclickUrl.Matches(click))
                    if (Resolve(m.Value) is { } u) yield return new PageLink(u, label.Length > 200 ? label[..200] : label, "onclick");
        }
    }

    private static readonly System.Text.RegularExpressions.Regex OnclickUrl = new(@"(?:https?:)?//[^\s'""\\)]+|(?:tel|mailto|whatsapp):[^\s'""\\)]+", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    public Uri? Resolve(string href)
    {
        if (string.IsNullOrWhiteSpace(href)) return null;
        var h = href.Trim();
        if (h.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) || h.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return null;
        return Uri.TryCreate(Base, h, out var u) ? u : null;
    }

    /// <summary>Outer HTML of the first element matching the selector, shortened for use as evidence.</summary>
    public string? Snippet(string selector, int max = 240)
    {
        IElement? e;
        try
        {
            e = Document.QuerySelector(selector);
        }
        catch (DomException)
        {
            return null;
        }
        if (e is null) return null;
        var html = Squash(e.OuterHtml);
        return html.Length > max ? html[..max] + "…" : html;
    }

    private static IEnumerable<(JsonElement? Root, bool Valid)> ParseJsonLd(IHtmlDocument doc)
    {
        foreach (var s in doc.QuerySelectorAll("script[type='application/ld+json']").Take(50))
        {
            if (string.IsNullOrWhiteSpace(s.TextContent)) continue;
            var strict = TryParse(s.TextContent, new JsonDocumentOptions { MaxDepth = 32 });
            yield return (strict ?? TryParse(s.TextContent, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 32 }), strict is not null);
        }
    }

    private static JsonElement? TryParse(string text, JsonDocumentOptions options)
    {
        try
        {
            using var d = JsonDocument.Parse(text, options);
            return d.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string Squash(string s)
    {
        var sb = new System.Text.StringBuilder(Math.Min(s.Length, 4096));
        var space = false;
        foreach (var c in s)
        {
            if (char.IsWhiteSpace(c))
            {
                space = sb.Length > 0;
                continue;
            }
            if (space) sb.Append(' ');
            space = false;
            sb.Append(c);
        }
        return sb.ToString();
    }
}
