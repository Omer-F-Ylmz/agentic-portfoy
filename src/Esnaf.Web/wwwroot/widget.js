(function () {
  "use strict";
  const script = document.currentScript;
  const given = (name, otherwise) => (script && script.getAttribute("data-" + name)) || otherwise;
  const endpoint = given("endpoint", "/api/chat");
  const title = given("title", "Randevu asistanı");
  const greeting = given("greeting", "Merhaba! Hizmetlerimiz, fiyatlar ya da randevu için yazabilirsiniz.");
  const note = given("note", "Bu asistan yapay zekâ ile çalışır; mesajlarınız yanıt için yapay zekâ sağlayıcısına iletilir. Sağlık, kimlik ya da ödeme bilgisi yazmayın.");
  const asks = given("ask", "").split("|").filter(Boolean);
  const place = document.getElementById(given("mount", ""));
  const storeKey = "esnaf_conversation";
  let conversationId = null;
  try { conversationId = window.sessionStorage.getItem(storeKey); } catch { conversationId = null; }

  function el(tag, cls, text) {
    const n = document.createElement(tag);
    if (cls) n.className = cls;
    if (text) n.textContent = text;
    return n;
  }

  const root = el("div", "esnaf-widget " + (place ? "yerinde" : "kosede"));
  const panel = el("section", "esnaf-panel");
  panel.id = "esnaf-panel";
  panel.setAttribute("aria-label", title);
  const log = el("div", "esnaf-log");
  log.setAttribute("role", "log");
  log.setAttribute("aria-live", "polite");
  log.tabIndex = 0;
  log.setAttribute("aria-label", "Yazışma");
  const form = el("form", "esnaf-form");
  const label = el("label", "esnaf-sr", "Mesajınız");
  label.htmlFor = "esnaf-input";
  const input = el("input", "esnaf-input");
  input.id = "esnaf-input";
  input.type = "text";
  input.maxLength = 1000;
  input.autocomplete = "off";
  input.placeholder = "Yarın saç kesimi…";
  const send = el("button", "esnaf-send", "Gönder");
  send.type = "submit";
  form.append(label, input, send);
  panel.append(el("h2", "esnaf-title", title), log, form);
  root.append(panel);

  function add(role, text) {
    const item = el("p", "esnaf-msg esnaf-" + role, text);
    log.append(item);
    return item;
  }

  function show(item) {
    const last = log.lastElementChild;
    if (last.offsetTop + last.offsetHeight - item.offsetTop > log.clientHeight) log.scrollTop = item.offsetTop - log.offsetTop - 8;
    else log.scrollTop = log.scrollHeight;
  }

  function choice(cls, items) {
    const box = el("div", "esnaf-secim " + cls);
    for (const item of items) {
      if (item.heading) { box.append(el("p", "", item.heading)); continue; }
      const b = el("button", "", item.text);
      b.type = "button";
      if (item.extra) b.append(el("small", "", item.extra));
      b.addEventListener("click", () => say(item.say || item.text));
      box.append(b);
    }
    log.append(box);
    return box;
  }

  function services(text) {
    const rows = text.split("\n").map((l) => /^[-•*] (.{2,40}?): (.+)$/.exec(l)).filter(Boolean);
    return rows.length > 1 ? rows.map((m) => ({ text: m[1], extra: m[2] })) : [];
  }

  function hours(text) {
    if (!/hangi saat|hangisi (?:olsun|uygun)|saat(?:i|ler)/i.test(text)) return [];
    const at = (h) => Number(h.slice(0, 2)) * 60 + Number(h.slice(3));
    const all = new Set();
    for (const m of text.matchAll(/(\d\d:\d\d)(?:\s?[–-]\s?(\d\d:\d\d))?/g)) {
      const from = at(m[1]), to = m[2] ? at(m[2]) : from;
      for (let t = from; t <= to && all.size < 60; t += 15) all.add(t);
    }
    if (all.size < 2) return [];
    const list = [...all].sort((a, b) => a - b).map((t) => ({ t, text: String(Math.floor(t / 60)).padStart(2, "0") + ":" + String(t % 60).padStart(2, "0") }));
    const early = list.filter((x) => x.t < 780), late = list.filter((x) => x.t >= 780);
    return [...(early.length ? [{ heading: "Öğleden önce" }, ...early] : []), ...(late.length ? [{ heading: "Öğleden sonra" }, ...late] : [])];
  }

  function card(c) {
    const box = el("article", "esnaf-kart " + c.kind);
    box.append(el("h3", "", c.title));
    if (c.code) {
      const code = el("p", "esnaf-kod", c.code);
      code.setAttribute("aria-label", "Randevu kodunuz " + c.code.split("").join(" "));
      box.append(code);
    }
    const rows = el("dl");
    for (const line of c.lines) rows.append(el("dt", "", line.label), el("dd", "", line.value));
    box.append(rows);
    if (c.kind === "onay") {
      if (c.title === "Randevu") box.append(el("p", "", "Onaylarsanız adınız ve telefonunuz yalnız bu randevu için işlenir (KVKK aydınlatma metni)."));
      const buttons = el("div", "dugmeler");
      const yes = el("button", "", "Evet, onaylıyorum"), no = el("button", "ikinci", "Hayır");
      yes.type = no.type = "button";
      yes.addEventListener("click", () => say("Evet, onaylıyorum"));
      no.addEventListener("click", () => say("Hayır"));
      buttons.append(yes, no);
      box.append(buttons);
    } else if (c.code) box.append(el("p", "", "Değişiklik ya da iptal için bu kodu ve telefonunuzu yazmanız yeter."));
    log.append(box);
    return box;
  }

  function answer(res) {
    let text = res.reply;
    if (res.card && res.card.kind === "onay") text = text.split("\n\nOnayınıza sunulan işlem:")[0].replace(/\s*Özeti kontrol eder misiniz\?\s*/, "").trim();
    if (res.card && res.card.kind === "oldu") text = "";
    const sources = [];
    text = text.replace(/\n+Kaynak(?:lar)?: (.+)$/m, (_, s) => { sources.push(s); return ""; });
    const rows = res.card ? [] : services(text);
    if (rows.length) text = text.split("\n").filter((l) => !/^[-•*] /.test(l)).join("\n");
    let first = null;
    if (text.trim()) first = add("bot", text.trim());
    if (sources.length) log.append(el("p", "esnaf-kaynak", "Kaynak: " + sources.join(", ")));
    if (res.card) { const c = card(res.card); first = first || c; }
    else if (rows.length) choice("hizmet", rows);
    else { const h = hours(text); if (h.length) choice("saat", h); }
    show(first || log.lastElementChild);
  }

  function say(text) {
    if (send.disabled) return;
    for (const old of log.querySelectorAll(".esnaf-secim")) old.remove();
    for (const b of log.querySelectorAll(".esnaf-kart button")) b.disabled = true;
    add("user", text);
    send.disabled = true;
    root.classList.add("bekliyor");
    const waiting = el("p", "esnaf-yaziyor", "Yazıyor…");
    log.append(waiting);
    log.scrollTop = log.scrollHeight;
    fetch(endpoint, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ conversationId: conversationId, message: text })
    }).then((r) => r.json().catch(() => ({})).then((body) => ({ ok: r.ok, status: r.status, body }))).then((res) => {
      waiting.remove();
      if (res.ok) {
        conversationId = res.body.conversationId;
        try { window.sessionStorage.setItem(storeKey, conversationId); } catch { /* private window */ }
        answer(res.body);
        root.dispatchEvent(new CustomEvent("esnaf-yanit", { bubbles: true, detail: res.body }));
      } else show(add("bot", res.body.error || (res.status === 429 && "Çok hızlı mesaj gönderdiniz, lütfen biraz bekleyin.") || "Bir sorun oluştu. Birazdan yeniden yazar mısınız?"));
    }).catch(() => {
      waiting.remove();
      show(add("bot", "Bağlantı kurulamadı. Birazdan yeniden yazar mısınız?"));
    }).then(() => {
      send.disabled = false;
      root.classList.remove("bekliyor");
      input.focus({ preventScroll: true });
    });
  }

  function open() {
    if (log.firstChild) return;
    add("bot", greeting);
    log.append(el("p", "esnaf-note", note));
    if (asks.length) choice("soru", asks.map((text) => ({ text })));
  }

  form.addEventListener("submit", (ev) => {
    ev.preventDefault();
    const text = input.value.trim();
    if (!text || send.disabled) return;
    input.value = "";
    say(text);
  });

  if (place) {
    place.replaceWith(root);
    root.id = place.id;
    open();
  } else {
    const toggle = el("button", "esnaf-toggle", "Salona yazın");
    toggle.type = "button";
    toggle.setAttribute("aria-expanded", "false");
    toggle.setAttribute("aria-controls", "esnaf-panel");
    panel.hidden = true;
    toggle.addEventListener("click", () => {
      panel.hidden = !panel.hidden;
      toggle.setAttribute("aria-expanded", String(!panel.hidden));
      toggle.textContent = panel.hidden ? "Salona yazın" : "Kapat";
      if (!panel.hidden) { open(); input.focus(); }
    });
    root.append(toggle);
    document.body.append(root);
  }
})();
