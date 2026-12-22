const kok = document.documentElement;
const saat = new Date().getHours();
const vakit = saat >= 7 && saat < 17 ? 'gunduz' : saat >= 20 || saat < 6 ? 'gece' : 'aksam';
const dugme = document.getElementById('vakit');

function kur(v) {
  kok.dataset.vakit = v;
  dugme.textContent = v === 'gece' ? 'Sabah olsun' : 'Gece olsun';
}
kur(vakit);
dugme.addEventListener('click', () => kur(kok.dataset.vakit === 'gece' ? 'gunduz' : 'gece'));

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
