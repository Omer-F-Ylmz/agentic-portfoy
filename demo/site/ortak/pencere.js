import { KOK, calistir } from './cekirdek.js';

export class Uygulama {
  #sinif;
  #sira = Promise.resolve();
  #hazir;

  constructor(ad, ilerle) {
    this.#hazir = calistir('web', 'InBrowser', ilerle).then(async (s) => { ilerle(1); await s.Start(ad); this.#sinif = s; });
  }

  get hazir() { return this.#hazir; }

  iste(yontem, yol, tur = '', govde = new Uint8Array()) {
    const is = this.#sira.then(() => this.#hazir).then(() => this.#sinif.Send(yontem, yol, tur, Uint8Array.from(govde))).then(JSON.parse);
    this.#sira = is.catch(() => {});
    return is;
  }

  async form(yol, alanlar) {
    const sayfa = await this.iste('GET', yol);
    const jeton = /name="__RequestVerificationToken"[^>]*value="([^"]+)"/.exec(sayfa.Text)?.[1] ?? '';
    return this.iste('POST', yol, 'application/x-www-form-urlencoded', new TextEncoder().encode(new URLSearchParams({ ...alanlar, __RequestVerificationToken: jeton }).toString()));
  }

  calis() {
    const is = this.#sira.then(() => this.#sinif.Work());
    this.#sira = is.catch(() => {});
    return is;
  }

  araclar() { return JSON.parse(this.#sinif.Tools()); }
}

const DOSYA = new URL('_web/', KOK).href;

function yerlestir(html) {
  const sayfa = new DOMParser().parseFromString(html, 'text/html');
  for (const n of sayfa.querySelectorAll('link[href^="/"]')) n.setAttribute('href', DOSYA + n.getAttribute('href').slice(1));
  for (const n of sayfa.querySelectorAll('script[src^="/"], img[src^="/"]')) n.setAttribute('src', DOSYA + n.getAttribute('src').slice(1));
  const kopru = sayfa.createElement('script');
  kopru.src = new URL('ortak/kopru.js', KOK).href;
  sayfa.head.prepend(kopru);
  return '<!DOCTYPE html>' + sayfa.documentElement.outerHTML;
}

export class Pencere extends EventTarget {
  yol = '/';

  constructor(cerceve, uygulama) {
    super();
    this.cerceve = cerceve;
    this.uygulama = uygulama;
    cerceve.pencere = this;
  }

  goster(html, yol) {
    const ayni = yol.split('?')[0] === this.yol.split('?')[0];
    const kaydirma = ayni ? this.cerceve.contentWindow?.scrollY ?? 0 : 0;
    this.yol = yol;
    return new Promise((tamam) => {
      this.cerceve.addEventListener('load', () => {
        if (kaydirma) this.cerceve.contentWindow.scrollTo(0, kaydirma);
        this.dispatchEvent(new CustomEvent('acildi', { detail: { yol } }));
        tamam();
      }, { once: true });
      this.cerceve.srcdoc = yerlestir(html);
    });
  }

  async git(yol, yontem = 'GET', tur = '', govde = new Uint8Array()) {
    this.cerceve.setAttribute('aria-busy', 'true');
    try {
      let r = await this.uygulama.iste(yontem, yol, tur, govde);
      for (let i = 0; i < 5 && r.Status >= 300 && r.Status < 400 && r.Location; i++) { yol = r.Location; r = await this.uygulama.iste('GET', yol); }
      if (r.FileName) this.#indir(r);
      else await this.goster(r.Text || `<p>Bu sayfa açılamadı (${r.Status}).</p>`, yol);
      return r;
    } finally {
      this.cerceve.removeAttribute('aria-busy');
    }
  }

  #indir(r) {
    const a = document.createElement('a');
    a.href = URL.createObjectURL(new Blob([r.Text], { type: r.Type }));
    a.download = r.FileName.replaceAll('"', '');
    a.click();
    setTimeout(() => URL.revokeObjectURL(a.href), 5000);
  }
}
