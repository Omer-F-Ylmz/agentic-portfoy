const kok = document.documentElement;
const dugme = document.getElementById('vakit');
const dur = document.getElementById('dur');

function kur(v) {
  kok.dataset.vakit = v;
  dugme.textContent = v === 'gece' ? 'Sabah olsun' : 'Gece olsun';
}
kur(kok.dataset.vakit);
dugme.addEventListener('click', () => kur(kok.dataset.vakit === 'gece' ? 'gunduz' : 'gece'));

function durdur(evet) {
  kok.classList.toggle('dur', evet);
  dur.textContent = evet ? 'Sokağı yürüt' : 'Sokağı durdur';
}
const hatirla = (ad, deger) => { try { return deger === undefined ? localStorage.getItem(ad) : localStorage.setItem(ad, deger); } catch { return null; } };
durdur(hatirla('sokak-dur') === '1');
dur.addEventListener('click', () => { const evet = !kok.classList.contains('dur'); durdur(evet); hatirla('sokak-dur', evet ? '1' : '0'); });
dur.hidden = matchMedia('(prefers-reduced-motion: reduce)').matches;

for (const y of document.querySelectorAll('.yaprak')) y.textContent = String(new Date().getDate());

const soz = document.getElementById('soz');
const hep = soz.textContent;
for (const kapi of document.querySelectorAll('.kapi')) {
  const bina = document.getElementById(kapi.dataset.bina);
  const ac = () => { bina.classList.add('acik'); soz.textContent = kapi.dataset.soz; };
  const kapa = () => { bina.classList.remove('acik'); soz.textContent = hep; };
  kapi.addEventListener('pointerenter', ac);
  kapi.addEventListener('pointerleave', kapa);
  kapi.addEventListener('focus', ac);
  kapi.addEventListener('blur', kapa);
}

// A shop opens its shutter when someone walks up to it; nothing moves while nobody can see it.
const vitrinler = [...document.querySelectorAll('.vitrin')];
const sahne = document.querySelector('.sahne');
const bant = document.querySelector('.bant');
const gorunen = new Set();
const bak = new IntersectionObserver((kayit) => {
  for (const k of kayit) {
    gorunen[k.isIntersecting ? 'add' : 'delete'](k.target);
    if (k.target === bant) bant.classList.toggle('uyur', !k.isIntersecting);
  }
  kok.classList.toggle('uyku', ![sahne, ...vitrinler].some((v) => gorunen.has(v)));
});
const yaklas = new IntersectionObserver((kayit) => {
  for (const k of kayit) if (k.isIntersecting) { k.target.classList.remove('kapali'); yaklas.unobserve(k.target); }
}, { threshold: .6 });
for (const v of vitrinler) {
  if (v.getBoundingClientRect().top > innerHeight * .8) v.classList.add('kapali');
  yaklas.observe(v);
  bak.observe(v);
}
bak.observe(sahne);
bak.observe(bant);
