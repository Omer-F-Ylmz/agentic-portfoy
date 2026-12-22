using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Omer.Web;

/// <summary>
/// Forwarded addresses are believed only when they come from a proxy the operator has named, as single addresses or as
/// networks ("10.0.0.5, 172.18.0.0/16"). This file is compiled into every web project of the repository.
/// </summary>
internal sealed class ReverseProxy
{
    private readonly string _variable;
    private readonly List<IPAddress> _addresses = [];
    private readonly List<System.Net.IPNetwork> _networks = [];

    private ReverseProxy(string variable) => _variable = variable;

    public bool IsKnown => _addresses.Count + _networks.Count > 0;

    public static ReverseProxy Read(IConfiguration configuration, string variable)
    {
        var proxy = new ReverseProxy(variable);
        foreach (var part in (configuration[variable] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (IPAddress.TryParse(part, out var ip)) proxy._addresses.Add(ip);
            else if (System.Net.IPNetwork.TryParse(part, out var network)) proxy._networks.Add(network);
            else throw new InvalidOperationException($"{variable} okunamadı: '{part}'. Örnek: 10.0.0.5, 172.18.0.0/16");
        }
        return proxy;
    }

    public void AddTo(IServiceCollection services) => services.Configure<ForwardedHeadersOptions>(o =>
    {
        o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        o.KnownIPNetworks.Clear();
        o.KnownProxies.Clear();
        _addresses.ForEach(o.KnownProxies.Add);
        _networks.ForEach(o.KnownIPNetworks.Add);
        o.ForwardLimit = 1;
    });

    /// <param name="cookies">
    /// True for an application with cookies. Then "https" is believed from anyone: it decides only whether the visitor's own
    /// cookies are marked Secure, so a lie harms nobody else, and a forgotten setting does not weaken the cookies.
    /// </param>
    public void UseIn(WebApplication app, bool cookies)
    {
        if (IsKnown)
        {
            app.UseForwardedHeaders();
            return;
        }
        var said = 0;
        app.Use((context, next) =>
        {
            if (context.Request.Headers.ContainsKey("X-Forwarded-For") && Interlocked.Exchange(ref said, 1) == 0)
                app.Logger.LogWarning("X-Forwarded-For başlıklı istek geldi ama {Variable} tanımlı değil. Uygulama bir ters vekilin arkasındaysa bütün ziyaretçiler tek adres sayılıyor ve hız sınırını paylaşıyor; vekilin adresini tanımlayın.", _variable);
            if (cookies && string.Equals(context.Request.Headers["X-Forwarded-Proto"], "https", StringComparison.OrdinalIgnoreCase)) context.Request.Scheme = "https";
            return next(context);
        });
    }
}
