using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Avci.Tests;

public sealed record FixtureRoute(int Status = 200, string ContentType = "text/html; charset=utf-8", string Body = "", byte[]? Bytes = null,
    IReadOnlyDictionary<string, string>? Headers = null, TimeSpan? Delay = null, bool CutShort = false);

/// <summary>Real Kestrel server on 127.0.0.1 with scripted routes, for end-to-end fetcher tests.</summary>
public sealed class FixtureServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly ConcurrentDictionary<string, FixtureRoute> _routes = new(StringComparer.Ordinal);

    public ConcurrentQueue<(string Path, DateTime At, string? UserAgent)> Hits { get; } = new();

    private FixtureServer(WebApplication app) => _app = app;

    public Uri BaseUrl { get; private set; } = null!;

    public static async Task<FixtureServer> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        var server = new FixtureServer(app);
        app.Run(server.HandleAsync);
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        server.BaseUrl = new Uri(address.Replace("[::]", "127.0.0.1", StringComparison.Ordinal) + "/");
        return server;
    }

    public FixtureServer Route(string path, FixtureRoute route)
    {
        _routes[path] = route;
        return this;
    }

    public FixtureServer Html(string path, string html) => Route(path, new FixtureRoute(Body: html));

    public Uri Url(string path) => new(BaseUrl, path.TrimStart('/'));

    public int HitCount(string path) => Hits.Count(h => h.Path == path);

    private async Task HandleAsync(HttpContext ctx)
    {
        var path = ctx.Request.Path.Value + ctx.Request.QueryString.Value;
        Hits.Enqueue((path, DateTime.UtcNow, ctx.Request.Headers.UserAgent.ToString()));
        if (!_routes.TryGetValue(path, out var r) && !_routes.TryGetValue(ctx.Request.Path.Value ?? "", out r))
        {
            ctx.Response.StatusCode = 404;
            ctx.Response.ContentType = "text/html";
            await ctx.Response.WriteAsync("<html><body>yok</body></html>");
            return;
        }
        if (r.Delay is { } d) await Task.Delay(d, ctx.RequestAborted);
        ctx.Response.StatusCode = r.Status;
        ctx.Response.ContentType = r.ContentType;
        if (r.Headers is not null)
            foreach (var (k, v) in r.Headers) ctx.Response.Headers[k] = v;
        if (r.CutShort)
        {
            ctx.Response.ContentLength = 100_000;
            await ctx.Response.WriteAsync(r.Body, ctx.RequestAborted);
            await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
            ctx.Abort();
            return;
        }
        if (r.Bytes is not null) await ctx.Response.Body.WriteAsync(r.Bytes, ctx.RequestAborted);
        else await ctx.Response.WriteAsync(r.Body, ctx.RequestAborted);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
