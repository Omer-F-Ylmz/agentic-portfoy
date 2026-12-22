using System.Security.Claims;
using Esnaf.Core;
using Esnaf.Knowledge;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Esnaf.Web.Pages.Admin;

public sealed class LoginModel(IOptions<EsnafWebOptions> options) : PageModel
{
    [BindProperty] public string Username { get; set; } = "";
    [BindProperty] public string Password { get; set; } = "";
    public bool Failed { get; private set; }

    public void OnGet(int? hata) => Failed = hata == 1;

    public async Task<IActionResult> OnPostAsync()
    {
        var o = options.Value;
        var userOk = string.Equals(Username, o.AdminUser, StringComparison.Ordinal);
        var passOk = PasswordHash.Verify(Password, o.AdminPasswordHash);
        if (!(userOk && passOk)) return RedirectToPage("/Admin/Login", new { hata = 1 });
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, Username), new Claim(ClaimTypes.Role, "owner")], CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
        return Redirect("/admin");
    }
}

public sealed class LogoutModel : PageModel
{
    public IActionResult OnGet() => Redirect("/admin");

    public async Task<IActionResult> OnPostAsync()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return Redirect("/admin/login");
    }
}

public sealed record AppointmentRow(int Id, string At, string Until, string Service, string Staff, string Customer, string Phone, string Code);

public sealed record BookDay(string Date, string Weekday, string? Near, IReadOnlyList<AppointmentRow> Rows);

public sealed class IndexModel(Func<EsnafDb> dbFactory, TimeProvider time) : PageModel
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");
    private static readonly System.Globalization.CultureInfo Tr = new("tr-TR");
    public IReadOnlyList<BookDay> Days { get; private set; } = [];
    public IReadOnlyList<Handoff> Handoffs { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct)
    {
        await using var db = dbFactory();
        var now = time.GetUtcNow();
        var until = now.AddDays(14);
        var list = await db.Appointments.AsNoTracking().Include(a => a.Service).Include(a => a.Staff).Include(a => a.Customer)
            .Where(a => a.Status == AppointmentStatus.Booked && a.StartUtc >= now && a.StartUtc < until)
            .ToListAsync(ct);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Zone).DateTime);
        Days = list.OrderBy(a => a.StartUtc).GroupBy(a => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(a.StartUtc, Zone).DateTime)).Select(g => new BookDay(
            g.Key.ToString("d MMMM", Tr), g.Key.ToString("dddd", Tr), (g.Key.DayNumber - today.DayNumber) switch { 0 => "bugün", 1 => "yarın", _ => null },
            [.. g.Select(a => new AppointmentRow(a.Id, Clock(a.StartUtc), Clock(a.EndUtc), a.Service!.Name, a.Staff!.Name, a.ContactName ?? a.Customer!.Name, a.Customer!.Phone, a.Code))])).ToList();
        var handoffs = await db.Handoffs.AsNoTracking().Where(h => h.ResolvedAtUtc == null).ToListAsync(ct);
        Handoffs = handoffs.OrderByDescending(h => h.CreatedAtUtc).ToList();
    }

    public async Task<IActionResult> OnPostResolveAsync(int id, CancellationToken ct)
    {
        await using var db = dbFactory();
        var h = await db.Handoffs.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (h is null) return NotFound();
        h.ResolvedAtUtc = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostCancelAsync(int id, CancellationToken ct)
    {
        await using var db = dbFactory();
        var a = await db.Appointments.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        a.Status = AppointmentStatus.Cancelled;
        a.CancelledAtUtc = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return RedirectToPage();
    }

    private static string Clock(DateTimeOffset utc) => TimeZoneInfo.ConvertTime(utc, Zone).ToString("HH:mm", Tr);

    /// <summary>"0555 111 22 33": how the number is written on paper.</summary>
    public static string Spoken(string? e164) => e164 is ['+', '9', '0', ..] && e164.Length == 13 ? $"0{e164[3..6]} {e164[6..9]} {e164[9..11]} {e164[11..]}" : e164 ?? "";

    public static string When(DateTimeOffset utc) => TimeZoneInfo.ConvertTime(utc, Zone).ToString("dd MMM HH:mm", Tr);
}

public sealed class PrivacyModel(PrivacyService privacy, Func<EsnafDb> dbFactory) : PageModel
{
    [BindProperty] public string Phone { get; set; } = "";
    public string? Message { get; private set; }

    public void OnGet() { }

    public async Task<IActionResult> OnPostEraseAsync(CancellationToken ct)
    {
        await using var db = dbFactory();
        var businessId = await db.Businesses.OrderBy(b => b.Id).Select(b => b.Id).FirstAsync(ct);
        var r = await privacy.EraseCustomerAsync(businessId, Phone, ct);
        Message = r.Found
            ? $"Kişisel veriler silindi. İptal edilen gelecek randevu: {r.CancelledAppointments}, temizlenen devir kaydı: {r.ClearedHandoffs}."
            : "Bu telefonla kayıt bulunamadı.";
        return Page();
    }

    public async Task<IActionResult> OnPostPurgeAsync(CancellationToken ct)
    {
        var n = await privacy.PurgeExpiredAsync(ct: ct);
        Message = $"Saklama süresi dolan {n} müşteri anonimleştirildi.";
        return Page();
    }
}

public sealed partial class DocsModel(KnowledgeService knowledge) : PageModel
{
    public IReadOnlyList<(string Source, int Chunks, int Suspicious)> Sources { get; private set; } = [];
    public string? Message { get; private set; }
    public bool IsError { get; private set; }

    public void OnGet() => Sources = knowledge.Sources();

    public async Task<IActionResult> OnPostUploadAsync(IFormFile? file, CancellationToken ct)
    {
        if (file is null || file.Length == 0) return Fail("Dosya seçilmedi.");
        if (file.Length > DocumentLoader.MaxFileBytes) return Fail("Dosya 5 MB sınırını aşıyor.");
        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (!DocumentLoader.Extensions.Contains(ext)) return Fail("Yalnız .md, .txt ve .pdf yüklenebilir.");
        var baseName = Chunker.Slug(Path.GetFileNameWithoutExtension(Path.GetFileName(file.FileName.Replace('\\', '/'))));
        var dir = Path.Combine(Path.GetTempPath(), "esnaf-upload-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, baseName + ext);
        try
        {
            await using (var fs = System.IO.File.Create(path)) await file.CopyToAsync(fs, ct);
            if (ext == ".pdf" && !await IsPdfAsync(path, ct)) return Fail("Dosya geçerli bir PDF değil.");
            var count = knowledge.Ingest(DocumentLoader.Load(path));
            Message = $"{baseName + ext} yüklendi ({count} parça).";
        }
        catch (InvalidDataException ex)
        {
            return Fail(ex.Message);
        }
        catch (Exception ex) when (ex is IOException or FormatException or InvalidOperationException or ArgumentException or UglyToad.PdfPig.Core.PdfDocumentFormatException)
        {
            return Fail("Belge okunamadı.");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
        Sources = knowledge.Sources();
        return Page();
    }

    public IActionResult OnPostDelete(string source)
    {
        if (knowledge.Sources().Any(s => s.Source == source)) knowledge.Remove(source);
        return RedirectToPage();
    }

    private PageResult Fail(string message)
    {
        Message = message;
        IsError = true;
        Sources = knowledge.Sources();
        Response.StatusCode = StatusCodes.Status400BadRequest;
        return Page();
    }

    private static async Task<bool> IsPdfAsync(string path, CancellationToken ct)
    {
        var head = new byte[5];
        await using var fs = System.IO.File.OpenRead(path);
        return await fs.ReadAsync(head, ct) == 5 && head.AsSpan().SequenceEqual("%PDF-"u8);
    }

}
