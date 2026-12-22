using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TrBiz.Core;

namespace TrBiz.Mcp;

public static class ServerInfo
{
    public static readonly ModelContextProtocol.Protocol.Implementation Implementation = new() { Name = "trbiz-mcp", Version = typeof(ServerInfo).Assembly.GetName().Version!.ToString(3), Title = "TrBiz — Türkiye iş verisi" };
}

public static class ServiceRegistration
{
    /// <summary>
    /// An amount or a date that cannot be read is an answer for the caller. The library would log each one as an unhandled
    /// exception, and among thousands of those nobody would see a real failure.
    /// </summary>
    public static IMcpServerBuilder AnswerMistakes(this IMcpServerBuilder server) =>
        server.WithRequestFilters(f => f.AddCallToolFilter(next => async (context, ct) =>
        {
            try
            {
                return await next(context, ct);
            }
            catch (McpException ex) when (ex is not McpProtocolException)
            {
                return Refuse(ex.Message);
            }
            catch (ArgumentException ex) when (ex.ParamName == "arguments")
            {
                var missing = System.Text.RegularExpressions.Regex.Match(ex.Message, @"required parameter '(\w+)'");
                return Refuse(missing.Success ? $"'{missing.Groups[1].Value}' alanı zorunlu." : "Araca verilen alanlar okunamadı.");
            }
            catch (System.Text.Json.JsonException)
            {
                return Refuse("Bir alanın türü yanlış: tutar, tarih ve kimlik numarası metin olarak yazılır.");
            }
        }));

    private static CallToolResult Refuse(string text) => new() { IsError = true, Content = [new TextContentBlock { Text = text }] };

    public static IServiceCollection AddTrBizCore(this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ITcmbClient>(sp => new TcmbClient(
            new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(10) }),
            sp.GetRequiredService<TimeProvider>()));
        return services;
    }
}
