(() => {
  const pencere = window.frameElement.pencere;
  const { uygulama } = pencere;

  document.addEventListener('click', (e) => {
    const a = e.target.closest?.('a[href]');
    if (!a || e.defaultPrevented) return;
    const yol = a.getAttribute('href');
    if (yol.startsWith('/')) { e.preventDefault(); pencere.git(yol); }
    else if (yol.startsWith('#')) { e.preventDefault(); document.getElementById(yol.slice(1))?.scrollIntoView(); }
    else if (!yol.startsWith('tel:')) a.target = '_blank';
  });

  document.addEventListener('submit', async (e) => {
    if (e.defaultPrevented) return;
    e.preventDefault();
    const form = e.target;
    const alanlar = new FormData(form, e.submitter);
    const yol = e.submitter?.getAttribute('formaction') || form.getAttribute('action') || pencere.yol;
    for (const b of form.querySelectorAll('button')) b.disabled = true;
    if (form.method === 'get') return pencere.git(yol.split('?')[0] + '?' + new URLSearchParams(alanlar));
    const istek = form.enctype === 'multipart/form-data' ? new Response(alanlar) : new Response(new URLSearchParams(alanlar));
    pencere.git(yol, 'POST', istek.headers.get('Content-Type'), new Uint8Array(await istek.arrayBuffer()));
  });

  window.fetch = async (yol, secenek = {}) => {
    const r = await uygulama.iste(secenek.method ?? 'GET', String(yol), secenek.headers?.['Content-Type'] ?? '', new TextEncoder().encode(secenek.body ?? ''));
    return new Response(r.Text, { status: r.Status, headers: { 'Content-Type': r.Type } });
  };
})();
