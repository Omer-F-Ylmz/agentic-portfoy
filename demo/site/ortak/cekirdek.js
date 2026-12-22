export const KOK = new URL('../', import.meta.url);

export async function calistir(paket, sinif, ilerle = () => {}) {
  const { dotnet } = await import(new URL(`_${paket}/_framework/dotnet.js`, KOK).href);
  let en = 0;
  const { getAssemblyExports, getConfig, runMain } = await dotnet
    .withApplicationCulture('tr-TR')
    .withModuleConfig({ onDownloadResourceProgress: (gelen, hepsi) => { en = Math.max(en, hepsi ? gelen / hepsi : 0); ilerle(en); } })
    .create();
  await runMain();
  return (await getAssemblyExports(getConfig().mainAssemblyName)).Tarayici[sinif];
}

export const nefes = () => new Promise((r) => requestAnimationFrame(() => setTimeout(r, 0)));

export function el(etiket, sinif, metin) {
  const n = document.createElement(etiket);
  if (sinif) n.className = sinif;
  if (metin !== undefined) n.textContent = metin;
  return n;
}
