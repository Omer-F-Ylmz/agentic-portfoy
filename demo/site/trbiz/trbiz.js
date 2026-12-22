import { KOK, calistir, el } from '../ortak/cekirdek.js';
import { cevir, damgala, hareketsiz, oyna } from '../ortak/hareket.js';

const $ = (id) => document.getElementById(id);
const para = (n) => n.toLocaleString('tr-TR', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
const yaz = (d) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
const oku = (s) => { const [y, a, g] = s.split('-').map(Number); return new Date(y, a - 1, g); };
const uzun = (s) => oku(s).toLocaleDateString('tr-TR', { day: 'numeric', month: 'long', year: 'numeric' });

let sunucu;
let sayi = 0;

const metin = (x) => JSON.stringify(x);

function dok(yon, icerik) {
  const li = el('li', yon === 'giden' ? 'giden ilk' : 'gelen ilk');
  li.append(el('b', '', yon === 'giden' ? 'Asistan: ' : 'TrBiz: '), icerik);
  $('satirlar').prepend(li);
  while ($('satirlar').children.length > 40) $('satirlar').lastElementChild.remove();
}

async function sor(yontem, parametre) {
  const istek = { jsonrpc: '2.0', id: ++sayi, method: yontem, params: parametre };
  const yanit = JSON.parse(await sunucu.Ask(JSON.stringify(istek)));
  return { istek, yanit };
}

async function arac(ad, girdi, sessiz = false) {
  const { istek, yanit } = await sor('tools/call', { name: ad, arguments: girdi });
  const r = yanit.result ?? { isError: true, content: [{ text: yanit.error?.message ?? 'Yanıt gelmedi.' }] };
  if (!sessiz) {
    dok('gelen', metin(r.isError ? { isError: true, text: r.content[0].text } : r.structuredContent));
    dok('giden', metin(istek));
  }
  if (r.isError) throw new Error(r.content[0].text);
  return r.structuredContent;
}

let gun = new Date();
const tatiller = new Map();

async function tatilleri(yil) {
  if (!tatiller.has(yil)) tatiller.set(yil, (await arac('list_holidays', { year: yil }, true)).holidays);
  return tatiller.get(yil);
}

function bas(s, d) {
  s.querySelector('.ay').textContent = d.toLocaleDateString('tr-TR', { month: 'long', year: 'numeric' });
  s.querySelector('.sayi').textContent = String(d.getDate());
  s.querySelector('.gun').textContent = d.toLocaleDateString('tr-TR', { weekday: 'long' });
}

async function yaprak(sessiz = false) {
  const t = yaz(gun);
  $('tarih').value = t;
  $('takvimnot').textContent = '';
  const s = $('yaprak');
  bas(s, gun);
  $('geri').disabled = t <= '2025-01-01';
  $('ileri').disabled = t >= '2027-12-31';
  try {
    const r = await arac('is_business_day', { date: t }, sessiz);
    if (yaz(gun) !== t) return;
    s.classList.toggle('tatil', !r.isBusinessDay);
    s.querySelector('.hal').textContent = r.status === 'half_day' ? 'Yarım gün: ' + r.reason : r.isBusinessDay ? 'İş günü' : r.reason ?? 'Hafta sonu, iş günü değil';
    const yil = gun.getFullYear();
    const kalan = [...await tatilleri(yil), ...(yil < 2027 ? await tatilleri(yil + 1) : [])].find((h) => h.kind === 'full' && h.date > t);
    s.querySelector('.kala').textContent = kalan ? `Sıradaki tatil ${Math.round((oku(kalan.date) - gun) / 864e5)} gün sonra: ${kalan.name}` : '';
  } catch (hata) {
    s.querySelector('.hal').textContent = hata.message;
  }
}

function kopya(d) {
  const y = $('yaprak').cloneNode(true);
  y.removeAttribute('id');
  y.removeAttribute('aria-live');
  y.setAttribute('aria-hidden', 'true');
  y.classList.add('kopuk');
  if (d) { bas(y, d); y.querySelector('.hal').textContent = ''; y.querySelector('.kala').textContent = ''; }
  $('kart').append(y);
  return y;
}

/** A leaf is torn off going forward and hung back going to the past; a long way is five leaves, not five hundred. */
function yapraklar(eski, yeni) {
  if (hareketsiz()) return;
  const fark = Math.round((yeni - eski) / 864e5);
  if (!fark) return;
  const adet = Math.min(Math.abs(fark), 5);
  if (fark < 0) { const alt = kopya(); setTimeout(() => alt.remove(), 700 + (adet - 1) * 90); }
  for (let i = adet - 1; i >= 0; i--) {
    const d = i ? new Date(eski.getTime() + (yeni - eski) * i / adet) : null;
    const y = kopya(fark > 0 ? d : i ? d : yeni);
    const egik = 18 + 6 * (i % 3);
    const dusus = [{ transform: 'none', opacity: 1 }, { transform: 'rotate(6deg)', offset: .22, opacity: 1 }, { transform: `translate(${-2 - i % 2 * 4}rem, 58vh) rotate(${egik}deg)`, opacity: 0 }];
    oyna(y, dusus, { duration: 720, delay: (fark > 0 ? i : adet - 1 - i) * 90, easing: 'cubic-bezier(.4, 0, .9, .6)', fill: 'both', direction: fark > 0 ? 'normal' : 'reverse' }).then(() => y.remove());
  }
}

function gunGec(yeni) {
  yapraklar(gun, yeni);
  gun = yeni;
  yaprak();
}
const otele = (n) => new Date(gun.getFullYear(), gun.getMonth(), gun.getDate() + n);
$('ileri').addEventListener('click', () => gunGec(otele(1)));
$('geri').addEventListener('click', () => gunGec(otele(-1)));
$('tarih').addEventListener('change', () => {
  const t = $('tarih');
  if (t.value && t.validity.valid) gunGec(oku(t.value));
  else $('takvimnot').textContent = t.value ? 'Bu takvimde 2025, 2026 ve 2027 var.' : 'Bir tarih seçin.';
});
$('tarih').addEventListener('blur', () => { if (!$('tarih').value) { $('tarih').value = yaz(gun); $('takvimnot').textContent = ''; } });

function kagit(form, is, sil) {
  let bekle, sira = 0;
  const calis = async (sessiz) => {
    const no = ++sira;
    const yanlis = form.querySelector('.yanlis');
    try {
      const goster = await is(new FormData(form), sessiz);
      if (no !== sira) return;
      if (yanlis) yanlis.textContent = '';
      goster?.();
    } catch (hata) {
      if (no !== sira) return;
      sil(hata.message);
      if (yanlis) yanlis.textContent = hata.message;
    }
  };
  form.addEventListener('submit', (e) => { e.preventDefault(); clearTimeout(bekle); calis(); });
  form.addEventListener('input', () => { if (!sunucu) return; clearTimeout(bekle); bekle = setTimeout(calis, 450); });
  return calis;
}

const fatura = kagit($('fatura'), async (f, sessiz) => {
  const kdv = await arac('calculate_vat', { amount: f.get('tutar'), rate: f.get('oran'), mode: f.get('tur') }, sessiz);
  const t = f.get('is') ? await arac('calculate_withholding', { amount: para(kdv.net), vatRate: f.get('oran'), jobType: f.get('is') }, sessiz) : null;
  return () => {
    fisYaz([['KDV hariç', para(kdv.net)], [`KDV %${kdv.ratePercent}`, para(kdv.vat)],
      ...(t ? [['Fatura toplamı', para(t.totalInvoice)], [`Alıcının yatıracağı KDV (${t.ratio})`, '−' + para(t.withheldVat), 'eksi'], ['Size ödenecek', para(t.totalPaidToSeller), 'son']] : [['Toplam', para(kdv.gross), 'son']])]);
    $('faturanot').textContent = t ? `Dayanak: KDV Genel Uygulama Tebliği ${t.section}. ${t.note}` : '';
  };
}, () => { $('fis').replaceChildren(); $('faturanot').textContent = ''; });

/** Same lines as before: the digits turn. New lines: the till prints them one after the other. */
function fisYaz(satirlar) {
  const fis = $('fis');
  const ayni = fis.children.length === satirlar.length && satirlar.every(([, , sinif = ''], i) => fis.children[i].className === sinif);
  if (!ayni) {
    fis.replaceChildren(...satirlar.map(([, , sinif]) => { const d = el('div', sinif); d.append(el('dt'), el('dd')); return d; }));
    [...fis.children].forEach((d, i) => oyna(d, [{ clipPath: 'inset(0 0 100% 0)' }, { clipPath: 'inset(0)' }], { duration: 170, delay: i * 150, easing: 'steps(5)', fill: 'backwards' }));
  }
  satirlar.forEach(([ad, tutar], i) => { fis.children[i].firstChild.textContent = ad; cevir(fis.children[i].lastChild, tutar + ' TL'); });
}

const doviz = kagit($('doviz'), async (f, sessiz) => {
  const r = await arac('convert_currency', { amount: f.get('tutar'), from: f.get('nereden'), to: f.get('nereye') }, sessiz);
  return () => {
    cevir($('kur'), `${para(r.result)} ${r.to === 'TRY' ? 'TL' : r.to}`);
    $('kurnot').textContent = r.from === r.to ? 'İki taraf da aynı para birimi; çevrilecek bir şey yok.' : `TCMB döviz alış, ${uzun(r.bulletinDate)} bülteni. 1 ${r.from === 'TRY' ? 'TL' : r.from} = ${r.effectiveRate.toLocaleString('tr-TR', { maximumFractionDigits: 6 })} ${r.to === 'TRY' ? 'TL' : r.to}`;
  };
}, () => { cevir($('kur'), ''); $('kurnot').textContent = ''; });

const sayac = kagit($('sayac'), async (f, sessiz) => {
  if (!f.get('bas') || !f.get('son')) throw new Error('İki tarihi de seçin.');
  const r = await arac('business_days_between', { start: f.get('bas'), end: f.get('son') }, sessiz);
  return () => {
    const tatil = r.weekdayHolidays.map((h) => h.name);
    cevir($('gunler'), `${r.businessDays} iş günü`);
    kareler(oku(f.get('bas')), oku(f.get('son')), new Set(r.weekdayHolidays.map((h) => h.date)));
    $('gunnot').textContent = [r.weekendDays && `${r.weekendDays} gün hafta sonu`, tatil.length && `sayılmayan tatiller: ${tatil.slice(0, 6).join(', ')}${tatil.length > 6 ? ` ve ${tatil.length - 6} gün daha` : ''}`, r.halfDays && `${r.halfDays} yarım gün iş günü sayıldı`].filter(Boolean).join('; ');
  };
}, () => { cevir($('gunler'), ''); $('gunnot').textContent = ''; $('kareler').replaceChildren(); });

/** The counted days as boxes, a week per column; a range that would not fit is told in words only. */
function kareler(ilk, son, tatil) {
  const kap = $('kareler');
  const adet = Math.round((son - ilk) / 864e5) + 1;
  if (adet < 1 || adet > 92) { kap.replaceChildren(); return; }
  const eski = kap.children.length;
  const bosluk = (ilk.getDay() + 6) % 7;
  kap.replaceChildren(...Array.from({ length: bosluk }, () => el('i', 'yok')), ...Array.from({ length: adet }, (_, i) => {
    const d = new Date(ilk.getFullYear(), ilk.getMonth(), ilk.getDate() + i);
    return el('i', tatil.has(yaz(d)) ? 'tatil' : d.getDay() % 6 ? 'is' : 'hafta');
  }));
  [...kap.children].slice(eski > bosluk ? eski : 0).forEach((k, i) => oyna(k, [{ transform: 'scale(0)' }, { transform: 'none' }], { duration: 220, delay: Math.min(i * 14, 900), fill: 'backwards' }));
}

const ORNEK = { iban: 'TR33 0006 1005 1978 6457 8413 26', vkn: '1234567890', tckn: '10000000146' };
const kimlik = kagit($('kimlik'), async (f, sessiz) => {
  if (!f.get('deger').trim()) throw new Error('Bir numara yazın.');
  const r = await arac('validate_identifier', { type: f.get('tip'), value: f.get('deger') }, sessiz);
  return () => {
    const d = $('damga');
    const once = d.textContent;
    d.textContent = r.isValid ? 'Tutuyor' : 'Tutmuyor';
    d.classList.toggle('kotu', !r.isValid);
    if (once !== d.textContent) damgala(d, $('kimlik'));
    $('kimliknot').textContent = r.isValid ? 'Kontrol hanesi doğru. Numaranın kime ait olduğuna bakılmaz.' : r.reason;
  };
}, (neden) => { $('damga').textContent = ''; $('kimliknot').textContent = neden; });
const deger = $('kimlik').elements.deger;
for (const tip of $('kimlik').querySelectorAll('[name="tip"]')) tip.addEventListener('change', () => { deger.value = ORNEK[tip.value]; });
$('duzelt').addEventListener('click', () => { deger.value = ORNEK[$('kimlik').elements.tip.value]; if (sunucu) kimlik(); });
$('boz').addEventListener('click', () => {
  const yer = [...deger.value].map((c, i) => (/\d/.test(c) ? i : -1)).filter((i) => i > 5);
  if (!yer.length) return;
  const i = yer[Math.floor(Math.random() * yer.length)];
  deger.value = deger.value.slice(0, i) + ((Number(deger.value[i]) + 1 + Math.floor(Math.random() * 8)) % 10) + deger.value.slice(i + 1);
  oyna(deger, [{ transform: 'none' }, { transform: 'translateX(-5px)' }, { transform: 'translateX(4px)' }, { transform: 'none' }], { duration: 220, easing: 'linear' });
  if (sunucu) kimlik();
});

const bugun = new Date();
$('sayac').elements.bas.value = yaz(bugun);
$('sayac').elements.son.value = yaz(new Date(bugun.getFullYear(), bugun.getMonth(), bugun.getDate() + 30));
bas($('yaprak'), gun);

// While the server is on its way the calendar catches up with today, a leaf for every tenth.
let dusen = 0;
function yetis(oran) {
  $('durum').textContent = oran < 1 ? `Sunucu iniyor, %${Math.floor(oran * 100)}` : 'Sunucu açılıyor…';
  for (const n = Math.floor(oran * 10); dusen < n && dusen < 9; dusen++) {
    const d = new Date(gun.getFullYear(), gun.getMonth(), gun.getDate() - 9 + dusen);
    if (hareketsiz()) continue;
    const y = kopya(d);
    oyna(y, [{ transform: 'none', opacity: 1 }, { transform: 'rotate(6deg)', opacity: 1, offset: .22 }, { transform: `translate(${-2 - dusen % 2 * 4}rem, 58vh) rotate(24deg)`, opacity: 0 }], { duration: 720, easing: 'cubic-bezier(.4, 0, .9, .6)', fill: 'forwards' }).then(() => y.remove());
  }
}

try {
  const s = await calistir('arac', 'TrBizInBrowser', yetis);
  s.Start(new URL('kurlar/', KOK).href);
  sunucu = s;
  const { istek, yanit } = await sor('initialize', { protocolVersion: '2025-11-25', capabilities: {}, clientInfo: { name: 'takvim-masasi', version: '1' } });
  await sunucu.Ask(JSON.stringify({ jsonrpc: '2.0', method: 'notifications/initialized' }));
  const liste = (await sor('tools/list', {})).yanit.result.tools;
  dok('gelen', metin(yanit.result.serverInfo) + ', ' + liste.length + ' araç: ' + liste.map((a) => a.name).join(', '));
  dok('giden', metin(istek));
  const isler = await arac('calculate_withholding', { amount: '1', vatRate: '20' }, true);
  $('fatura').elements.is.append(...isler.options.map((o) => new Option(`${o.name} (${o.ratio})`, o.code)));
  $('durum').textContent = `Sunucu açık, ${liste.length} araç hazır.`;
  await yaprak(true);
  await Promise.all([kimlik(true), sayac(true), doviz(true)]);
  await fatura();
} catch (hata) {
  console.error(hata);
  $('durum').textContent = 'Sunucu bu tarayıcıda açılamadı. Güncel bir Chrome, Edge, Firefox ya da Safari ile deneyin.';
}
