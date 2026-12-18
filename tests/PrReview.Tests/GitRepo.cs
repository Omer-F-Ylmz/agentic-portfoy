using System.Diagnostics;
using System.Text;

namespace PrReview.Tests;

internal sealed class GitRepo : IDisposable
{
    public GitRepo()
    {
        Root = Path.Combine(Path.GetTempPath(), "prr-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(Root);
        Git("init", "-q");
        Git("config", "user.email", "t@example.com");
        Git("config", "user.name", "Test");
        Git("config", "core.autocrlf", "false");
        Git("config", "core.quotepath", "true");
        Git("config", "core.filemode", "false");
        Directory.CreateDirectory(Path.Combine(Root, ".git", "no-hooks"));
        Git("config", "core.hooksPath", ".git/no-hooks");
        Git("config", "commit.gpgsign", "false");
    }

    public string Root { get; }

    public void Write(string path, string text) => WriteBytes(path, new UTF8Encoding(false).GetBytes(text));

    public void WriteBytes(string path, byte[] bytes)
    {
        var full = Path.Combine(Root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, bytes);
    }

    public void Commit(string message = "c")
    {
        Git("add", "-A");
        Git("commit", "-q", "--allow-empty", "-m", message);
    }

    public string Diff(params string[] extra)
    {
        Git("add", "-A");
        return Git(["diff", "--cached", "--no-color", "--no-ext-diff", "-M", .. extra]);
    }

    public string Git(params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = Root,
            RedirectStandardOutput = true,
            RedirectStandardInput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = new UTF8Encoding(false),
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        using var p = Process.Start(psi)!;
        p.StandardInput.Close();
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(60_000))
        {
            p.Kill(true);
            throw new TimeoutException($"git {string.Join(' ', args)} zaman aşımı");
        }
        if (p.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)}: {stderr.Result}");
        return stdout.Result;
    }

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
                File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(Root, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
