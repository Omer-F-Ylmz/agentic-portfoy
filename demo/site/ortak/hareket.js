import { el } from './cekirdek.js';

const az = matchMedia('(prefers-reduced-motion: reduce)');
export const hareketsiz = () => az.matches;
export const AGIR = 'cubic-bezier(.2, .9, .25, 1)';

/** Plays keyframes on an element and always settles, also when the element leaves the page or motion is off. */
export function oyna(eleman, kareler, secenek) {
  if (az.matches || !eleman?.animate) return Promise.resolve();
  return eleman.animate(kareler, { easing: AGIR, ...secenek }).finished.catch(() => {});
}

/** A rubber stamp comes down on the paper and the paper gives a little. */
export function damgala(damga, kagit) {
  const donus = getComputedStyle(damga).transform;
  const yer = donus === 'none' ? '' : donus + ' ';
  oyna(damga, [{ opacity: 0, transform: yer + 'scale(2.1)' }, { opacity: 1, transform: yer + 'scale(.94)', offset: .7 }, { opacity: 1, transform: yer + 'scale(1)' }], { duration: 260, easing: 'cubic-bezier(.6, 0, 1, .7)' });
  if (kagit) oyna(kagit, [{ transform: 'none' }, { transform: 'translateY(3px)' }, { transform: 'none' }], { duration: 160, delay: 180 });
}

/** Writes a number like the wheels of a meter: only the digits that changed turn.
    The text itself is there from the start; the wheels are drawn from data-d and are no text at all. */
export function cevir(kap, metin) {
  const eski = kap.dataset.yazi ?? '';
  if (eski === metin && kap.textContent) return;
  kap.dataset.yazi = metin;
  if (az.matches || !eski || !metin || !kap.animate) { kap.textContent = metin; return; }
  const goz = el('span', 'cark');
  goz.setAttribute('aria-hidden', 'true');
  const isler = [];
  const isaret = (sinif, c) => { const n = el('span', sinif); n.dataset.d = c; return n; };
  [...metin].forEach((c, i) => {
    const e = eski[eski.length - metin.length + i];
    if (!/\d/.test(c) || c === e) { goz.append(isaret('', c)); return; }
    const bas = /\d/.test(e ?? '') ? Number(e) : 0;
    const son = Number(c);
    const yukari = son > bas;
    const adim = Math.abs(son - bas) || 1;
    const hane = el('span', 'hane');
    const serit = el('span', 'serid');
    const dizi = Array.from({ length: adim + 1 }, (_, n) => (yukari ? bas + n : son + n));
    for (const d of dizi) serit.append(isaret('', d));
    hane.append(isaret('yertut', c), serit);
    goz.append(hane);
    const pay = -100 * adim / (adim + 1);
    isler.push(oyna(serit, yukari ? [{ transform: 'none' }, { transform: `translateY(${pay}%)` }] : [{ transform: `translateY(${pay}%)` }, { transform: 'none' }], { duration: 420 + 45 * (metin.length - i), fill: 'forwards' }));
  });
  kap.replaceChildren(el('span', 'sr', metin), goz);
  Promise.all(isler).then(() => { if (kap.dataset.yazi === metin && kap.contains(goz)) kap.textContent = metin; });
}
