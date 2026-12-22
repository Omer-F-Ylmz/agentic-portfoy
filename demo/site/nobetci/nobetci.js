import { el } from '../ortak/cekirdek.js';
import { hareketsiz, oyna } from '../ortak/hareket.js';
import { Uygulama, Pencere } from '../ortak/pencere.js';

const $ = (id) => document.getElementById(id);
const roller = [...document.querySelectorAll('[data-rol]')];
const uygulama = new Uygulama('nobetci', (oran) => {
  $('oran').value = oran;
  $('soz').textContent = oran < 1 ? `Program iniyor, %${Math.floor(oran * 100)}` : 'Program indi, bina hazırlanıyor…';
});
const pencere = new Pencere($('sayfa'), uygulama);
let rol = 'sakin';
let mesgul = false;

function doldur(mesaj) {
  const s = $('sayfa').contentDocument;
  const alan = (ad) => s.querySelector(`[name="${ad}"]`);
  if (!alan('Message')) return;
  if (alan('Block')) alan('Block').value = 'A';
  alan('No').value ||= '9';
  alan('Code').value ||= 'CNAR-2026';
  if (mesaj) { alan('Message').value = mesaj; s.querySelector('main button').focus(); }
}

const yaz = (metin, etiket = metin) => ({ etiket, is: async () => { if (!pencere.yol.startsWith('/?') && pencere.yol !== '/') await pencere.git('/'); doldur(metin); } });
const git = (etiket, yol) => ({ etiket, is: () => pencere.git(yol) });

async function gonder(sayfa, yol, alanlar) {
  const r = await uygulama.iste('GET', sayfa);
  const jeton = /name="__RequestVerificationToken"[^>]*value="([^"]+)"/.exec(r.Text)[1];
  return pencere.git(yol, 'POST', 'application/x-www-form-urlencoded', new TextEncoder().encode(new URLSearchParams({ ...alanlar, __RequestVerificationToken: jeton }).toString()));
}

async function ekstre() {
  const ornek = await uygulama.iste('GET', '/panel/banka?handler=Sample');
  const sayfa = await uygulama.iste('GET', '/panel/banka');
  const form = new FormData();
  form.set('__RequestVerificationToken', /name="__RequestVerificationToken"[^>]*value="([^"]+)"/.exec(sayfa.Text)[1]);
  form.set('file', new File([ornek.Text], 'ekstre.csv', { type: 'text/csv' }));
  const istek = new Response(form);
  await pencere.git('/panel/banka?handler=Upload', 'POST', istek.headers.get('Content-Type'), new Uint8Array(await istek.arrayBuffer()));
  soyle('Ekstre eşleşti. Dairesi açıklamadan belli olanı kod kendisi yazdı, kalanını size sordu.');
}

async function harcama() {
  const liste = new DOMParser().parseFromString((await uygulama.iste('GET', '/panel/isler')).Text, 'text/html');
  const isYolu = liste.querySelector('td a[href^="/panel/isler/"]')?.getAttribute('href');
  if (!isYolu) return soyle('Açık iş kalmadı. Önce sakin olarak bir arıza bildirin.');
  const isSayfasi = () => uygulama.iste('GET', isYolu).then((r) => new DOMParser().parseFromString(r.Text, 'text/html'));
  let s = await isSayfasi();
  const usta = s.querySelector('form[action*="Quote"] select option')?.value;
  if (!usta) return soyle('Bu iş kapanmış. İşler sayfasından açık bir iş seçin.');
  await gonder(isYolu, isYolu + '?handler=Quote', { vendorId: usta, amount: '18.500', note: 'parça ve işçilik' });
  s = await isSayfasi();
  const teklif = [...s.querySelectorAll('[name="quoteId"]')].at(-1)?.value;
  await gonder(isYolu, isYolu + '?handler=Spend', { quoteId: teklif });
  await pencere.git('/panel/onaylar');
  [...$('sayfa').contentDocument.querySelectorAll('.proposal')].find((k) => k.textContent.includes('18.500'))?.scrollIntoView({ block: 'center' });
  soyle('18.500 TL tek imza sınırını aşıyor. Siz istediniz, ama denetçi de onaylamadan harcama işlenmez.');
}

const ROL = {
  sakin: {
    soz: 'A-9 numaralı dairede oturuyorsunuz. Ne oldu?',
    yol: '/',
    isler: [yaz('Asansörde mahsur kaldık, iki kişiyiz, kapı açılmıyor'), yaz('Mutfak tavanından su damlıyor, üst kattan geliyor'), yaz('Merdiven boşluğunda çürük yumurta gibi kokuyor, başım dönüyor', 'Çürük yumurta gibi kokuyor'), yaz('Giriş katındaki lamba üç gündür yanmıyor')],
  },
  yonetici: {
    soz: 'Yöneticisiniz. Sarı pencere açık iş, inik panjur gecikmiş aidat.',
    yol: '/panel',
    isler: [git('Bekleyen önerilere bak', '/panel/onaylar'), { etiket: 'Örnek banka ekstresini yükle', is: ekstre }, { etiket: '18.500 TL’lik harcama iste', is: harcama }, git('Kayıt zincirini denetle', '/panel/kayitlar')],
  },
  denetci: {
    soz: 'Denetçisiniz. Her şeyi görürsünüz, yalnız ikinci imzayı atarsınız.',
    yol: '/panel/onaylar',
    isler: [git('İmza bekleyenler', '/panel/onaylar'), git('Kayıt zincirini denetle', '/panel/kayitlar'), git('Aidat tablosu', '/panel/aidat')],
  },
};

function soyle(metin, isler) {
  $('soz').textContent = metin;
  if (!isler) return;
  $('isler').replaceChildren(...isler.map(({ etiket, is }) => {
    const b = el('button', '', etiket);
    b.type = 'button';
    b.addEventListener('click', () => tek(is));
    return b;
  }));
}

async function tek(is) {
  if (mesgul) return;
  mesgul = true;
  document.body.setAttribute('aria-busy', 'true');
  try { await is(); } catch (hata) { console.error(hata); soyle('Bu adım yarıda kaldı. Sayfayı yenileyip yeniden deneyin.'); } finally { mesgul = false; document.body.removeAttribute('aria-busy'); }
}

const KAT = { sakin: ['3', 3], denetci: ['1', 1], yonetici: ['Z', 0] };
let seferler = 0;
const KAPI = [{ transform: 'scaleX(0)' }, { transform: 'none' }];

/** Whoever changes roles takes the lift: the doors close on one flat and open on another floor. */
async function asansor(nereden, nereye, yolculuk) {
  if (nereden === nereye || hareketsiz()) return yolculuk();
  const kapilar = [...$('asansor').querySelectorAll('span')], kat = $('kat');
  const sefer = ++seferler;
  for (const k of kapilar) for (const a of k.getAnimations()) a.cancel();
  kat.textContent = KAT[nereden][0];
  $('asansor').hidden = false;
  try {
    await Promise.all(kapilar.map((k) => oyna(k, KAPI, { duration: 260, easing: 'cubic-bezier(.4, 0, .2, 1)' })));
    const asagi = KAT[nereye][1] < KAT[nereden][1];
    kat.textContent = `${asagi ? '▼' : '▲'} ${KAT[nereden][0]}`;
    await Promise.all([yolculuk(), oyna(kat, [{ transform: 'none' }, { transform: `translateY(${asagi ? 5 : -5}px)` }, { transform: 'none' }], { duration: 460 })]);
    kat.textContent = KAT[nereye][0];
  } finally {
    // Nobody waits for the doors: the buttons of the new role work while they open.
    Promise.all(kapilar.map((k) => oyna(k, KAPI, { duration: 340, delay: 120, direction: 'reverse', easing: 'cubic-bezier(.4, 0, .2, 1)', fill: 'both' }))).then(() => {
      if (sefer !== seferler) return;
      $('asansor').hidden = true;
      for (const k of kapilar) for (const a of k.getAnimations()) a.cancel();
    });
  }
}

async function ol(yeni) {
  const eski = rol;
  await asansor($('bekle') ? yeni : eski, yeni, async () => {
    if (rol !== 'sakin') await cikis();
    rol = yeni;
    for (const b of roller) b.setAttribute('aria-pressed', String(b.dataset.rol === rol));
    if (rol !== 'sakin') await uygulama.form('/panel/giris', { Name: rol, Password: 'deneme-sitesi' });
    await pencere.git(ROL[rol].yol);
    soyle(ROL[rol].soz, ROL[rol].isler);
  });
}

/** The front door opens and the visitor walks in. */
async function gir() {
  const kapi = $('bekle');
  const [sol, sag] = kapi.querySelectorAll('.kanat');
  kapi.classList.add('acik');
  const ac = { duration: 520, fill: 'forwards', easing: 'cubic-bezier(.4, 0, .2, 1)' };
  await Promise.all([oyna(sol, [{ transform: 'none' }, { transform: 'scaleX(.16)' }], ac), oyna(sag, [{ transform: 'none' }, { transform: 'scaleX(.16)' }], ac),
    oyna(kapi, [{ transform: 'none', opacity: 1 }, { transform: 'scale(2.6)', opacity: 0 }], { duration: 520, delay: 300, fill: 'forwards', easing: 'cubic-bezier(.6, 0, .9, .6)' })]);
  kapi.remove();
}

async function cikis() {
  const r = await uygulama.iste('GET', '/panel');
  const jeton = /name="__RequestVerificationToken"[^>]*value="([^"]+)"/.exec(r.Text)?.[1];
  if (jeton) await uygulama.iste('POST', '/panel/cikis', 'application/x-www-form-urlencoded', new TextEncoder().encode(new URLSearchParams({ __RequestVerificationToken: jeton }).toString()));
}

for (const b of roller) b.addEventListener('click', () => tek(() => ol(b.dataset.rol)));

pencere.addEventListener('acildi', async () => {
  if (rol !== 'sakin') return;
  doldur();
  if (!$('sayfa').contentDocument.querySelector('.keytag')) return;
  await uygulama.calis();
  soyle('Bildirim ulaştı. Nöbetçi konusunu, yerini ve aciliyetini ayırdı.', [{ etiket: 'Yönetici olup gör', is: () => ol('yonetici') }, git('Bir bildirim daha yaz', '/')]);
});

try {
  await uygulama.hazir;
  $('sayfa').hidden = false;
  await ol('sakin');
  await gir();
} catch (hata) {
  console.error(hata);
  soyle('Program bu tarayıcıda açılamadı. Güncel bir Chrome, Edge, Firefox ya da Safari ile deneyin.');
}
