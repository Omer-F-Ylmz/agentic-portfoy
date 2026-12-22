// Runs before the first paint: remembers the first visit and carries the door between pages for the view transition.
const evrak = {
  al(ad) { try { return sessionStorage.getItem(ad); } catch { return null; } },
  koy(ad, deger) { try { sessionStorage.setItem(ad, deger); } catch { /* storage is off; the page still works */ } },
};
const govde = document.documentElement;
govde.classList.add('js');
if (govde.dataset.vakit) {
  const saat = new Date().getHours();
  govde.dataset.vakit = saat >= 7 && saat < 17 ? 'gunduz' : saat >= 20 || saat < 6 ? 'gece' : 'aksam';
  if (!evrak.al('sokak')) govde.classList.add('acilis');
  evrak.koy('sokak', '1');
}

const derinlik = (yol) => yol.split('/').filter(Boolean).length;
function gecis(nereden, nereye) {
  const [a, b] = [derinlik(nereden.pathname), derinlik(nereye.pathname)];
  return a < b ? 'gir' : a > b ? 'cik' : 'yan';
}
addEventListener('click', (e) => {
  const kapi = e.target instanceof Element && e.target.closest('a[href]');
  if (!kapi) return;
  const k = kapi.getBoundingClientRect();
  evrak.koy('kapi', `${Math.round((k.left + k.width / 2) / innerWidth * 100)}% ${Math.round(Math.min(k.bottom - Math.min(k.height / 2, 60), innerHeight) / innerHeight * 100)}%`);
});
addEventListener('pagereveal', (e) => {
  const once = globalThis.navigation?.activation?.from?.url;
  if (!e.viewTransition || !once) return;
  const tur = gecis(new URL(once), new URL(location.href));
  govde.dataset.gecis = tur;
  const [x, y] = (evrak.al(tur === 'cik' ? 'giris' : 'kapi') ?? '50% 60%').split(' ');
  if (tur === 'gir') evrak.koy('giris', `${x} ${y}`);
  if (tur !== 'yan') { govde.style.setProperty('--kx', x); govde.style.setProperty('--ky', y); }
  e.viewTransition.ready.catch(() => {});
  e.viewTransition.finished.catch(() => {}).then(() => { delete govde.dataset.gecis; });
});
