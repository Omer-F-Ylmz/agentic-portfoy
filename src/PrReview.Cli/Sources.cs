using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PrReview.Core;

namespace PrReview.Cli;

public sealed record PrRef(string Owner, string Repo, int Number);

public static partial class Sources
{
    public static PrRef? ParsePr(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var m = PrPattern().Match(text.Trim());
        if (!m.Success || !int.TryParse(m.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture, out var n) || n <= 0 || m.Groups["r"].Value is "." or "..") return null;
        return new PrRef(m.Groups["o"].Value, m.Groups["r"].Value, n);
    }

    public static bool IsSafeRef(string reference) =>
        !string.IsNullOrWhiteSpace(reference) && reference.Length <= 200 && SafeRef().IsMatch(reference) && !reference.StartsWith('-');

    public static async Task<(int Code, string Out, string Err)> RunAsync(string exe, string cwd, IEnumerable<string> args, string? stdin = null, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(ChildProcess.Find(exe))
        {
            WorkingDirectory = cwd,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            StandardOutputEncoding = new UTF8Encoding(false),
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        using var p = Process.Start(psi) ?? throw new InvalidOperationException(exe + " başlatılamadı");
        if (stdin is not null) await p.StandardInput.WriteAsync(stdin.AsMemory(), ct).ConfigureAwait(false);
        p.StandardInput.Close();
        var o = p.StandardOutput.ReadToEndAsync(ct);
        var e = p.StandardError.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct).ConfigureAwait(false);
        return (p.ExitCode, await o.ConfigureAwait(false), await e.ConfigureAwait(false));
    }

    /// <summary>Checks out <paramref name="baseRef"/> into a temporary worktree and returns it with the diff base...head.</summary>
    public static async Task<(string Worktree, string Patch)> FromRefsAsync(string repo, string baseRef, string headRef, CancellationToken ct = default)
    {
        if (!IsSafeRef(baseRef) || !IsSafeRef(headRef)) throw new ArgumentException("Geçersiz git referansı.");
        var mergeBase = await RunAsync("git", repo, ["merge-base", baseRef, headRef], ct: ct).ConfigureAwait(false);
        if (mergeBase.Code != 0) throw new InvalidOperationException("git merge-base: " + mergeBase.Err.Trim());
        var mb = mergeBase.Out.Trim();
        var diff = await RunAsync("git", repo, ["-c", "core.quotepath=true", "diff", "--no-color", "--no-ext-diff", "--no-textconv", "-M", mb, headRef], ct: ct).ConfigureAwait(false);
        if (diff.Code != 0) throw new InvalidOperationException("git diff: " + diff.Err.Trim());
        var worktree = Path.Combine(Path.GetTempPath(), "prr-wt-" + Guid.NewGuid().ToString("N")[..10]);
        var add = await RunAsync("git", repo, ["-c", "core.hooksPath=", "worktree", "add", "--detach", worktree, mb], ct: ct).ConfigureAwait(false);
        if (add.Code != 0) throw new InvalidOperationException("git worktree add: " + add.Err.Trim());
        return (worktree, diff.Out);
    }

    public static async Task RemoveWorktreeAsync(string repo, string worktree)
    {
        await RunAsync("git", repo, ["worktree", "remove", "--force", worktree]).ConfigureAwait(false);
        for (var attempt = 0; attempt < 5 && Directory.Exists(worktree); attempt++)
        {
            try
            {
                Directory.Delete(worktree, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                await Task.Delay(400 * (attempt + 1)).ConfigureAwait(false);
            }
        }
        await RunAsync("git", repo, ["worktree", "prune"]).ConfigureAwait(false);
    }

    /// <summary>Fetches a GitHub pull request into the local clone with gh, then behaves like FromRefsAsync.</summary>
    public static async Task<(string Worktree, string Patch, string HeadSha, string Title, string Body)> FromPullRequestAsync(string repo, PrRef pr, CancellationToken ct = default)
    {
        var view = await RunAsync("gh", repo, ["pr", "view", pr.Number.ToString(System.Globalization.CultureInfo.InvariantCulture), "--repo", $"{pr.Owner}/{pr.Repo}",
            "--json", "baseRefName,headRefOid,title,body"], ct: ct).ConfigureAwait(false);
        if (view.Code != 0) throw new InvalidOperationException("gh pr view: " + view.Err.Trim());
        using var doc = JsonDocument.Parse(view.Out);
        var baseRef = doc.RootElement.GetProperty("baseRefName").GetString()!;
        var headSha = doc.RootElement.GetProperty("headRefOid").GetString()!;
        var title = doc.RootElement.GetProperty("title").GetString() ?? "";
        var body = doc.RootElement.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
        if (!IsSafeRef(baseRef) || !IsSafeRef(headSha)) throw new InvalidOperationException("Beklenmeyen referans adı.");
        var url = $"https://github.com/{pr.Owner}/{pr.Repo}.git";
        foreach (var spec in new[] { $"+refs/heads/{baseRef}:refs/prr/base", $"+refs/pull/{pr.Number}/head:refs/prr/head" })
        {
            var fetch = await RunAsync("git", repo, ["fetch", "--no-tags", "--quiet", url, spec], ct: ct).ConfigureAwait(false);
            if (fetch.Code != 0) throw new InvalidOperationException("git fetch: " + fetch.Err.Trim());
        }
        var (wt, patch) = await FromRefsAsync(repo, "refs/prr/base", "refs/prr/head", ct).ConfigureAwait(false);
        return (wt, patch, headSha, title, body);
    }

    public static async Task PostReviewAsync(string repo, PrRef pr, string payloadJson, CancellationToken ct = default)
    {
        var r = await RunAsync("gh", repo, ["api", "--method", "POST", $"repos/{pr.Owner}/{pr.Repo}/pulls/{pr.Number}/reviews", "--input", "-"], payloadJson, ct).ConfigureAwait(false);
        if (r.Code != 0) throw new InvalidOperationException("gh api: " + r.Err.Trim());
    }

    [GeneratedRegex(@"^(?<o>[A-Za-z0-9][A-Za-z0-9-]{0,38})/(?<r>[A-Za-z0-9._-]{1,100})#(?<n>\d{1,9})$", RegexOptions.CultureInvariant)]
    private static partial Regex PrPattern();

    [GeneratedRegex(@"^[A-Za-z0-9._/@{}^~-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeRef();
}
