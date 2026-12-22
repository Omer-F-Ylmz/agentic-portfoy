import { KOK, calistir, el } from '../ortak/cekirdek.js';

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

async function yaprak(sessiz = false) {
  const t = yaz(gun);
  $('tarih').value = t;
  const s = $('yaprak');
  s.querySelector('.ay').textContent = gun.toLocaleDateString('tr-TR', { month: 'long', year: 'numeric' });
  s.querySelector('.sayi').textContent = String(gun.getDate());
  s.querySelector('.gun').textContent = gun.toLocaleDateString('tr-TR', { weekday: 'long' });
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

function gunGec(n) {
  if (n > 0) {
    const eski = $('yaprak').cloneNode(true);
    eski.removeAttribute('id');
    eski.setAttribute('aria-hidden', 'true');
    eski.classList.add('dusen');
    eski.addEventListener('animationend', () => eski.remove());
    $('kart').append(eski);
  }
  gun = new Date(gun.getFullYear(), gun.getMonth(), gun.getDate() + n);
  yaprak();
}
$('ileri').addEventListener('click', () => gunGec(1));
$('geri').addEventListener('click', () => gunGec(-1));
$('tarih').addEventListener('change', () => { if ($('tarih').validity.valid && $('tarih').value) { gun = oku($('tarih').value); yaprak(); } });

function kagit(form, is) {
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
      if (no === sira && yanlis) yanlis.textContent = hata.message;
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
    const satir = (ad, tutar, sinif = '') => { const d = el('div', sinif); d.append(el('dt', '', ad), el('dd', '', tutar + ' TL')); return d; };
    $('fis').replaceChildren(
      satir('KDV hariç', para(kdv.net)), satir(`KDV %${kdv.ratePercent}`, para(kdv.vat)),
      ...(t ? [satir('Fatura toplamı', para(t.totalInvoice)), satir(`Alıcının yatıracağı KDV (${t.ratio})`, '−' + para(t.withheldVat), 'eksi'), satir('Size ödenecek', para(t.totalPaidToSeller), 'son')] : [satir('Toplam', para(kdv.gross), 'son')]));
    $('faturanot').textContent = t ? `Dayanak: KDV Genel Uygulama Tebliği ${t.section}. ${t.note}` : '';
  };
});

const doviz = kagit($('doviz'), async (f, sessiz) => {
  const r = await arac('convert_currency', { amount: f.get('tutar'), from: f.get('nereden'), to: f.get('nereye') }, sessiz);
  return () => {
    $('kur').textContent = `${para(r.result)} ${r.to === 'TRY' ? 'TL' : r.to}`;
    $('kurnot').textContent = `TCMB döviz alış, ${uzun(r.bulletinDate)} bülteni. 1 ${r.from === 'TRY' ? 'TL' : r.from} = ${r.effectiveRate.toLocaleString('tr-TR', { maximumFractionDigits: 6 })} ${r.to === 'TRY' ? 'TL' : r.to}`;
  };
});

const sayac = kagit($('sayac'), async (f, sessiz) => {
  if (!f.get('bas') || !f.get('son')) return;
  const r = await arac('business_days_between', { start: f.get('bas'), end: f.get('son') }, sessiz);
  return () => {
    $('gunler').textContent = `${r.businessDays} iş günü`;
    $('gunnot').textContent = [r.weekendDays && `${r.weekendDays} gün hafta sonu`, r.weekdayHolidays.length && `sayılmayan tatiller: ${r.weekdayHolidays.map((h) => h.name).join(', ')}`, r.halfDays && `${r.halfDays} yarım gün iş günü sayıldı`].filter(Boolean).join('; ');
  };
});

const ORNEK = { iban: 'TR33 0006 1005 1978 6457 8413 26', vkn: '1234567890', tckn: '10000000146' };
const kimlik = kagit($('kimlik'), async (f, sessiz) => {
  const r = await arac('validate_identifier', { type: f.get('tip'), value: f.get('deger') }, sessiz);
  return () => {
    $('damga').textContent = r.isValid ? 'Tutuyor' : 'Tutmuyor';
    $('damga').classList.toggle('kotu', !r.isValid);
    $('kimliknot').textContent = r.isValid ? 'Kontrol hanesi doğru. Numaranın kime ait olduğuna bakılmaz.' : r.reason;
  };
});
const deger = $('kimlik').elements.deger;
for (const tip of $('kimlik').querySelectorAll('[name="tip"]')) tip.addEventListener('change', () => { deger.value = ORNEK[tip.value]; });
$('duzelt').addEventListener('click', () => { deger.value = ORNEK[$('kimlik').elements.tip.value]; if (sunucu) kimlik(); });
$('boz').addEventListener('click', () => {
  const yer = [...deger.value].map((c, i) => (/\d/.test(c) ? i : -1)).filter((i) => i > 5);
  if (!yer.length) return;
  const i = yer[Math.floor(Math.random() * yer.length)];
  deger.value = deger.value.slice(0, i) + ((Number(deger.value[i]) + 1 + Math.floor(Math.random() * 8)) % 10) + deger.value.slice(i + 1);
  if (sunucu) kimlik();
});

const bugun = new Date();
$('sayac').elements.bas.value = yaz(bugun);
$('sayac').elements.son.value = yaz(new Date(bugun.getFullYear(), bugun.getMonth(), bugun.getDate() + 30));
$('yaprak').querySelector('.ay').textContent = gun.toLocaleDateString('tr-TR', { month: 'long', year: 'numeric' });
$('yaprak').querySelector('.sayi').textContent = String(gun.getDate());
$('yaprak').querySelector('.gun').textContent = gun.toLocaleDateString('tr-TR', { weekday: 'long' });

try {
  const s = await calistir('arac', 'TrBizInBrowser', (oran) => { $('durum').textContent = oran < 1 ? `Sunucu iniyor, %${Math.floor(oran * 100)}` : 'Sunucu açılıyor…'; });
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
