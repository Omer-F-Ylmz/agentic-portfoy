using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Nobetci.Core;

namespace Nobetci.Web;

/// <summary>An invented site for trying the panel: two blocks, twenty flats, three months of dues and a week of messages.</summary>
public static class Demo
{
    private static readonly string[] People =
    [
        "Ayşe Demir", "Mehmet Yılmaz", "Ali Kaya", "Zeynep Şahin", "Hasan Koç", "Fatma Çelik", "Mustafa Aydın", "Elif Arslan", "Murat Doğan", "Selin Kurt",
        "Emre Özkan", "Derya Polat", "Burak Aksoy", "Gamze Erdem", "Kemal Uçar", "Nazlı Toprak", "Onur Bilgin", "Pelin Sezer", "Rıza Gündüz", "Şule Taş",
    ];

    private static readonly (string Unit, string Text)[] Messages =
    [
        ("B-4", "B blok asansörü dünden beri çalışmıyor, 4. kata yürüyorum"),
        ("B-9", "asansör yine bozuk, annem dışarı çıkamıyor"),
        ("A-3", "Bodrumdaki su saatinin contası damlatıyor"),
        ("A-7", "Otopark lambalarının yarısı yanmıyor, akşamları zifiri karanlık"),
        ("A-1", "Kasım ayı aidat makbuzunu alabilir miyim?"),
        ("B-2", "Üst kattan gece 1'e kadar müzik sesi geliyor"),
        ("A-10", "Bahçedeki salıncağın zinciri kopmak üzere"),
    ];

    public static async Task SeedAsync(NobetciStore store, OrderService orders, string accessCode, CancellationToken ct = default)
    {
        await using (var check = store.Read())
            if (await check.Sites.AnyAsync(ct).ConfigureAwait(false)) return;

        var hash = SecretHash.Create(accessCode);
        var siteId = await store.WriteAsync("sistem", async w =>
        {
            var site = new Site { Name = "Çınar Sitesi" };
            w.Db.Sites.Add(site);
            await w.Db.SaveChangesAsync(ct).ConfigureAwait(false);
            for (var i = 0; i < 20; i++)
                w.Db.Units.Add(new Unit
                {
                    SiteId = site.Id, Block = i < 10 ? "A" : "B", No = i % 10 + 1, Floor = i % 10 / 2 + 1, AccessCodeHash = hash,
                    Residents = [new Resident { Name = People[i], Phone = $"05550000{i:D3}", IsOwner = i % 3 != 0 }],
                });
            w.Db.Vendors.AddRange(
                new Vendor { SiteId = site.Id, Name = "Yükselen Asansör", Category = Category.Elevator }, new Vendor { SiteId = site.Id, Name = "Pınar Tesisat", Category = Category.Water },
                new Vendor { SiteId = site.Id, Name = "Damla Tesisat", Category = Category.Water }, new Vendor { SiteId = site.Id, Name = "Işık Elektrik", Category = Category.Electric },
                new Vendor { SiteId = site.Id, Name = "Yeşil Bahçe", Category = Category.Garden }, new Vendor { SiteId = site.Id, Name = "Pırıl Temizlik", Category = Category.Cleaning });
            await w.Db.SaveChangesAsync(ct).ConfigureAwait(false);

            // Past months are written directly; the service refuses due dates in the past.
            var today = Deadlines.LocalDate(w.Now);
            var units = await w.Db.Units.OrderBy(u => u.Id).ToListAsync(ct).ConfigureAwait(false);
            for (var back = 2; back >= 0; back--)
            {
                var month = new DateOnly(today.Year, today.Month, 1).AddMonths(-back);
                for (var i = 0; i < units.Count; i++)
                {
                    w.Db.Charges.Add(new Charge { UnitId = units[i].Id, Period = month.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture), Title = "Aidat", Amount = Money.FromLira(1250), IssuedOn = month, DueDate = month.AddDays(14) });
                    var paidOn = month.AddDays(3 + i % 10);
                    var pays = paidOn <= today && i switch { 5 => back == 2, 12 => false, 17 => back != 0, _ => back > 0 || i % 4 != 0 };
                    if (pays) w.Db.Payments.Add(new Payment { UnitId = units[i].Id, Amount = Money.FromLira(1250), Date = paidOn });
                }
            }
            await w.AuditAsync("demo.seeded", new { units = units.Count }, ct).ConfigureAwait(false);
            return site.Id;
        }, ct).ConfigureAwait(false);

        await using var db = store.Read();
        var ids = (await db.Units.AsNoTracking().ToListAsync(ct).ConfigureAwait(false)).ToDictionary(u => u.Code, u => u.Id);
        foreach (var (unit, text) in Messages) await orders.ReceiveAsync(siteId, ids[unit], text, ct).ConfigureAwait(false);
    }

    /// <summary>A bank statement for the invented site, dated around today: clear rows, a wrong clue, an unknown sender and a bill.</summary>
    public static string Statement(DateOnly today)
    {
        var tr = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
        string Day(int back) => today.AddDays(-back).ToString("dd.MM.yyyy", tr);
        var month = today.ToString("MMMM", tr);
        return "Tarih;Tutar;Gönderen;IBAN;Açıklama;Referans\r\n" + string.Join("\r\n",
        [
            $"{Day(3)};1.250,00;HASAN KOÇ;TR120006200000000000000001;A5 {month} aidatı;ORN-1",
            $"{Day(2)};2.500,00;FATMA ÇELİK;TR390006200000000000000002;A BLOK DAİRE 6 AİDAT;ORN-2",
            $"{Day(2)};1.250,00;MURAT DOĞAN;TR660006200000000000000003;aidat;ORN-3",
            $"{Day(1)};1.250,00;ZEHRA AKSOY;TR930006200000000000000004;aidat;ORN-4",
            $"{Day(1)};1.250,00;PELİN SEZER;TR230006200000000000000005;B-7 {month} aidat;ORN-5",
            $"{Day(1)};750,00;KEREM ATLI;TR500006200000000000000006;havale;ORN-6",
            $"{Day(0)};-3.480,25;ŞEHİR ELEKTRİK;;ortak alan elektrik faturası;ORN-7",
        ]) + "\r\n";
    }

    public static string RandomPassword() => RandomNumberGenerator.GetString("abcdefghjkmnpqrstuvwxyz23456789", 14);
}
