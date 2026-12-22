import { KOK, el } from '../ortak/cekirdek.js';
import { hareketsiz, oyna } from '../ortak/hareket.js';
import { Uygulama, Pencere } from '../ortak/pencere.js';

const $ = (id) => document.getElementById(id);
const ana = document.querySelector('main');
const dugmeler = [...document.querySelectorAll('.secici button')];

function ac(taraf) {
  ana.dataset.acik = taraf;
  for (const b of dugmeler) b.setAttribute('aria-pressed', String(b.dataset.taraf === taraf));
  if (taraf === 'defter') {
    $('yeni').hidden = true;
    requestAnimationFrame(sonYazilan);
  }
}
// A page that is not on the screen cannot be scrolled, so on a phone this waits for the book to be opened.
function sonYazilan() { $('defter').contentDocument.querySelector('.yeni')?.scrollIntoView({ block: 'center' }); }
for (const b of dugmeler) b.addEventListener('click', () => ac(b.dataset.taraf));

/** The cover of the book turns on its spine. */
async function kapakAc() {
  const bekle = $('bekle');
  bekle.classList.add('acik');
  await Promise.all([
    oyna(bekle.querySelector('.kapak'), [{ transform: 'perspective(1400px) rotateY(0)' }, { transform: 'perspective(1400px) rotateY(-104deg)' }], { duration: 760, fill: 'forwards', easing: 'cubic-bezier(.5, 0, .3, 1)' }),
    oyna(bekle, [{ opacity: 1 }, { opacity: 0 }], { duration: 320, delay: 440, fill: 'forwards', easing: 'linear' }),
  ]);
  bekle.remove();
}

/** The right page of the book is turned when another part of it is opened. */
let bolum;
function sayfaCevir({ detail }) {
  const yeni = detail.yol.split('?')[0];
  const eski = bolum;
  bolum = yeni;
  if (!eski || eski === yeni || hareketsiz() || $('defter').hidden) return;
  // Under this width the book lies open on a single page.
  const y = el('span', $('defter').clientWidth < 1088 ? 'yaprak tek' : 'yaprak');
  y.setAttribute('aria-hidden', 'true');
  $('defter').after(y);
  oyna(y, [{ transform: 'perspective(1600px) rotateY(0)' }, { transform: 'perspective(1600px) rotateY(-100deg)' }], { duration: 460, easing: 'cubic-bezier(.45, 0, .55, 1)', fill: 'forwards' }).then(() => y.remove());
}

/** The approved card leaves the chat and lands on its line in the book; on a phone it goes to the tab of the book. */
async function ucur(kart, satir) {
  const kaynak = $('musteri').getBoundingClientRect(), k = kart?.getBoundingClientRect();
  if (hareketsiz() || !k?.width || !kaynak.width) return;
  const kitap = $('defter').getBoundingClientRect(), s = satir.getBoundingClientRect();
  const hedef = kitap.width ? { x: kitap.left + s.left, y: kitap.top + Math.min(Math.max(s.top, 0), kitap.height - 60), en: s.width } : (() => { const d = dugmeler[1].getBoundingClientRect(); return { x: d.left, y: d.top, en: d.width }; })();
  const f = el('div', 'ucan');
  f.setAttribute('aria-hidden', 'true');
  for (const d of [...kart.querySelectorAll('dd')].slice(0, 3)) f.append(el('span', '', d.textContent));
  document.body.append(f);
  const b = f.getBoundingClientRect();
  const x0 = kaynak.left + k.left, y0 = kaynak.top + Math.max(k.top, 0), x1 = hedef.x + Math.max(0, (hedef.en - b.width) / 3), y1 = hedef.y;
  await oyna(f, [
    { transform: `translate(${x0}px, ${y0}px) rotate(0)`, opacity: 0 },
    { transform: `translate(${x0}px, ${y0 - 14}px) rotate(-2deg)`, opacity: 1, offset: .16 },
    { transform: `translate(${(x0 + x1) / 2}px, ${Math.min(y0, y1) - 70}px) rotate(5deg)`, opacity: 1, offset: .56, easing: 'cubic-bezier(.5, 0, .8, .5)' },
    { transform: `translate(${x1}px, ${y1}px) rotate(0)`, opacity: 1, offset: .93 },
    { transform: `translate(${x1}px, ${y1}px) scale(.97)`, opacity: 0 },
  ], { duration: 980, easing: 'cubic-bezier(.3, 0, .5, 1)' });
  f.remove();
}

const uygulama = new Uygulama('esnaf', (oran) => {
  $('oran').value = oran;
  $('durum').textContent = oran < 1 ? `Program iniyor, %${Math.floor(oran * 100)}` : 'Defter açılıyor';
});

const musteri = new Pencere($('musteri'), uygulama);
const defter = new Pencere($('defter'), uygulama);
defter.addEventListener('acildi', sayfaCevir);
const sayfa = await (await fetch(new URL('_web/index.html', KOK))).text();
await musteri.goster(sayfa.replace('data-title=', 'data-note="Deneme salonu: yazdıklarınız bu sekmeden çıkmaz. Uydurma bir ad ve telefon yazabilirsiniz." data-title='), '/');

musteri.git = (yol) => { ac('defter'); return defter.git(yol); };

try {
  await uygulama.hazir;
  await uygulama.form('/admin/login', { Username: 'yonetici', Password: 'deneme-sitesi' });
  await defter.git('/admin');
  $('defter').hidden = false;
  await kapakAc();
} catch (hata) {
  console.error(hata);
  $('durum').textContent = 'Program bu tarayıcıda açılamadı. Güncel bir Chrome, Edge, Firefox ya da Safari ile deneyin.';
}

const GOREV = {
  list_services: 'Hizmetleri ve fiyatları okudu', find_slots: 'Boş saatleri hesapladı', search_knowledge: 'Salonun belgelerinde aradı', my_appointments: 'Randevuyu kod ve telefonla buldu',
  prepare_booking: 'Randevuyu hazırladı, onay bekliyor', prepare_cancel: 'İptali hazırladı, onay bekliyor', prepare_reschedule: 'Saat değişikliğini hazırladı, onay bekliyor', handoff_to_human: 'Salona not bıraktı',
};
const kisalt = (x) => { const t = typeof x === 'string' ? x : JSON.stringify(x); return t.length > 260 ? t.slice(0, 260) + '…' : t; };

$('musteri').contentDocument.addEventListener('esnaf-yanit', async ({ detail }) => {
  const isler = uygulama.araclar();
  const liste = $('araclar');
  liste.replaceChildren();
  for (const { arac, girdi, cikti } of isler) {
    const satir = el('li');
    satir.append(el('b', '', arac), el('span', '', GOREV[arac] + (Object.keys(girdi).length ? ': ' + kisalt(girdi) : '')), el('span', '', kisalt(cikti)));
    liste.append(satir);
  }
  const ozet = $('ozet');
  if (detail.card?.kind === 'oldu') {
    ozet.textContent = 'onayınızı model değil kod işledi, randevu deftere yazıldı';
    liste.append(el('li', 'not', '“Evet” bir modele sorulmadı. Bekleyen tek işlem belliydi; kod onu uyguladı ve yanıtı da kod yazdı.'));
  } else if (isler.length) {
    ozet.replaceChildren('son mesajda ', ...isler.flatMap(({ arac }, i) => [i ? ', ' : '', el('code', '', arac)]), ' çalıştı');
  } else {
    ozet.textContent = 'son mesajda araç gerekmedi';
  }
  if (detail.card?.kind === 'oldu' || detail.handedOff) {
    await defter.git('/admin');
    const satir = detail.card?.code && $('defter').contentDocument.querySelector(`[data-kod="${detail.card.code}"]`);
    if (satir) {
      satir.scrollIntoView({ block: 'center' });
      satir.style.opacity = '0';
      try { await ucur([...$('musteri').contentDocument.querySelectorAll('.esnaf-kart.oldu')].at(-1), satir); } finally { satir.style.opacity = ''; }
      satir.classList.add('yeni');
    }
    sonYazilan();
    if (getComputedStyle(document.querySelector('.secici')).display !== 'none' && ana.dataset.acik !== 'defter') $('yeni').hidden = false;
  }
});
