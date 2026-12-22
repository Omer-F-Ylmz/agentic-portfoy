using System.Text.RegularExpressions;

namespace Nobetci.Core;

public enum EmergencyKind { Gas, Fire, TrappedInElevator, Flood, Electric, Structure, Medical, Crime }

/// <param name="Matched">The words that gave it away; empty when the classifier decided.</param>
public sealed record EmergencyHit(EmergencyKind Kind, string Matched, Category Category, string SafetyText);

public static partial class TrFold
{
    /// <summary>Lower case without Turkish accents and with single spaces, so one pattern fits every spelling. Letters are kept one to one.</summary>
    public static string Fold(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new System.Text.StringBuilder(text.Length);
        // The browser demo has no table for the compatibility forms; there, full-width letters stay as they are.
        foreach (var c in text.Normalize(OperatingSystem.IsBrowser() ? System.Text.NormalizationForm.FormC : System.Text.NormalizationForm.FormKC))
        {
            var category = char.GetUnicodeCategory(c);
            if (category is System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.NonSpacingMark) continue;
            var f = c switch
            {
                'I' or 'İ' or 'ı' => 'i', 'Ş' or 'ş' => 's', 'Ğ' or 'ğ' => 'g', 'Ü' or 'ü' => 'u', 'Ö' or 'ö' => 'o', 'Ç' or 'ç' => 'c',
                'Â' or 'â' => 'a', 'Î' or 'î' => 'i', 'Û' or 'û' => 'u', '’' or '`' or '´' => '\'',
                _ => char.IsWhiteSpace(c) || char.IsControl(c) ? ' ' : char.ToLowerInvariant(c),
            };
            if (f == ' ' && (sb.Length == 0 || sb[^1] == ' ')) continue;
            sb.Append(f);
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// The way people type on a phone brought to one form: no punctuation, "geliyo" as "geliyor", "bi" as "bir", and letters
    /// stretched for effect cut back ("çoook").
    /// </summary>
    public static string Speech(string? text)
    {
        var s = NoiseRx().Replace(Fold(text), " ");
        s = StretchRx().Replace(s, "$1$1");
        s = ProgressiveRx().Replace(s, "$1yor");
        return SpaceRx().Replace(OneRx().Replace(s, "bir"), " ").Trim();
    }

    [GeneratedRegex(@"[^\p{L}\p{N}']+", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex NoiseRx();

    [GeneratedRegex(@"(\p{L})\1{2,}", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex StretchRx();

    [GeneratedRegex(@"([iu])yo(?=\b|m\b|n\b|z\b|lar\b|sun\b|du\b|mus\b)", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex ProgressiveRx();

    [GeneratedRegex(@"\bbi\b", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex OneRx();

    [GeneratedRegex(" {2,}", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex SpaceRx();
}

/// <summary>
/// Decides that a message is an emergency before it is saved, without any network call. A missed emergency is the worst mistake
/// this system can make, so a doubtful message counts as one. Two readers look at every message and either of them is enough:
/// rules for the words of danger, and a small classifier for people who describe it without naming it. The rules let three
/// things through: names that hold an alarming word ("yangın merdiveni"), sentences that deny the danger, and clauses that speak
/// of the past or ask a question and say nothing about now. What the rules let through the classifier still sees.
/// </summary>
public static partial class EmergencyRules
{
    private static readonly char[] ClauseEnds = ['.', ',', ';', ':', '!', '?', '\n', '…'];

    private const string Unreadable = "okunamayan metin";
    private const string Call = "Can güvenliği söz konusuysa hemen 112'yi arayın. ";

    private static readonly (EmergencyKind Kind, Category Category, Regex Pattern, string Text)[] Rules =
    [
        (EmergencyKind.Gas, Category.Heating, Rx(
            @"gaz\w* (?:\w+ ){0,4}(?:koku|kok(?:uyor|tu)|kacak|kaci|kacir|sizi|sizdir)|(?:koku|kacak|kaci|sizi)\w* (?:\w+ ){0,3}(?:dogal ?)?gaz|gaz kaca|tup\w* (?:\w+ ){0,2}(?:patla|kaciri|kacak|siziyor|tisli)|karbon ?monoksit|(?:soba|kombi|sofben)\w* zehir|" +
            @"curuk yumurta|yumurta (?:gibi )?kok|kukurt|(?:ocak|ocag|kombi|sayac|vana|tup|kazan|sofben)\w* (?:\w+ ){0,8}(?:tisl|fisilti|his+\b)|(?:ocak|ocag|kombi|sayac|kazan)\w* (?:\w+ ){0,8}koku\w* (?:\w+ ){0,6}(?:bas\w* (?:agri|don)|goz\w* yan|duram|mide)|kokudan zehir"),
            "Gaz kokusunda: kapı ve pencereleri açın, elektrik düğmelerine dokunmayın, ateş yakmayın, binayı boşaltın ve 187 Doğalgaz Acil'i dışarıdan arayın. "),
        (EmergencyKind.Fire, Category.Security, Rx(
            @"\byangin|\byaniyor(?:uz|lar)?\b|alev|\bduman|\btutustu|yanik koku|(?:kablo|plastik|priz|pano|lastik)\w* (?:\w+ ){0,2}yan(?:ik|iyor|di|mis)|yan(?:ik|mis) (?:\w+ ){0,2}(?:kablo|plastik|lastik)|\bates (?:var|aldi|cikti|sardi|yakt)|\bis kok|kor gibi|cayir cayir"),
            "Yangında: binayı merdivenden boşaltın, asansöre binmeyin ve 112'yi arayın. "),
        (EmergencyKind.TrappedInElevator, Category.Elevator, Rx(
            @"(?:asansor\w*|kabin\w*) (?:\w+ ){0,6}(?:mahsur|kaldi|kaldim|kaldik|kalmis|kilitli kal|sikis|icinde(?!ki)\w* (?:\w+ ){0,2}(?:biri|insan|cocuk|kisi|adam|kadin|var))|(?:mahsur|kaldi|kaldim|kaldik|sikisti\w*|sikistik) (?:\w+ ){0,3}asansor|asansor\w* (?:\w+ ){0,3}(?:dustu|dusuyor|bosluga|halat)|" +
            @"(?:asansor|kabin|kat arasi|katlar arasi)\w* (?:\w+ ){0,14}(?:bagir|cigli|imdat|hickir|agliyor|hava yok|hava kalm|nefes|cikaram|cikart?tir|kimse cevap|yardim edin|kurtar)|asansorden (?:\w+ ){0,3}cikam|(?:icerid\w*|icinden) (?:\w+ ){0,3}cikam|disari (?:\w+ ){0,3}cikami(?:yoruz|yorum)|\b(?:bindim|bindik|bindi) (?:\w+ ){0,3}kapi\w* acilm|\bdurdu\b (?:\w+ ){0,2}iceri\w* (?:\w+ ){0,2}ses|mahsur"),
            "Asansörde kalan kişi kapıyı zorlamasın, sakin beklesin; kabindeki alarm düğmesini kullansın. Kurtarma için asansör bakım firması ve gerekirse 112 aranmalıdır. "),
        (EmergencyKind.Flood, Category.Water, Rx(
            @"su(?:lar|yu)? bas(?:t|iyor|mis)|su baskin|\bsel (?:bas|geldi|var|gibi|oldu)|(?:boru|tesisat|vana|kolon hatti|sayac|kombi|kazan|depo|hidrofor|musluk|dolab)\w* (?:\w+ ){0,3}(?:patla|fiskir|yarildi)|(?:patla|fiskir)\w* (?:\w+ ){0,3}boru|\bsu(?:yu|yun|lar|lari|yla|dan|ya)?\b (?:\w+ ){0,4}(?:fiskir|gol oldu|diz\w* (?:kadar|boyu)|dizimiz|dize|bele kadar|doluyor|tasiyor|durmuyor|selale)|" +
            @"bodrum\w* (?:\w+ ){0,3}su (?:dol|altinda)|(?:her yer|asansor bosluguna|elektrik panosuna|panoya) su|fiskiye gibi|saganak gibi|\bsu tasip|tasip (?:\w+ ){0,3}(?:koridor|salon|merdiven)|(?:hali|esya|mobilya|terlik|ev)\w* (?:\w+ ){0,2}yuz(?:uyor|dur)|suda kal|sular altinda|" +
            @"kapi\w* alt\w* (?:\w+ ){0,2}su\b|\bsu(?:yu|yun|lar|lari|yla|dan|ya)?\b (?:\w+ ){0,5}merdiven\w* (?:\w+ ){0,2}(?:asagi|iniyor|akiyor)|(?:lamba|avize|priz|pano|sigorta)\w* (?:\w+ ){0,3}(?:su (?:ak|gir|dam)|islan|akiyor)|vana\w* (?:\w+ ){0,2}(?:bulam|kapatam)"),
            "Su baskınında: daire vanasını kapatın, suya değen elektrikli aletlere dokunmayın, güvenliyse sigortayı kapatın. "),
        (EmergencyKind.Electric, Category.Electric, Rx(
            @"(?:elektrik|ceryan|cereyan|akim)\w* (?:\w+ ){0,3}carp(?:t|il|iyor|mis)|\b(?:beni|onu|bizi|cocugu|elimi?|elim|kolum|parmag\w*) (?:\w+ ){0,2}carp(?:t|il|iyor)|\bcarpil(?:di|iyor|mis)|(?:elektrik|ceryan|cereyan)\w* (?:\w+ ){0,2}(?:kacak|kacagi|kaciri|kacir)|kivilcim|\bark yap|" +
            @"(?:pano|trafo|sayac|priz|sigorta|buat|salter)\w* (?:\w+ ){0,5}(?:patla|yaniyor|yandi|duman|cizir|cakti|cakiyor|erid|gum)|cizirti\w* (?:\w+ ){0,4}(?:yanik|koku|pano|sayac|priz|kablo)|(?:mavi|beyaz) isik cak|" +
            @"(?:acikta|sarkan|kopuk|kopan|kopmus|soyulmus|ciplak) (?:\w+ ){0,2}(?:kablo|elektrik tel)|(?:kablo|elektrik tel)\w* (?:\w+ ){0,3}(?:acikta|sarkiyor|kopmus|koptu|soyul|disari)|\btitredim\b|(?:dokun|degdir|tut)\w* (?:\w+ ){0,3}(?:carp|titre|sars)"),
            "Elektrik tehlikesinde: bölgeye yaklaşmayın, suyla müdahale etmeyin, güvenliyse ana şalteri kapatın. "),
        (EmergencyKind.Structure, Category.Management, Rx(
            @"\bcok(?:tu|uyor|me tehlike|ecek|mus)\b|gocuk|goctu|(?:kolon|kiris|tasiyici|istinat)\w* (?:\w+ ){0,3}(?:catla|yikil|ayril|kay(?:iyor|di)|cok|pas|demir)|(?:duvar|balkon|tavan|bina|beton)\w* (?:\w+ ){0,4}(?:yikil|ayril|kay(?:iyor|di)|yamul|egil|kopt|kopuyor|sallan)|yikil(?:di|iyor|acak|mak uzere)|" +
            @"(?:cati|kiremit|cephe|siva|mermer|tabela|korkuluk|direk|direg|beton|kaplama|sundurma|baca|anten)\w* (?:\w+ ){0,6}(?:dus(?:tu|uyor|ecek|mek uzere)|uctu|ucuyor|kopt|kopuyor|sallan|devril|egil)|\btas(?:lar|i)?\b (?:\w+ ){0,4}(?:dus(?:tu|uyor|ecek)|sallan)|catlak\w* (?:\w+ ){0,4}(?:buyu|genisl|ilerl|derinl)|(?:devrilmek|dusmek|yikilmak|kopmak|cokmek) uzere|cam\w* (?:\w+ ){0,3}(?:asagi|yola|kaldirima) dus|deprem ol"),
            "Yapısal tehlikede: bölgeden uzaklaşın, altından geçilmesini engelleyin. "),
        (EmergencyKind.Medical, Category.Security, Rx(
            @"\bbayil|bilinci (?:kapa|yerinde|gitti|yok)|kendinden gec|nefes(?:i|im)? (?:\w+ )?(?:al(?:am|mi)|kesil|darl)|kalp kriz|kriz(?:i)? (?:tut|gec)|\binme indi|felc gecir|\bkanama|kaniyor|kan icinde|kan kaybe|yaralandi|yarali\b|bogul|zehirlen|yere (?:\w+ )?yigil|yigilip kal|kipirdam|mosmor|morard|yerde yat|kendine gelm|" +
            @"(?:havuz|merdiven|balkon|cocuk|yasli|kadin|adam|teyze|amca|bebek|annem|babam)\w* (?:\w+ ){0,5}(?:bogul|dustu|dusmus|yuvarlan|yigil|kalkam|cevap verm|yuttu|yutmus)|yuvarland|kalkamiyor|yuruyemiyor|(?:kolum|kolunu|bacagim|bacagini|ayagim|ayagini)\w* (?:\w+ ){0,2}(?:kir|ters don|kopt|cikt)|ambulans"),
            "112'yi hemen arayın; kişiyi gereksiz yere hareket ettirmeyin. "),
        (EmergencyKind.Crime, Category.Security, Rx(
            @"\bsilah|tabanca|tufek|\bbicak|hirsiz (?:var|girdi|iceri|kac|mi)|hirsizlik (?:oluyor|var)|zorla (?:gir|iceri)|kapi\w* (?:\w+ ){0,3}(?:zorluyor|zorladi|zorlamaya|zorlaniyor|kiriyor|kirmaya|tekmel|kesici|levye)|(?:kapi|kilid|pencere|kasa|cam)\w* (?:\w+ ){0,3}(?:levye|maymuncuk|kesici)|saldir(?:di|iyor|gan)|tehdit ed|kavga (?:var|cikti|ediyor)|\bimdat|siddet|" +
            @"\bdov(?:uyor|ul|dul|uyol)|cigli[gk]|maskeli|(?:evim|evimiz|dairem|odam|iceri|icerid)\w* (?:\w+ ){0,3}(?:yabanci|biri(?:si|leri)? (?:var|girdi|dolas|gez))|biri(?:si|leri)? (?:\w+ ){0,3}(?:girdi|girmeye|girmis|dolasiyor)|cam\w* kiril(?:iyor|di) (?:\w+ ){0,3}(?:araba|arac|ses)|(?:araba|arac)\w* (?:\w+ ){0,4}cam\w* kir"),
            "Olaya karışmayın, güvenli bir yere geçin ve 112'yi arayın. "),
    ];

    /// <summary>Things whose name holds an alarming word, and sentences that say the danger is not there.</summary>
    private static readonly Regex Harmless = Rx(
        @"yangin (?:merdiven|tup|kapi|dolab|dolap|sondur|hortum|sigorta|tatbikat|egitim|yonetmelig|raporu|cikis|vana|ihbar (?:numara|hatti|buton|panel|sistem))\w*|" +
        @"yangin (?:alarm|sensor|dedektor|algila)\w* (?:\w+ ){0,2}(?:bakim|test|pil|kontrol|tarih|tak)\w*|" +
        @"(?:dogal ?)?gaz (?:fatura|sayac(?:i|lari|inin)? (?:oku|numara|degis)|abonelig|aboneligi|dedektor|alarm\w* tak|kacag\w* dedektor)\w*|" +
        @"(?:gaz koku\w*|gaz kacag\w*|yangin|duman|ates|su baskini|kivilcim|tehlike|yarali|icinde (?:kimse|biri)) (?:\w+ ){0,2}(?:yok(?!sa)\b|degil\b|kalmadi|bulunmadi)|kimse (?:yok(?:tu|mus)?|kalmamis) icinde|ici(?:nde)? (?:bos|kimse yok)\w*|" +
        @"duman(?:siz| dedektor\w*| alarm\w* pil\w*)|sigara duman\w*|mangal\w* (?:\w+ ){0,3}duman\w*|duman\w* (?:\w+ ){0,3}(?:mangal|sigara)\w*|" +
        @"(?:lamba|isik|isig|ampul|spot|led|projektor|aydinlat|buton|dugme|kombi|petek|kalorifer|yesil|kirmizi|sari)\w* (?:\w+ ){0,4}yaniyor|yaniyor (?:\w+ ){0,2}(?:lamba|isik)\w*|elektrik fatura\w* (?:\w+ ){0,2}carp\w*|" +
        @"(?:sulama|bahce|havuz)\w* (?:\w+ ){0,3}fiskiy\w*|silah(?:li)? (?:ruhsat|guvenlik|gorevli)\w*|siddetli\w*|kavga etmeden|hirsizlik sigorta\w*|(?:koku|sicak|sogu|gurultu)\w*(?:dan|den|tan|ten) (?:\w+ )?bayil\w*|(?:cop|lagim|kanalizasyon|pis)\w* (?:\w+ ){0,5}(?:bayil|zehirlen)\w*|(?:cocuk|park|oyun|parti|dugun|mac)\w* (?:\w+ ){0,4}cigli[gk]\w*|hali\w* (?:\w+ ){0,3}dov\w*|alev (?:hanim|abla|teyze)\w*|deprem (?:yonetmelig|sigorta|testi|raporu|tatbikat|cantasi|dayanik)\w*|dask\w*|yanlis alarm\w*|" +
        @"\b(?:koku|gaz|duman|yanik|alev|kivilcim) (?:yok(?!sa)\b|olmadi\b|cikmadi\b)|yangin ihbar\w* sanma\w*|mahsur (?:\w+ )?kalma(?:di|dik|dim|dan)\b|(?:wi ?fi|internet|telefon|anten|uydu|kamera|televizyon|tv)\w* kablo\w*|toz\w* bogul\w*|" +
        @"sicak\w*(?:tan|dan) (?:\w+ )?yaniyor\w*|yaniyor\w* sicak\w*|(?:gun|hafta|ay|yil|sene)\w*d[iu]r (?:\w+ ){0,2}disari (?:\w+ ){0,2}cikam\w*|biri(?:si|leri)? (?:\w+ ){0,3}girdi[mk]\b");

    /// <summary>A smoke detector that beeps while the writer says there is no smoke needs a battery. A gas detector is never calmed this way: carbon monoxide has no smell.</summary>
    private static readonly Regex Detector = Rx(@"(?:yangin|duman) (?:alarm|sensor|dedektor|algila)\w*");

    private static readonly Regex OnlyDetector = Rx(@"(?:yangin|duman|yanik|koku|tehlike) yok(?!sa)\b|\bpil(?:i|ler|leri)?\b");

    private static readonly Regex Past = Rx(@"\bgecen(?:ki|lerde)? ?(?:ay|yil|sene|hafta|gun|gece|kis|yaz|bahar|sefer)?\w*\b|\bdun\b|evvelsi|onceki (?:gun|ay|yil|hafta)|\b20[12]\d\b|\bo gun\w*|\byillar once|\b(?:ay|yil|hafta|gun) once");

    private static readonly Regex Over = Rx(@"duzel(?:t|di)|tamir (?:ed|et|ol)|onaril|sorun yok|(?:sorun|ariza|problem|mesele)\w* (?:\w+ )?cozul|halloldu|(?<!ben )iyiyim|iyiymis|taburcu|kupkuru|sondur(?:ul|du)|(?:yangin|alev|ates)\w* (?:\w+ )?sondu\b|kontrol altin|gecti gitti|kurtaril(?!ma)|cikardilar|asansorden (?:\w+ )?cikti[mk]\b");

    private static readonly Regex Asking = Rx(@"numarasi kac|kapsiyor mu|sigorta\w* (?:yap|icin|kaps|sirket)|police|bilgi (?:al|ver|rica|iste)|genel (?:bir |bi )?soru|(?:takmak|taktirmak|yaptirmak|almak) isti|\bnedir\b|dedikodu|(?<!\bva|\bso)rs[ae](?:niz|nuz|m|k)?\b|haberlerde|baska (?:site|apartman|bina)|\bmeger\b|olur mu|olmasin diye|ihtimaline karsi|onlem|olcum|duyuru yap|haberdar|ogretmek|egitim|tatbikat|diye korkmus");

    /// <summary>Words that put the danger in this moment. Any of them keeps the alarm, whatever else the message says.</summary>
    private static readonly Regex Now = Rx(@"\bsimdi (?!sorun|yok|iyi|bodrum kup|dedektor)|\bsu an|\bbugun\b|\byine\b|\bhala\b|\bacil\b(?! (?:durum|cikis|buton))|\bhemen\b|cabuk|\bimdat|\byardim|\btekrar\b(?! olmasin)|devam ed|\bgelsin|\bgonder(?:in|ir)|basladi|(?:koku|duman|yangin|alev|ates|kacak|kivilcim|hirsiz)\w* (?:\w+ )?(?:var(?! mi)\b|geliyor|cikiyor|yayil)|kokuyor|akiyor|fiskiriyor|bagiriyor|durmuyor|kurtar(?!il(?!ma)|di|mis)");

    public static EmergencyHit? Check(string? text)
    {
        try
        {
            return ByRule(text) ?? ByModel(text);
        }
        catch (RegexMatchTimeoutException)
        {
            return Hit(EmergencyKind.Crime, Unreadable, Category.Security, "");
        }
    }

    /// <summary>The first half of the check, on its own for the evaluation.</summary>
    public static EmergencyHit? ByRule(string? text)
    {
        var cleaned = Clean(text);
        if (OnlyHelpRx().IsMatch(cleaned)) return Hit(EmergencyKind.Crime, cleaned, Category.Security, "");
        return First(cleaned) is not { } hit || (IsCalm(cleaned) && !HasFreshClause(text!)) ? null : hit;
    }

    private static EmergencyHit? ByModel(string? text)
    {
        var reading = TextModel.Default.Read(text);
        if (reading.Emergency < TextModel.Default.Threshold) return null;
        var rule = Rules.First(r => r.Kind == reading.Kind);
        return Hit(rule.Kind, "", rule.Category, rule.Text);
    }

    private static EmergencyHit? First(string cleaned)
    {
        foreach (var (kind, category, pattern, safety) in Rules)
            if (Find(pattern, cleaned) is { } matched) return Hit(kind, matched, category, safety);
        return null;
    }

    private static EmergencyHit Hit(EmergencyKind kind, string matched, Category category, string safety) => new(kind, matched, category, Call + safety + "Yöneticiye de haber verildi.");

    /// <summary>"It broke yesterday too" is about today, so it does not count as a story from the past.</summary>
    private static string Clean(string? text)
    {
        var s = TrFold.Speech(text?.Replace("🔥", " yangın ", StringComparison.Ordinal).Replace("🆘", " imdat ", StringComparison.Ordinal));
        if (Detector.IsMatch(s) && OnlyDetector.IsMatch(s)) s = Detector.Replace(s, " ; ");
        return AlsoThenRx().Replace(Harmless.Replace(s, " ; "), "yine");
    }

    /// <summary>
    /// "We are stuck in the lift, it was repaired yesterday": the calming words belong to another clause than the danger. Only a
    /// clause that says it is over, and does not speak of an earlier time, calms the rest of the message.
    /// </summary>
    private static bool HasFreshClause(string text)
    {
        var clauses = text.Split(ClauseEnds, StringSplitOptions.RemoveEmptyEntries).Select(Clean).ToList();
        return !clauses.Exists(c => Over.IsMatch(c) && !Past.IsMatch(c)) && clauses.Exists(c => First(c) is not null && !IsCalm(c));
    }

    /// <summary>A text built to exhaust a pattern counts as a match: the way out of this check must not be a slow message.</summary>
    private static string? Find(Regex pattern, string text)
    {
        try
        {
            return pattern.Match(text) is { Success: true } m ? m.Value.Trim() : null;
        }
        catch (RegexMatchTimeoutException)
        {
            return Unreadable;
        }
    }

    /// <summary>A story from last month, a finished repair or a question about insurance.</summary>
    private static bool IsCalm(string text) => (Past.IsMatch(text) || Over.IsMatch(text) || Asking.IsMatch(text)) && !Now.IsMatch(text);

    private static Regex Rx(string pattern) => new(pattern, RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    /// <summary>Someone who writes nothing but a call for help has no time to say why.</summary>
    [GeneratedRegex(@"^(?=.*(?:yard|imda|kurtar|help|sos|acil))(?:(?:yardii?mm?|edin|et|lazim|istiyorum|imdaa?t|kurtarin|help|sos|acil|acele|lutfen|cabuk|hemen|gelin|var|bana|bize|allah|askina)(?: |$))+$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex OnlyHelpRx();

    [GeneratedRegex(@"\b(?:gecen (?:ay|yil|sene|hafta|gun|gece|sefer|kis|yaz)|dun|evvelsi gun|onceki (?:gun|ay|yil|hafta)) (?:da|de)\b", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex AlsoThenRx();
}
