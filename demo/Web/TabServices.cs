using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Tarayici;

/// <summary>The usual lifetime waits for Ctrl+C, which a tab does not have.</summary>
internal sealed class TabLifetime : IHostLifetime
{
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>
/// The runtime in a browser has no AES. Cookies and form tokens are therefore signed here and not encrypted: they never leave the
/// tab, and the only person who could read them is the visitor they belong to.
/// </summary>
internal sealed class TabProtection(byte[] key) : IDataProtector
{
    public TabProtection() : this(RandomNumberGenerator.GetBytes(32)) { }

    public IDataProtector CreateProtector(string purpose) => new TabProtection(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(purpose)));

    public byte[] Protect(byte[] plaintext) => [.. HMACSHA256.HashData(key, plaintext), .. plaintext];

    public byte[] Unprotect(byte[] protectedData)
    {
        if (protectedData.Length < 32) throw new CryptographicException("İmza yok.");
        var text = protectedData[32..];
        return CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(key, text), protectedData.AsSpan(0, 32)) ? text : throw new CryptographicException("İmza tutmuyor.");
    }
}

/// <summary>The console logger writes from a thread of its own, and a tab has one thread.</summary>
internal sealed class TabLogger : ILoggerProvider, ILogger
{
    public ILogger CreateLogger(string categoryName) => this;

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (IsEnabled(logLevel)) Console.Error.WriteLine(formatter(state, exception) + (exception is null ? "" : "\n" + exception));
    }

    public void Dispose() { }
}
