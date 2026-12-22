using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Nobetci.Core;
using Omer.AgentKit;

namespace Nobetci.Web.Pages.Panel;

public abstract class PanelPage(NobetciStore store, SiteContext site) : PageModel
{
    protected NobetciStore Store { get; } = store;

    protected SiteContext CurrentSite { get; } = site;

    protected int SiteId => CurrentSite.Id;

    protected string UserName => User.Identity?.Name ?? throw new InvalidOperationException("Panel sayfası oturumsuz açılamaz.");

    protected PanelRole Role => User.IsInRole(nameof(PanelRole.Manager)) ? PanelRole.Manager : PanelRole.Auditor;

    /// <summary>An auditor sees everything and approves; only a manager changes records.</summary>
    public bool CanEdit => Role == PanelRole.Manager;

    /// <summary>One place for every button: role check, broken form, business error, result message, and a redirect so a refresh does not repeat it.</summary>
    protected async Task<IActionResult> ActAsync(string back, Func<Task<string>> work, bool managerOnly = true)
    {
        if (managerOnly && !CanEdit) TempData["Hata"] = "Bu işlemi yalnız yönetici yapabilir.";
        else if (!ModelState.IsValid) TempData["Hata"] = "Formda okunamayan bir değer var; işlem yapılmadı.";
        else
        {
            try
            {
                TempData["Ok"] = await work();
            }
            catch (NobetciException ex)
            {
                TempData["Hata"] = ex.Message;
            }
            catch (DbUpdateException)
            {
                TempData["Hata"] = "Kayıt bu arada değişmiş; işlem yapılmadı. Sayfadaki son duruma bakıp yeniden deneyin.";
            }
        }
        return LocalRedirect(back);
    }

    protected static Money ReadMoney(string? text)
    {
        try
        {
            if (TrNumber.TryParse((text ?? "").Trim(), out var lira)) return Money.FromLira(lira);
        }
        catch (FormatException)
        {
        }
        throw new NobetciException(TrNumber.IsAmbiguous(text) ? TrNumber.Problem(text) : "Tutar okunamadı. Örnek: 1.250,00");
    }

    public static string Who(string actor) => actor switch { ProposalService.Agent => "Nöbetçi", "sistem" => "sistem", "sakin" => "sakin", _ => actor };

    public static string Day(DateTimeOffset utc) => Deadlines.ToLocal(utc).ToString("dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    public static string Day(DateOnly d) => d.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture);
}

public static class UploadedText
{
    private static readonly UTF8Encoding Strict = new(false, throwOnInvalidBytes: true);

    /// <summary>Banks save CSV as UTF-8 or as Windows-1254. Anything with zero bytes is a spreadsheet file, not text.</summary>
    public static string Decode(byte[] bytes)
    {
        if (bytes is [0xFF, 0xFE, ..]) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.AsSpan().Contains((byte)0) || bytes is [(byte)'P', (byte)'K', ..] or [0xD0, 0xCF, ..]) throw new NobetciException("Bu dosya CSV değil. Ekstreyi bankanızdan CSV olarak indirin ya da Excel'de CSV olarak kaydedin.");
        try
        {
            return Strict.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(1254)!.GetString(bytes);
        }
    }
}
