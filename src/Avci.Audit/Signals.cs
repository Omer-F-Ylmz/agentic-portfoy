using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Avci.Core;
using Avci.Fetch;

namespace Avci.Audit;

/// <summary>A named pattern that, when found, is proof of presence. The matched text becomes the evidence.</summary>
public sealed record Signature(string Name, Regex Pattern);

internal static partial class Signals
{
    public static Evidence Absence(HtmlPage page, string what) => new(EvidenceKind.Absence, page.Snapshot.FinalUrl.ToString(), what);

    public static string Excerpt(string text, int index, int length, int pad = 40)
    {
        var start = Math.Max(0, index - pad);
        var end = Math.Min(text.Length, index + length + pad);
        var s = HtmlPage.Squash(text[start..end]);
        return s.Length > 200 ? s[..200] + "…" : s;
    }

    /// <summary>
    /// Searches code only: script URLs, inline scripts, link and embed URLs, every attribute value and noscript markup.
    /// Visible prose is never searched, so a blog post that mentions "GTM-500X" or "Ticimax" is not taken as proof.
    /// </summary>
    public static (Signature Sig, Evidence Ev)? FindInCode(IEnumerable<HtmlPage> pages, IReadOnlyList<Signature> signatures)
    {
        foreach (var page in pages)
        {
            var url = page.Snapshot.FinalUrl.ToString();
            var attributes = CodeHaystack(page);
            foreach (var sig in signatures)
            {
                foreach (var src in page.ScriptSources)
                    if (sig.Pattern.IsMatch(src.ToString())) return (sig, new Evidence(EvidenceKind.Request, url, sig.Name + ": " + Trim(src.ToString())));
                foreach (var inline in page.InlineScripts)
                    if (sig.Pattern.Match(inline) is { Success: true } m) return (sig, new Evidence(EvidenceKind.Text, url, sig.Name + ": " + Excerpt(inline, m.Index, m.Length)));
                foreach (var link in page.Links.Concat(page.Embeds))
                    if (sig.Pattern.IsMatch(link.Url.ToString())) return (sig, new Evidence(EvidenceKind.Url, url, sig.Name + ": " + Trim(link.Url.ToString())));
                if (sig.Pattern.Match(attributes) is { Success: true } h)
                    return (sig, new Evidence(EvidenceKind.Text, url, sig.Name + ": " + Excerpt(attributes, h.Index, h.Length)));
            }
        }
        return null;
    }

    /// <summary>Code search over the pages, then over the requests a rendering browser made (an analytics beacon is proof even when no tag is left in the DOM).</summary>
    public static (Signature Sig, Evidence Ev)? FindInCode(AuditInput input, IReadOnlyList<Signature> signatures)
    {
        if (FindInCode(input.Pages, signatures) is { } hit) return hit;
        if (input.Requests is not { Count: > 0 } requests) return null;
        var url = input.Home.Snapshot.FinalUrl.ToString();
        foreach (var sig in signatures)
            foreach (var r in requests)
                if (sig.Pattern.IsMatch(r.ToString())) return (sig, new Evidence(EvidenceKind.Request, url, sig.Name + " (çizilmiş sayfa isteği): " + Trim(r.ToString())));
        return null;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<HtmlPage, string> Haystacks = [];

    private static string CodeHaystack(HtmlPage page) => Haystacks.GetValue(page, p =>
    {
        var sb = new System.Text.StringBuilder();
        foreach (var e in p.Document.All)
        {
            foreach (var a in e.Attributes) sb.Append(a.Name).Append('=').Append(a.Value).Append('\n');
            if (e.LocalName == "noscript") sb.Append(e.InnerHtml).Append('\n');
            if (e.LocalName == "script" && e.GetAttribute("type") is { } t && t.Contains("json", StringComparison.OrdinalIgnoreCase)) sb.Append(e.TextContent).Append('\n');
            if (sb.Length > 2_000_000) break;
        }
        return sb.ToString();
    });

    public static (PageLink Link, HtmlPage Page)? FindLink(IEnumerable<HtmlPage> pages, Func<PageLink, bool> predicate)
    {
        foreach (var page in pages)
            foreach (var link in page.Links.Concat(page.Embeds))
                if (predicate(link)) return (link, page);
        return null;
    }

    /// <summary>Lower-cases with Turkish rules and strips Turkish diacritics so ASCII patterns match "İ", "I", "ş"... Length is preserved.</summary>
    public static string Fold(string text)
    {
        var tr = CultureInfo.GetCultureInfo("tr-TR");
        var chars = new char[text.Length];
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i] == 'I' ? 'i' : char.ToLower(text[i], tr);
            chars[i] = c switch
            {
                'ç' => 'c', 'ğ' => 'g', 'ı' => 'i', 'ö' => 'o', 'ş' => 's', 'ü' => 'u', 'â' => 'a', 'î' => 'i', 'û' => 'u', '\u0307' => ' ',
                _ => c,
            };
        }
        return new string(chars);
    }

    /// <summary>What a visitor perceives as the element's label: text, image alt, aria-label, title, value and the link path.</summary>
    public static string Label(IElement e, int maxChars = 4000, int maxNodes = 2000)
    {
        var parts = new List<string> { HtmlPage.ShortText(e, maxChars, maxNodes), e.GetAttribute("aria-label") ?? "", e.GetAttribute("title") ?? "", e.GetAttribute("value") ?? "" };
        var inside = HtmlPage.Walk(e, maxNodes).OfType<IElement>().ToList();
        parts.AddRange(inside.Where(i => i.LocalName == "img").Select(i => i.GetAttribute("alt") ?? ""));
        parts.AddRange(inside.Select(i => i.GetAttribute("aria-label")).OfType<string>());
        if (e.GetAttribute("href") is { } href && !href.StartsWith('#')) parts.Add(Uri.UnescapeDataString(href.Split('?')[0]).Replace('-', ' ').Replace('_', ' ').Replace('/', ' '));
        return HtmlPage.Squash(string.Join(' ', parts));
    }

    public static Evidence LinkEvidence(HtmlPage page, PageLink link, string label) =>
        new(EvidenceKind.Url, page.Snapshot.FinalUrl.ToString(), $"{label}: {Trim(link.Url.ToString())}" + (link.Text.Length > 0 ? $" \"{Trim(link.Text, 60)}\"" : ""));

    public static string Trim(string s, int max = 160) => s.Length > max ? s[..max] + "…" : s;

    public static bool HostIs(Uri u, params string[] hosts) =>
        hosts.Any(h => u.Host.Equals(h, StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase));

    public static IEnumerable<JsonElement> JsonLdNodes(HtmlPage page)
    {
        foreach (var root in page.JsonLd)
            foreach (var n in Flatten(root, 0)) yield return n;
    }

    private static IEnumerable<JsonElement> Flatten(JsonElement e, int depth)
    {
        if (depth > 8) yield break;
        if (e.ValueKind == JsonValueKind.Array)
        {
            foreach (var x in e.EnumerateArray().Take(200))
                foreach (var y in Flatten(x, depth + 1)) yield return y;
        }
        else if (e.ValueKind == JsonValueKind.Object)
        {
            yield return e;
            foreach (var p in e.EnumerateObject().Take(200))
                if (p.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                    foreach (var y in Flatten(p.Value, depth + 1)) yield return y;
        }
    }

    public static IEnumerable<string> Types(JsonElement node)
    {
        if (!node.TryGetProperty("@type", out var t)) yield break;
        if (t.ValueKind == JsonValueKind.String) yield return t.GetString()!;
        else if (t.ValueKind == JsonValueKind.Array)
            foreach (var x in t.EnumerateArray())
                if (x.ValueKind == JsonValueKind.String) yield return x.GetString()!;
    }

    /// <summary>Neither text nor anything to click, fill in or look at.</summary>
    public static bool IsBlank(HtmlPage page) => page.VisibleText.Length < 30 && page.Links.Count == 0 && page.Document.QuerySelector("img, picture, video, iframe, object, embed, form, input") is null;

    /// <summary>A shell page whose content is drawn by JavaScript: almost no text but an app mount point or a bundle.</summary>
    public static bool LooksClientRendered(HtmlPage page)
    {
        if (page.VisibleText.Length >= 400) return false;
        var mount = page.Document.QuerySelector("#root, #app, #__next, #__nuxt, #___gatsby, [data-reactroot], app-root, #svelte") is IElement m
                    && HtmlPage.Squash(HtmlPage.ShortText(m, 2000)).Length < 200;
        var noscript = page.Document.QuerySelectorAll("noscript").Any(n => JsWarning().IsMatch(n.TextContent));
        var bundles = page.ScriptSources.Count(s => s.AbsolutePath.EndsWith(".js", StringComparison.OrdinalIgnoreCase)) >= 1;
        return mount || noscript || (bundles && page.VisibleText.Length < 120);
    }

    [GeneratedRegex(@"javascript|js'?yi|etkinle[sş]tir", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex JsWarning();

    public static Regex Rx(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(250));
}
