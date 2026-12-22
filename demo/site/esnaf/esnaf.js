import { KOK, el } from '../ortak/cekirdek.js';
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

const uygulama = new Uygulama('esnaf', (oran) => {
  $('oran').value = oran;
  $('durum').textContent = oran < 1 ? `Program iniyor, %${Math.floor(oran * 100)}` : 'Defter açılıyor';
});

const musteri = new Pencere($('musteri'), uygulama);
const defter = new Pencere($('defter'), uygulama);
const sayfa = await (await fetch(new URL('_web/index.html', KOK))).text();
await musteri.goster(sayfa.replace('data-title=', 'data-note="Deneme salonu: yazdıklarınız bu sekmeden çıkmaz. Uydurma bir ad ve telefon yazabilirsiniz." data-title='), '/');

musteri.git = (yol) => { ac('defter'); return defter.git(yol); };

try {
  await uygulama.hazir;
  await uygulama.form('/admin/login', { Username: 'yonetici', Password: 'deneme-sitesi' });
  await defter.git('/admin');
  $('defter').hidden = false;
  $('bekle').remove();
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
    if (detail.card?.code) $('defter').contentDocument.querySelector(`[data-kod="${detail.card.code}"]`)?.classList.add('yeni');
    sonYazilan();
    if (getComputedStyle(document.querySelector('.secici')).display !== 'none' && ana.dataset.acik !== 'defter') $('yeni').hidden = false;
  }
});
