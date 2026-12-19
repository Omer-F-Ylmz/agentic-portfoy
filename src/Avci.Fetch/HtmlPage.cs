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
            .Select(a => (Href: a.GetAttribute("href")!, Text: Squash(a.TextContent), Rel: a.GetAttribute("rel")))
            .Select(x => Resolve(x.Href) is { } u ? new PageLink(u, x.Text, x.Rel) : null)
            .OfType<PageLink>()
            .Take(2000)];
        Embeds = [.. EmbeddedUrls(document).Take(1000)];
        ScriptSources = [.. document.QuerySelectorAll("script[src]").Select(s => Resolve(s.GetAttribute("src")!)).OfType<Uri>().Take(500)];
        InlineScripts = [.. document.QuerySelectorAll("script:not([src])")
            .Where(s => s.GetAttribute("type") is null or "" or "text/javascript" or "module" or "application/javascript")
            .Select(s => s.TextContent)
            .Where(t => t.Length > 0)
            .Select(t => t.Length > 100_000 ? t[..100_000] : t)
            .Take(200)];
        JsonLd = [.. ParseJsonLd(document)];
        VisibleText = Squash(string.Join(' ', document.Body?.Descendants<IText>()
            .Where(t => t.ParentElement?.Closest("script, style, noscript, template, svg") is null)
            .Select(t => t.Data) ?? []));
        if (VisibleText.Length > 200_000) VisibleText = VisibleText[..200_000];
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

    public IReadOnlyList<JsonElement> JsonLd { get; }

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
            var label = Squash((e.GetAttribute("title") ?? "") + " " + (e.GetAttribute("aria-label") ?? "") + " " + e.TextContent);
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

    private static IEnumerable<JsonElement> ParseJsonLd(IHtmlDocument doc)
    {
        foreach (var s in doc.QuerySelectorAll("script[type='application/ld+json']").Take(50))
        {
            JsonElement root;
            try
            {
                using var d = JsonDocument.Parse(s.TextContent, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 32 });
                root = d.RootElement.Clone();
            }
            catch (JsonException)
            {
                continue;
            }
            yield return root;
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
