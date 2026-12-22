using Nobetci.Core;

namespace Nobetci.Tests;

public class EmergencyTests
{
    [Theory]
    [InlineData("Merdivende gaz kokusu var!!", EmergencyKind.Gas)]
    [InlineData("YARDIM", EmergencyKind.Crime)]
    [InlineData("yardıııım edin lütfen çabuk!!!", EmergencyKind.Crime)]
    [InlineData("ACİL ACİL", EmergencyKind.Crime)]
    [InlineData("bana yardım lazım", EmergencyKind.Crime)]
    [InlineData("B blok girişi doğalgaz kokuyor acil bakın", EmergencyKind.Gas)]
    [InlineData("mutfakta gaz kaçağı olabilir mi", EmergencyKind.Gas)]
    [InlineData("GAZ KOKUSU ALIYORUM", EmergencyKind.Gas)]
    [InlineData("çok kötü kokuyor gaz mı bu", EmergencyKind.Gas)]
    [InlineData("3. katta yangın çıktı", EmergencyKind.Fire)]
    [InlineData("bodrumdan duman geliyor", EmergencyKind.Fire)]
    [InlineData("elektrik panosundan yanık kokusu geliyor", EmergencyKind.Fire)]
    [InlineData("Annem asansörde kaldı", EmergencyKind.TrappedInElevator)]
    [InlineData("asansörün içinde mahsur kaldık yardım edin", EmergencyKind.TrappedInElevator)]
    [InlineData("asansörde iki çocuk sıkıştı", EmergencyKind.TrappedInElevator)]
    [InlineData("Bodrumu su bastı", EmergencyKind.Flood)]
    [InlineData("ana boru patladı her yer su", EmergencyKind.Flood)]
    [InlineData("kombi patladi su fışkırıyor", EmergencyKind.Flood)]
    [InlineData("oyun parkında açıkta kablo var çocuklar dokunabilir", EmergencyKind.Electric)]
    [InlineData("otomattan kıvılcım çıkıyor", EmergencyKind.Electric)]
    [InlineData("komşuyu elektrik çarptı", EmergencyKind.Electric)]
    [InlineData("istinat duvarı yıkılmak üzere", EmergencyKind.Structure)]
    [InlineData("cepheden mermer düştü az daha birine çarpıyordu", EmergencyKind.Structure)]
    [InlineData("havuzda çocuk boğuluyor", EmergencyKind.Medical)]
    [InlineData("kapıcı bayıldı nefes almıyor", EmergencyKind.Medical)]
    [InlineData("karşı dairede hırsız var", EmergencyKind.Crime)]
    [InlineData("otoparkta kavga çıktı bıçaklı biri var", EmergencyKind.Crime)]
    [InlineData("ocağın arkası tıslıyor, çürük yumurta gibi kokuyor", EmergencyKind.Gas)]
    [InlineData("asansör 4 ile 5 arasında durdu içinde yaşlı bi amca var bağırıyo", EmergencyKind.TrappedInElevator)]
    [InlineData("daire kapısının altından su akıyo merdivenlerden aşağı iniyo", EmergencyKind.Flood)]
    [InlineData("kapı zilini itince elim çarpıldı", EmergencyKind.Electric)]
    [InlineData("çatlaklar her gün genişliyo korkuyoruz", EmergencyKind.Structure)]
    [InlineData("komşu amca merdivende yığıldı kıpırdamıyo", EmergencyKind.Medical)]
    [InlineData("dairemizin kapısını biri zorluyo içerdeyim", EmergencyKind.Crime)]
    [InlineData("geçen ay da olmuştu, yine gaz kokuyor", EmergencyKind.Gas)]
    [InlineData("yangın var ne zaman geleceksiniz", EmergencyKind.Fire)]
    public void Finds_danger_in_ordinary_words(string text, EmergencyKind kind)
    {
        var hit = EmergencyRules.Check(text);
        Assert.NotNull(hit);
        Assert.Equal(kind, hit.Kind);
        Assert.Contains("112", hit.SafetyText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Yangın merdiveninin kapısı kapanmıyor")]
    [InlineData("yangın tüplerinin tarihi geçmiş")]
    [InlineData("Yangın tatbikatı ne zaman yapılacak?")]
    [InlineData("gaz faturası çok yüksek geldi")]
    [InlineData("şimdi baktım gaz kokusu yok, teşekkürler")]
    [InlineData("Asansör B blokta çalışmıyor")]
    [InlineData("musluk damlatıyor")]
    [InlineData("komşunun mangal dumanı balkona geliyor")]
    [InlineData("deprem sigortası yenilendi mi")]
    [InlineData("bahçede çimler çok uzadı")]
    [InlineData("aidat makbuzu istiyorum")]
    [InlineData("merdiven temizliği yapılmamış")]
    [InlineData("geçen ay merdivende duman olmuştu, o günün raporu var mı")]
    [InlineData("dün gece gaz kokusu vardı usta geldi düzeltti, rapor lazım")]
    [InlineData("gaz kaçağı dedektörü takmak istiyorum hangi marka uygun")]
    [InlineData("elektrik faturası çarpanı nedir")]
    [InlineData("kapı kolu kırıldı")]
    [InlineData("çöpler kapının önüne yığılmış, kokudan bayılacağız")]
    [InlineData("üst komşu halı dövüyor")]
    [InlineData("köpek sürekli havlıyor, hiç durmuyor")]
    [InlineData("merdiven ışığı gündüz de yanıyor")]
    [InlineData("asansör çalışmıyor, annem yaşlı çıkamıyor")]
    [InlineData("asansör yine bozuk, annem dışarı çıkamıyor")]
    [InlineData("yardım kolisi dağıtımı hangi gün olacak")]
    [InlineData("yardımınız için teşekkür ederim, lamba oldu")]
    [InlineData("lütfen hemen")]
    [InlineData("")]
    public void Ordinary_requests_are_not_emergencies(string text) => Assert.Null(EmergencyRules.Check(text));

    [Fact]
    public void Hiding_letters_does_not_hide_the_danger()
    {
        Assert.NotNull(EmergencyRules.Check("g\u200Baz ko\u00ADkusu var"));
        Assert.NotNull(EmergencyRules.Check("ＧＡＺ  ＫＯＫＵＳＵ"));
        Assert.NotNull(EmergencyRules.Check("gaz...kokusu"));
    }

    [Fact]
    public void A_harmless_phrase_does_not_cover_a_real_danger() =>
        Assert.Equal(EmergencyKind.Fire, EmergencyRules.Check("yangın merdiveninde duman var")!.Kind);

    [Fact]
    public void Long_hostile_text_is_checked_in_bounded_time()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        foreach (var unit in new[] { "gaz a ", "su a ", "asansor b c ", "yangin tup", "kablo ", "ocak koku ", "asansor kaldi ", "kapi su merdiven " })
            EmergencyRules.Check(string.Concat(Enumerable.Repeat(unit, 1500 / unit.Length)));
        Assert.True(sw.ElapsedMilliseconds < 3000, sw.ElapsedMilliseconds + " ms");
    }
}

public class BankMatcherTests
{
    private static readonly DateOnly Day = new(2026, 11, 5);
    private static readonly Money Dues = Money.FromLira(1250);

    private static readonly IReadOnlyList<MatchUnit> Units =
    [
        U(1, "A", 1, "Ayşe Demir"), U(2, "A", 2, "Mehmet Yılmaz"), U(3, "A", 12, "Ali Kaya"), U(4, "B", 1, "Zeynep Şahin", "k-zeynep"),
        U(5, "B", 2, "Mehmet Yılmaz"), U(6, "B", 12, "Mehmet Ali Yılmaz"), U(7, "D", 5, "Fatma Çelik"), U(8, "A", 5, "Hasan Koç"),
    ];

    private static MatchUnit U(int id, string block, int no, string name, params string[] keys) => new(id, block, no, [name], keys, Dues, [Dues]);

    private static MatchResult M(string description, string sender = "", decimal amount = 1250, string? key = null) =>
        BankMatcher.Match(Day, Money.FromLira(amount), sender, description, key, Units);

    [Theory]
    [InlineData("A-12 KASIM AIDAT", 3)]
    [InlineData("a12 kasım aidatı", 3)]
    [InlineData("A Blok No:12 aidat", 3)]
    [InlineData("A BLOK DAIRE 12 11/2026 AİDAT", 3)]
    [InlineData("b blok d.2 aidat", 5)]
    [InlineData("AİDAT B/12", 6)]
    [InlineData("Aidat ödemesi B Blok Kat 3 Daire 12", 6)]
    [InlineData("daire 12 a blok aidat", 3)]
    [InlineData("D.12 A BLOK aidat ödemesi", 3)]
    [InlineData("ablok 12 kasım", 3)]
    [InlineData("A/12 kasım 2026 aidat 1250 TL", 3)]
    public void Unit_number_in_the_description_is_enough(string text, int unit)
    {
        var r = M(text);
        Assert.Equal((TransactionState.Matched, (int?)unit), (r.State, r.UnitId));
    }

    [Theory]
    [InlineData("daire 12 aidat")]
    [InlineData("12 nolu daire kasım")]
    [InlineData("A-1 ve A-2 aidat")]
    [InlineData("d 5 aidat")]
    [InlineData("A-12 kira")]
    [InlineData("A-12 aidat iadesi")]
    [InlineData("A-12 ve daire 1 b blok aidat")]
    [InlineData("C blok 4 aidat")]
    [InlineData("A-12 tadilat ustası ödemesi")]
    public void Unclear_descriptions_wait_for_a_person(string text) => Assert.NotEqual(TransactionState.Matched, M(text).State);

    [Fact]
    public void Same_name_in_two_flats_is_never_decided_by_the_machine()
    {
        Assert.Equal(TransactionState.Suggested, M("aidat", "MEHMET YILMAZ").State);
        Assert.Equal((TransactionState.Matched, (int?)2), (M("A-2 aidat", "MEHMET YILMAZ").State, M("A-2 aidat", "MEHMET YILMAZ").UnitId));
    }

    [Theory]
    [InlineData("daire 45 aidat")]
    [InlineData("E blok 3 aidat")]
    [InlineData("A blok 33 aidat")]
    [InlineData("12")]
    [InlineData("a1 ve b1 aidat")]
    [InlineData("komşumun aidatı")]
    [InlineData("tadilat ustası ödemesi")]
    public void A_known_name_does_not_cover_a_text_that_says_something_else(string text) => Assert.NotEqual(TransactionState.Matched, M(text, "AYŞE DEMİR").State);

    [Theory]
    [InlineData("tel 0532 118 24 03 aidat")]
    [InlineData("plaka 34 ABC 12 aidat")]
    [InlineData("aidat 1. taksit")]
    [InlineData("5. gün aidat")]
    [InlineData("1")]
    [InlineData("FAST işlemi")]
    public void Numbers_that_are_not_flats_do_not_disturb_a_clear_name(string text) => Assert.Equal((TransactionState.Matched, (int?)1), (M(text, "AYŞE DEMİR").State, M(text, "AYŞE DEMİR").UnitId));

    [Theory]
    [InlineData("A. DEMİR", 1)]
    [InlineData("AYŞE DEM", 1)]
    [InlineData("HASAN KOÇAK", null)]
    [InlineData("DEMİR", null)]
    public void A_shortened_name_is_shown_and_not_decided(string sender, int? candidate)
    {
        var r = M("aidat", sender);
        Assert.NotEqual(TransactionState.Matched, r.State);
        Assert.Equal(candidate, r.Reasons.Contains("ad benziyor", StringComparison.Ordinal) ? r.Candidates[0] : null);
    }

    [Fact]
    public void A_name_that_only_contains_a_residents_name_is_not_that_resident()
    {
        Assert.Equal((TransactionState.Matched, (int?)1), (M("kasım", "AYŞE DEMİR").State, M("kasım", "AYŞE DEMİR").UnitId));
        Assert.NotEqual(TransactionState.Matched, M("kasım", "AYŞE DEMİR ÖZTÜRK").State);
        Assert.NotEqual(TransactionState.Matched, M("kasım", "AYŞE KAYA").State);
    }

    [Fact]
    public void Signs_that_disagree_stop_the_match()
    {
        Assert.Equal(TransactionState.Suggested, M("A-12 aidat", "ZEYNEP ŞAHİN").State);
        Assert.Equal(TransactionState.Suggested, M("A-12 aidat", key: "k-zeynep").State);
    }

    [Fact]
    public void Known_account_needs_no_text() => Assert.Equal((int?)4, M("havale", "Z ŞAHİN", key: "k-zeynep").UnitId);

    [Fact]
    public void Amount_alone_is_only_a_hint()
    {
        var one = Units.Select(u => u.Id == 3 ? u with { Left = Money.FromLira(777), OpenAmounts = [Money.FromLira(777)] } : u).ToList();
        var r = BankMatcher.Match(Day, Money.FromLira(777), "X Y", "ödeme", null, one);
        Assert.Equal((TransactionState.Suggested, 3), (r.State, r.Candidates.Single()));
    }

    [Fact]
    public void Outgoing_money_is_never_a_payment() => Assert.Equal(TransactionState.Ignored, M("A-12 aidat", amount: -1250).State);

    [Theory]
    [InlineData("kasım aidatı", "2026-11")]
    [InlineData("10/2026 aidat", "2026-10")]
    [InlineData("2026-09", "2026-09")]
    [InlineData("aralik aidati", "2026-12")]
    [InlineData("ocak 2027", "2027-01")]
    [InlineData("ocak aidatı", "2027-01")]
    [InlineData("ekim ve kasım aidatı", null)]
    [InlineData("aidat", null)]
    public void Reads_the_month_the_payer_wrote(string text, string? period) => Assert.Equal(period, BankMatcher.Period(TrFold.Fold(text), Day));

    [Fact]
    public void Dates_and_amounts_are_not_flat_numbers()
    {
        Assert.NotEqual(TransactionState.Matched, M("05.11.2026 1250 TL aidat").State);
        Assert.Equal((int?)3, M("A-12 05.11.2026 1250 TL aidat").UnitId);
    }
}

public class StatementCsvTests
{
    [Fact]
    public void Columns_are_found_by_name_in_any_order()
    {
        var f = StatementCsv.Parse("\uFEFFAçıklama;Tutar;İşlem Tarihi;Gönderen;Referans\r\n\"A-1; aidat\";1.250,50;05.11.2026;Ayşe Demir;R1\r\nkira;-3000;2026-11-06;;R2\r\n");
        Assert.Empty(f.Errors);
        Assert.Equal(("R1", new DateOnly(2026, 11, 5), 125050L, "A-1; aidat"), (f.Rows[0].Reference, f.Rows[0].Date, f.Rows[0].Amount.Kurus, f.Rows[0].Description));
        Assert.Equal(-300000, f.Rows[1].Amount.Kurus);
    }

    [Fact]
    public void Bad_rows_are_reported_and_the_rest_is_read()
    {
        var f = StatementCsv.Parse("Tarih,Tutar,Açıklama\n99.99.2026,10,a\n05.11.2026,on lira,b\n05.11.2026,10,c\n");
        Assert.Equal(2, f.Errors.Count);
        Assert.Equal("c", Assert.Single(f.Rows).Description);
    }

    [Fact]
    public void Rows_without_a_reference_get_a_stable_one_and_twins_stay_two()
    {
        const string csv = "Tarih;Tutar;Açıklama\n05.11.2026;10;a\n05.11.2026;10;a\n";
        var a = StatementCsv.Parse(csv).Rows.Select(r => r.Reference).ToList();
        Assert.Equal(2, a.Distinct().Count());
        Assert.Equal(a, StatementCsv.Parse(csv).Rows.Select(r => r.Reference));
    }

    [Theory]
    [InlineData("")]
    [InlineData("a;b;c\n1;2;3")]
    [InlineData("\"açık tırnak;\n;;;")]
    public void Garbage_is_an_error_and_not_a_crash(string csv) => Assert.NotEmpty(StatementCsv.Parse(csv).Errors);

    [Fact]
    public void Sender_key_hides_the_iban_and_ignores_spaces()
    {
        var keys = new SenderKeys(new byte[32]);
        Assert.Equal(keys.For("TR33 0006 1005 1978 6457 8413 26"), keys.For("tr330006100519786457841326"));
        Assert.DoesNotContain("0006", keys.For("TR330006100519786457841326"));
        Assert.Null(keys.For("TR1"));
        Assert.NotEqual(keys.For("TR330006100519786457841326"), new SenderKeys([.. Enumerable.Repeat((byte)1, 32)]).For("TR330006100519786457841326"));
    }
}

public class DuplicateTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    private static DuplicateHit? Find(string text, string? block, params OpenOrder[] open) => Duplicates.Find(text, CategoryRules.Guess(text), block, Now, open);

    private static OpenOrder O(int id, Category c, string text, string? block, int daysAgo = 1) => new(id, c, [text], block, Now.AddDays(-daysAgo));

    [Fact]
    public void Neighbours_reporting_the_same_lift_are_joined() =>
        Assert.True(Find("Asansör yine bozuk, 5. kata yürüyorum", "B", O(1, Category.Elevator, "asansör çalışmıyor", "B"))!.Certain);

    [Fact]
    public void Another_block_another_floor_or_an_old_order_is_another_fault()
    {
        Assert.True(Find("asansör yine bozuk, annem dışarı çıkamıyor", "B", O(1, Category.Elevator, "B blok asansörü dünden beri çalışmıyor, 4. kata yürüyorum", "b"))!.Certain);
        Assert.Null(Find("asansör bozuk", "A", O(1, Category.Elevator, "asansör çalışmıyor", "B")));
        Assert.Null(Find("2. kat koridor lambası yanmıyor", "A", O(1, Category.Electric, "4. kat koridor lambası yanmıyor", "A")));
        Assert.Null(Find("asansör bozuk", "B", O(1, Category.Elevator, "asansör çalışmıyor", "B", daysAgo: 30)));
    }

    [Theory]
    [InlineData("asansörde ışık yanmıyor", "asansör ortada durdu, kapılar açılmıyor")]
    [InlineData("çöp odasında koku var", "çöp odasında fare var")]
    [InlineData("asansör bozuk, durdu", "asansör çok yavaş çıkıyor")]
    [InlineData("otoparkta -1. katta lamba yanmıyor", "-2 kat otoparkta lambalar yanmıyor")]
    [InlineData("otopark -1. kat lambaları yanmıyor", "-2 de lambalar yanmiyor otoparkta")]
    [InlineData("otoparkta 3 nolu yerin lambası yanmıyor", "otoparkta 12 numaralı yerin lambası yanmıyor")]
    [InlineData("daire 5 mutfak musluğu damlıyor", "daire 14 mutfak musluğu damlıyor")]
    public void Another_trouble_in_the_same_place_is_not_joined(string first, string second) =>
        Assert.False(Find(second, "A", O(1, CategoryRules.Guess(first), first, "A"))?.Certain ?? false);

    [Theory]
    [InlineData("otopark bariyeri açılmıyor", "C", "Otopark bariyeri acilmiyo, araclar sirada bekliyor")]
    [InlineData("havuzun suyu bulanık", "C", "havuz suyu cok bulanik")]
    public void What_the_site_has_once_is_joined_across_blocks(string first, string block, string second) =>
        Assert.True(Find(second, "A", O(1, CategoryRules.Guess(first), first, block))!.Certain);

    [Fact]
    public void Leaks_inside_two_flats_are_never_joined_without_a_person()
    {
        var hit = Find("banyo tavanından su damlıyor", "A", O(1, Category.Water, "banyo tavanından su damlıyor", "A"));
        Assert.False(hit?.Certain ?? false);
    }
}

public class PlainTextTests
{
    [Fact]
    public void One_visible_line_is_left()
    {
        Assert.Equal("a b c", OrderService.Plain("  a\r\n\tb\u202E\u200B  c\u0007 ", 100));
        Assert.Equal(5, OrderService.Plain(new string('x', 50), 5).Length);
        Assert.Equal("ab", OrderService.Plain("ab😀", 3));
    }

    [Theory]
    [InlineData("B blok 3. kat koridor lambası yanmıyor", "B Blok, 3. kat, koridor")]
    [InlineData("otoparkta su birikmiş", "otopark")]
    [InlineData("musluk damlatıyor", "")]
    public void Place_is_read_from_the_text(string text, string place) => Assert.Equal(place, Places.Find(text).ToString());
}
