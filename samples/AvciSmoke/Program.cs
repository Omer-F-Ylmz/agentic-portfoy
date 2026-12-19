using Avci.Fetch;

var urls = args.Length > 0 ? args : ["https://omerfyilmaz.com", "https://example.com", "http://169.254.169.254/"];
using var fetcher = new PoliteFetcher();
foreach (var url in urls)
{
    var r = await fetcher.FetchAsync(url);
    Console.WriteLine($"{url} -> {r.Failure} status={r.Page?.Status} final={r.Page?.FinalUrl} bytes={r.Page?.Bytes} redirects={r.Page?.Redirects.Count} {r.Detail}");
    if (!r.Ok) continue;
    var p = HtmlPage.Parse(r.Page!);
    Console.WriteLine($"  title='{p.Title}' lang={p.Lang} links={p.Links.Count} scripts={p.ScriptSources.Count} jsonld={p.JsonLd.Count} text={p.VisibleText.Length} ms={r.Page!.Elapsed.TotalMilliseconds:0}");
}
Console.WriteLine("istek=" + fetcher.RequestsMade);
