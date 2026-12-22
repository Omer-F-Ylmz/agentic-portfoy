using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace PrReview.Core;

public sealed record ProcessResult(int ExitCode, bool TimedOut, string Output, TimeSpan Elapsed);

/// <summary>Finding and starting other programs without letting the reviewed repository choose what runs or what it can see.</summary>
public static partial class ChildProcess
{
    /// <summary>
    /// Full path of a program from PATH. Starting it by bare name would let the operating system look in the current folder
    /// first, and the current folder is often a checkout of the pull request, which could bring its own <c>git.exe</c>.
    /// </summary>
    public static string Find(string name, string? path = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        var file = OperatingSystem.IsWindows() ? name + ".exe" : name;
        foreach (var entry in (path ?? Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var dir = entry.Trim('"');
            if (!Path.IsPathFullyQualified(dir)) continue;
            var full = Path.Combine(dir, file);
            if (File.Exists(full)) return full;
        }
        throw new InvalidOperationException($"{name} PATH içinde bulunamadı.");
    }

    /// <summary>
    /// Environment for a build or test of code that is not ours: a list of what .NET needs. A list of what to hide always
    /// misses something (SSH_AUTH_SOCK, DATABASE_URL, feed passwords inside JSON).
    /// </summary>
    public static IReadOnlyDictionary<string, string> SafeEnvironment()
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
            if (Allowed().IsMatch((string)e.Key)) env[(string)e.Key] = (string?)e.Value ?? "";
        env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        env["DOTNET_NOLOGO"] = "1";
        env["MSBUILDDISABLENODEREUSE"] = "1";
        env["DOTNET_CLI_UI_LANGUAGE"] = "en";
        return env;
    }

    /// <summary>Runs dotnet with <see cref="SafeEnvironment"/>; on timeout the whole process tree is killed.</summary>
    public static async Task<ProcessResult> DotnetAsync(string workingDirectory, IEnumerable<string> args, TimeSpan timeout, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        var psi = new ProcessStartInfo(Find("dotnet"))
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment.Clear();
        foreach (var (k, v) in SafeEnvironment()) psi.Environment[k] = v;
        var sw = Stopwatch.StartNew();
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("dotnet başlatılamadı");
        p.StandardInput.Close();
        var output = new StringBuilder();
        var pumps = Task.WhenAll(PumpAsync(p.StandardOutput, output), PumpAsync(p.StandardError, output));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        var timedOut = false;
        try
        {
            await p.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Kill(p);
            if (ct.IsCancellationRequested) throw;
            timedOut = true;
            await p.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }
        try
        {
            await pumps.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // A grandchild that outlived its parent still holds the pipe; what was read so far is enough.
        }
        string text;
        lock (output) text = output.ToString();
        return new ProcessResult(timedOut ? -1 : p.ExitCode, timedOut, text, sw.Elapsed);
    }

    private const int MaxOutput = 200_000;

    private static void Kill(Process p)
    {
        try
        {
            p.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException)
        {
        }
    }

    private static async Task PumpAsync(StreamReader reader, StringBuilder sink)
    {
        var buffer = new char[4096];
        int n;
        while ((n = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            lock (sink)
            {
                sink.Append(buffer, 0, n);
                if (sink.Length > MaxOutput) sink.Remove(0, sink.Length - MaxOutput);
            }
    }

    [GeneratedRegex("""
        ^(?:PATH|PATHEXT|HOME|HOMEDRIVE|HOMEPATH|USERPROFILE|USER|USERNAME|LOGNAME|APPDATA|LOCALAPPDATA|PROGRAMDATA|ALLUSERSPROFILE|PUBLIC
        |PROGRAMFILES(?:\(X86\))?|PROGRAMW6432|COMMONPROGRAMFILES(?:\(X86\))?|COMMONPROGRAMW6432|SYSTEMROOT|SYSTEMDRIVE|WINDIR|COMSPEC|OS
        |TEMP|TMP|TMPDIR|NUMBER_OF_PROCESSORS|PROCESSOR_[A-Z0-9]+|LANG|LC_[A-Z]+|TZ|SSL_CERT_FILE|SSL_CERT_DIR|XDG_[A-Z]+_HOME
        |DOTNET_ROOT(?:_[A-Z0-9]+|\(X86\))?|DOTNET_CLI_HOME|DOTNET_INSTALL_DIR|DOTNET_ROLL_FORWARD|DOTNET_SYSTEM_GLOBALIZATION_INVARIANT
        |NUGET_PACKAGES|NUGET_HTTP_CACHE_PATH|NUGET_SCRATCH)$
        """, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Allowed();
}
