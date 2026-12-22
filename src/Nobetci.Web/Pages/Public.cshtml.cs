using System.Data.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Nobetci.Core;

namespace Nobetci.Web.Pages;

public sealed class IndexModel(NobetciStore store, OrderService orders, AttemptGuard guard, SiteContext site, Watch watch, ILogger<IndexModel> log) : PageModel
{
    [BindProperty] public string? Block { get; set; }
    [BindProperty] public int No { get; set; }
    [BindProperty] public string? Code { get; set; }
    [BindProperty] public string? Message { get; set; }

    public IReadOnlyList<string> Blocks { get; private set; } = [];
    public string? Error { get; private set; }
    public IntakeResult? Done { get; private set; }

    public Task OnGetAsync(CancellationToken ct) => LoadAsync(ct);

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        await LoadAsync(ct);
        var text = (Message ?? "").Trim();
        var emergency = EmergencyRules.Check(text);
        if (text.Length is < 3 or > Limits.MessageChars)
        {
            Error = text.Length < 3 ? "Ne olduğunu birkaç kelimeyle yazın." : $"Mesaj en çok {Limits.MessageChars} karakter olabilir.";
            return Page();
        }
        var block = (Block ?? "").Trim().ToUpperInvariant();
        if (block.Length > 3) block = "?";
        var subject = $"daire:{block}:{No}|{ClientAddress.Key(HttpContext.Connection.RemoteIpAddress)}";
        Unit? unit;
        await using (var db = store.Read()) unit = await db.Units.AsNoTracking().SingleOrDefaultAsync(u => u.SiteId == site.Id && u.Block == block && u.No == No, ct);
        var locked = guard.IsLocked(subject);
        if (locked || !SecretHash.Verify(AccessCodes.Normalize(Code), unit?.AccessCodeHash) || unit is null)
        {
            if (!locked) guard.Failed(subject);
            // Someone smelling gas must read what to do even when the code is wrong.
            Error = (locked ? "Bu daire için çok fazla hatalı kod denendi. Yarım saat sonra yeniden deneyin." : "Daire ya da erişim kodu yanlış. Kod, yönetimin verdiği kağıtta yazar.")
                    + Unsent(emergency);
            return Page();
        }
        guard.Succeeded(subject);
        try
        {
            Done = await orders.ReceiveAsync(site.Id, unit.Id, text, ct);
        }
        catch (NobetciException ex)
        {
            Error = ex.Message + Unsent(emergency);
            return Page();
        }
        catch (Exception ex) when (ex is DbUpdateException or DbException)
        {
            log.LogError(ex, "Sakin mesajı kaydedilemedi");
            Error = "Mesajınız şu anda kaydedilemedi. Birkaç dakika sonra yeniden deneyin ya da yönetimi telefonla arayın." + Unsent(emergency);
            return Page();
        }
        watch.Wake();
        return Page();
    }

    private static string Unsent(EmergencyHit? emergency) =>
        emergency is null ? "" : " Mesajınız yöneticiye ULAŞMADI. " + emergency.SafetyText.Replace(" Yöneticiye de haber verildi.", "", StringComparison.Ordinal);

    private async Task LoadAsync(CancellationToken ct)
    {
        await using var db = store.Read();
        Blocks = [.. (await db.Units.AsNoTracking().Where(u => u.SiteId == site.Id).Select(u => u.Block).Distinct().ToListAsync(ct)).Order(StringComparer.Ordinal)];
    }
}

public sealed class TrackModel(OrderService orders) : PageModel
{
    [BindProperty] public string? TrackingCode { get; set; }
    public TrackingView? Found { get; private set; }
    public bool Asked { get; private set; }

    public void OnGet()
    {
    }

    public async Task OnPostAsync(CancellationToken ct)
    {
        Asked = true;
        Found = await orders.TrackAsync((TrackingCode ?? "").Trim().ToUpperInvariant(), ct);
    }
}

[ResponseCache(NoStore = true)]
[IgnoreAntiforgeryToken]
public sealed class ErrorModel : PageModel
{
    public int Status { get; private set; } = 500;

    public void OnGet(int? kod) => Status = kod ?? 500;

    public void OnPost(int? kod) => Status = kod ?? 500;
}
