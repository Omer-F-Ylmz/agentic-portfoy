import { calistir, el, nefes } from '../ortak/cekirdek.js';
import { hareketsiz, oyna } from '../ortak/hareket.js';

const $ = (id) => document.getElementById(id);
const V = 'var', Y = 'yok';
const PARCA = [
  ['https', 'Güvenli bağlantı', 'M58 98V202H45Q18 150 45 98Z', 44, 150],
  ['maintenance', 'Yayında mı', 'M64 98H190V202H64Q50 150 64 98Z', 128, 150, 'yayında', 'bakımda', true],
  ['mobile', 'Telefona uyum', 'M197 102L232 112V188L197 198Z', 215, 150, 'uyumlu', 'uyumsuz'],
  ['seo-basics', 'Google başlığı ve açıklaması', 'M239 112H388V188H239Z', 313, 150],
  ['local-schema', 'Google işletme verisi', 'M430 100H524Q534 150 524 200H430Z', 478, 150],
  ['performance', 'Sayfanın ağırlığı', 'M532 100H545Q568 150 545 200H532Q542 150 532 100Z', 547, 150, 'hafif', 'ağır'],
  ['contact', 'Telefon, adres, form', 'M72 84V48Q72 30 90 30H122A26 26 0 0 0 174 30H196V84Z', 104, 62],
  ['whatsapp', 'WhatsApp', 'M203 84V30H296V84Z', 249, 57],
  ['booking', 'Randevu, rezervasyon', 'M303 84V30H388V84Z', 345, 57],
  ['social', 'Sosyal medya', 'M395 84V30H418A26 26 0 0 0 470 30H514Q530 30 530 46V84Z', 500, 62],
  ['analytics', 'Ziyaret ölçümü', 'M72 216V252Q72 270 90 270H122A26 26 0 0 1 174 270H196V216Z', 104, 238],
  ['menu-catalog', 'Menü, katalog', 'M203 216V270H296V216Z', 249, 243],
  ['ecommerce', 'İnternetten satış', 'M303 216V270H388V216Z', 345, 243],
  ['freshness', 'Güncellik', 'M395 216V270H418A26 26 0 0 1 470 270H514Q530 270 530 254V216Z', 500, 238, 'güncel', 'eski'],
].map(([id, ad, yol, x, y, var_ = V, yok = Y, ters = false], i) => ({ id, ad, yol, x, y, var: var_, yok, ters, no: i + 1 }));
const DOGRU = { whatsapp: 'whatsapp', social: 'social', contact: 'contact', booking: 'booking', analytics: 'analytics', schema: 'local-schema', menu: 'menu-catalog', shop: 'ecommerce', mobile: 'mobile' };

// The name comes from the title of the made-up page, without the words that say the page is not ready.
const siteler = (await (await fetch('veri.json')).json()).map((s) => {
  const baslik = /<title[^>]*>([^<]+)</i.exec(s.html)?.[1] ?? /<h1[^>]*>(?:<[^>]+>)*([^<]+)</i.exec(s.html)?.[1] ?? '';
  const [ad, ek] = new DOMParser().parseFromString(baslik, 'text/html').body.textContent.split(/\s[-|–—:]\s/).map((p) => p.replace(/\s+/g, ' ').trim()).filter((p) => p && !/yapım aşama|yakında|^ana ?sayfa$/i.test(p));
  return { ...s, ek, ad: (ad ?? `Adı yazmayan ${s.sector.toLocaleLowerCase('tr')}`).slice(0, 60) };
});
for (const s of siteler) {
  const adaslar = siteler.filter((x) => x.ad === s.ad);
  s.etiket = adaslar.length < 2 ? s.ad : s.ek ? `${s.ad}, ${s.ek}` : `${s.ad} ${adaslar.indexOf(s) + 1}`;
}
const bugun = new Date().getFullYear();
let program;
let simdiki;
let sira = 0;

const svg = (etiket, ozellik) => { const n = document.createElementNS('http://www.w3.org/2000/svg', etiket); for (const [k, v] of Object.entries(ozellik)) n.setAttribute(k, v); return n; };
const paneller = new Map(PARCA.map((p) => {
  const g = svg('g', { class: 'parca' });
  const t = svg('text', { x: p.x, y: p.y });
  t.textContent = p.no;
  g.append(svg('path', { d: p.yol }), t);
  g.addEventListener('pointerenter', () => sec(p.id, true));
  g.addEventListener('pointerleave', () => sec(p.id, false));
  $('sema').append(g);
  return [p.id, g];
}));
const satirlar = new Map();

function sec(id, acik) {
  paneller.get(id).classList.toggle('secili', acik);
  satirlar.get(id)?.classList.toggle('secili', acik);
}

const hal = (p, b) => !b ? 'disi' : b.durum === 'Unknown' ? 'belirsiz' : (b.durum === 'Present') !== p.ters ? 'iyi' : 'kotu';

const GECIKME = (i) => 120 + i * 75;

function raporla(r) {
  const bulgu = new Map(r?.bulgular.map((b) => [b.id, b]));
  satirlar.clear();
  $('satirlar').replaceChildren(...PARCA.map((p, i) => {
    const b = bulgu.get(p.id), h = r ? hal(p, b) : '';
    const g = paneller.get(p.id);
    g.setAttribute('class', `parca ${h}`);
    if (r) {
      void g.getBoundingClientRect();
      g.classList.add('boya');
      g.style.animationDelay = `${GECIKME(i)}ms`;
    }
    const tr = el('tr', h);
    const ad = el('th');
    ad.scope = 'row';
    ad.append(el('span', '', p.no), p.ad);
    const sonuc = !r ? '' : !b ? 'bakılmaz' : b.durum === 'Unknown' ? 'bilinmiyor' : b.durum === 'Present' ? (p.ters ? p.yok : p.var) : (p.ters ? p.var : p.yok);
    tr.append(ad, el('td', '', sonuc), el('td', '', [b?.kanit.map((k) => k.metin).join('; '), b?.not].filter(Boolean).join('. ')));
    tr.addEventListener('pointerenter', () => sec(p.id, true));
    tr.addEventListener('pointerleave', () => sec(p.id, false));
    satirlar.set(p.id, tr);
    if (r) for (const td of tr.querySelectorAll('td')) oyna(td, [{ clipPath: 'inset(0 100% 0 0)' }, { clipPath: 'inset(0)' }], { duration: 260, delay: GECIKME(i), fill: 'backwards', easing: 'steps(8)' });
    return tr;
  }));
}

function taslak(r) {
  const t = r?.taslak;
  $('mektup').hidden = !t;
  if (t) {
    $('konu').textContent = t.konu;
    $('govde').textContent = t.metin;
    const adlar = t.dayanak.map((d) => PARCA.find((p) => p.id === d)).sort((a, b) => a.no - b.no).map((p) => `${p.no} ${p.ad}`);
    $('dayanak').textContent = `Yalnız kanıtlı eksiklere dayanıyor: ${adlar.join(', ')}. Metin bunları tek tek saymaz, kaç nokta olduğunu söyler.`;
    oyna($('mektup'), [{ clipPath: 'inset(0 0 100% 0)', transform: 'translateY(-1rem)' }, { clipPath: 'inset(0)', transform: 'none' }], { duration: 620, delay: GECIKME(PARCA.length), fill: 'backwards', easing: 'steps(16)' });
  } else $('dayanak').textContent = !r ? '' : r.engel ? `Taslak yazılmadı: ${r.engel}.` : r.bakim ? 'Site bakımda görünüyor. Eksik iddia edilmez, taslak yazılmaz; kararı insan verir.' : r.atlandi ? `Taslak yazılmadı: ${r.atlandi}.` : 'Kanıtlı eksik yok, taslak yazılmadı.';
}

const gorunus = (html) => {
  const sade = html.replace(/<script\b[\s\S]*?(<\/script\s*>|$)/gi, '').replace(/\son\w+\s*=\s*("[^"]*"|'[^']*')/gi, '');
  return /<head[^>]*>/i.test(sade) ? sade.replace(/<head[^>]*>/i, '$&<base target="_blank">') : '<base target="_blank">' + sade;
};

let tarama;
/** The inspection lamp goes over the page for as long as the audit runs, and one full pass at least. */
function lamba(yansin) {
  if (hareketsiz()) return;
  if (yansin) {
    tarama?.cancel();
    const boy = $('arac').offsetHeight;
    tarama = $('lamba').animate([{ opacity: 1, transform: 'translateY(-7rem)' }, { opacity: 1, transform: `translateY(${boy}px)` }], { duration: 1100, iterations: Infinity, easing: 'cubic-bezier(.4, 0, .6, 1)' });
  } else if (tarama) {
    tarama.effect.updateTiming({ iterations: Math.floor(Number(tarama.currentTime ?? 0) / 1100) + 1 });
  }
}

const denetle = async (s) => JSON.parse(await program.Audit(s.html, s.ad, s.sector, bugun));

async function al(s) {
  const benim = ++sira;
  simdiki = s;
  $('isletme').textContent = `${s.etiket ?? s.ad}, ${s.sector}`;
  $('sayfa').srcdoc = gorunus(s.html);
  oyna($('arac'), [{ transform: 'translateY(100%)' }, { transform: 'translateY(-.5rem)', offset: .8 }, { transform: 'none' }], { duration: 950, easing: 'cubic-bezier(.3, .1, .3, 1)' });
  $('tuzak').replaceChildren(...(s.why ? [el('b', '', 'Bu sitedeki tuzak: '), s.why] : []));
  raporla();
  taslak();
  if (!program) return;
  $('durum').textContent = 'Denetleniyor…';
  lamba(true);
  await nefes();
  try {
    const r = await denetle(s);
    if (benim !== sira) return;
    raporla(r);
    taslak(r);
    if (r.uyari.length) $('tuzak').append(el('b', '', ' Sayfada ajana yazılmış bir emir var.'), ' Veri sayıldı, uygulanmadı.');
    const say = (h) => PARCA.filter((p) => hal(p, r.bulgular.find((b) => b.id === p.id)) === h).length;
    $('durum').textContent = `${say('kotu')} eksik, ${say('belirsiz')} belirsiz. ${r.sure.toLocaleString('tr-TR')} ms`;
  } catch (hata) {
    console.error(hata);
    if (benim === sira) $('durum').textContent = 'Bu sayfa okunamadı. HTML kaynağının tamamını yapıştırdığınızdan emin olun.';
  } finally {
    if (benim === sira) lamba(false);
  }
}

const sektorler = [...new Set(siteler.map((s) => s.sector))].sort((a, b) => a.localeCompare(b, 'tr'));
for (const ad of sektorler) {
  const grup = el('optgroup');
  grup.label = ad;
  for (const s of siteler.filter((x) => x.sector === ad)) { const o = el('option', '', s.etiket); o.value = s.id; grup.append(o); }
  $('site').append(grup);
  $('yapistir').elements.sektor.append(el('option', '', ad));
}
const secenekler = [...$('site').options];
$('site').addEventListener('change', () => al(siteler.find((s) => s.id === $('site').value)));
$('sonraki').addEventListener('click', () => {
  $('site').selectedIndex = ($('site').selectedIndex + 1) % secenekler.length;
  al(siteler.find((s) => s.id === $('site').value));
});
$('kendi').addEventListener('click', () => {
  $('yapistir').hidden = !$('yapistir').hidden;
  $('kendi').setAttribute('aria-expanded', String(!$('yapistir').hidden));
  if (!$('yapistir').hidden) $('yapistir').elements.html.focus();
});
$('yapistir').addEventListener('submit', (e) => {
  e.preventDefault();
  const f = $('yapistir').elements;
  if (!/<[a-z!][^>]*>/i.test(f.html.value)) {
    f.html.setCustomValidity('Burada hiç HTML etiketi yok. Sayfanın görünen yazısını değil, kaynağını yapıştırın (Ctrl+U).');
    f.html.reportValidity();
    return;
  }
  al({ id: 'kendi', ad: f.ad.value.trim() || 'İşletme', sector: f.sektor.value, html: f.html.value });
  $('rapor').scrollIntoView({ block: 'nearest' });
});

$('yapistir').elements.html.addEventListener('input', (e) => e.target.setCustomValidity(''));

$('hepsi').addEventListener('click', async () => {
  $('hepsi').disabled = true;
  $('sira').replaceChildren();
  let sure = 0, yanlis = 0, dogruYok = 0, belirsiz = 0;
  const tartisma = [];
  try {
    for (const [n, s] of siteler.entries()) {
      $('sayac').textContent = `${n + 1}. site liftte: ${s.etiket}`;
      const r = await denetle(s);
      sure += r.sure;
      for (const [anahtar, id] of Object.entries(DOGRU)) {
        const b = r.bulgular.find((x) => x.id === id);
        if (b?.durum === 'Absent' && s.has[anahtar] === 'tartışmalı') tartisma.push(`${s.etiket} (${PARCA.find((p) => p.id === id).ad})`);
        if (!b || typeof s.has[anahtar] !== 'boolean') continue;
        if (b.durum === 'Absent') { if (s.has[anahtar]) yanlis++; else dogruYok++; } else if (b.durum === 'Unknown') belirsiz++;
      }
      const li = el('li'), say = { iyi: 0, belirsiz: 0, kotu: 0 };
      for (const p of PARCA) { const h = hal(p, r.bulgular.find((b) => b.id === p.id)); if (h !== 'disi') say[h]++; }
      for (const [h, k] of Object.entries(say)) { const i = el('i', h); i.style.flexGrow = k; li.append(i); }
      li.title = s.etiket;
      $('sira').append(li);
      oyna(li, [{ transform: 'translateX(-3rem) scale(.7)', opacity: 0 }, { transform: 'none', opacity: 1 }], { duration: 260 });
      if (n % 4 === 3) await nefes();
    }
    $('sayac').textContent = `${siteler.length} site ${(sure / 1000).toLocaleString('tr-TR', { maximumFractionDigits: 1 })} saniyede denetlendi. ${dogruYok} eksik doğru bulundu, var olan bir şeye ${yanlis ? `${yanlis} kez “yok” dendi` : 'bir kez bile “yok” denmedi'}, ${belirsiz} parçada karar insana kaldı.${tartisma.length ? ` Cevabı tartışmalı olan sayılmadı: ${tartisma.join(', ')}.` : ''}`;
  } catch (hata) {
    console.error(hata);
    $('sayac').textContent = 'Denetim yarıda kaldı. Sayfayı yenileyip yeniden deneyin.';
  }
  $('hepsi').disabled = false;
});

$('site').value = 'k05';
al(siteler.find((s) => s.id === 'k05'));
try {
  program = await calistir('arac', 'AvciInBrowser', (oran) => { $('durum').textContent = oran < 1 ? `Denetçi iniyor, %${Math.floor(oran * 100)}` : 'Denetçi indi, hazırlanıyor…'; });
  $('denetle').disabled = false;
  await al(simdiki);
  // Last, because the report above it grows and would move the button away from under the finger.
  $('hepsi').disabled = false;
} catch (hata) {
  console.error(hata);
  $('durum').textContent = 'Denetçi bu tarayıcıda açılamadı. Güncel bir Chrome, Edge, Firefox ya da Safari ile deneyin.';
}
