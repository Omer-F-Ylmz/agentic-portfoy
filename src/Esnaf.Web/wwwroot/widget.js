(function () {
  "use strict";
  var script = document.currentScript;
  var endpoint = (script && script.getAttribute("data-endpoint")) || "/api/chat";
  var title = (script && script.getAttribute("data-title")) || "Randevu asistanı";
  var storeKey = "esnaf_conversation";
  var conversationId = null;
  try { conversationId = window.sessionStorage.getItem(storeKey); } catch (e) { conversationId = null; }

  function el(tag, cls, text) {
    var n = document.createElement(tag);
    if (cls) n.className = cls;
    if (text) n.textContent = text;
    return n;
  }

  var root = el("div", "esnaf-widget");
  var toggle = el("button", "esnaf-toggle", "Sohbet");
  toggle.type = "button";
  toggle.setAttribute("aria-expanded", "false");
  toggle.setAttribute("aria-controls", "esnaf-panel");
  var panel = el("section", "esnaf-panel");
  panel.id = "esnaf-panel";
  panel.hidden = true;
  panel.setAttribute("aria-label", title);
  var header = el("h2", "esnaf-title", title);
  var log = el("div", "esnaf-log");
  log.setAttribute("role", "log");
  log.setAttribute("aria-live", "polite");
  var form = el("form", "esnaf-form");
  var label = el("label", "esnaf-sr", "Mesajınız");
  label.setAttribute("for", "esnaf-input");
  var input = el("input", "esnaf-input");
  input.id = "esnaf-input";
  input.type = "text";
  input.maxLength = 1000;
  input.autocomplete = "off";
  input.placeholder = "Örn. Yarın öğleden sonra saç kesimi";
  var send = el("button", "esnaf-send", "Gönder");
  send.type = "submit";
  form.appendChild(label);
  form.appendChild(input);
  form.appendChild(send);
  panel.appendChild(header);
  panel.appendChild(log);
  panel.appendChild(form);
  root.appendChild(panel);
  root.appendChild(toggle);
  document.body.appendChild(root);

  function add(role, text) {
    var item = el("p", "esnaf-msg esnaf-" + role);
    item.textContent = text;
    log.appendChild(item);
    log.scrollTop = log.scrollHeight;
    return item;
  }

  toggle.addEventListener("click", function () {
    panel.hidden = !panel.hidden;
    toggle.setAttribute("aria-expanded", String(!panel.hidden));
    if (!panel.hidden) {
      if (!log.firstChild) { add("bot", "Merhaba! Hizmetlerimiz, fiyatlar ya da randevu için yazabilirsiniz."); add("note", "Bu asistan yapay zekâ ile çalışır; mesajlarınız yanıt üretmek için yapay zekâ sağlayıcısına iletilir. Sağlık, kimlik veya ödeme bilgisi yazmayın."); }
      input.focus();
    }
  });

  form.addEventListener("submit", function (ev) {
    ev.preventDefault();
    var text = input.value.trim();
    if (!text) return;
    add("user", text);
    input.value = "";
    send.disabled = true;
    var waiting = add("bot", "…");
    fetch(endpoint, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ conversationId: conversationId, message: text })
    }).then(function (r) {
      return r.json().then(function (body) { return { ok: r.ok, status: r.status, body: body }; });
    }).then(function (res) {
      if (res.ok) {
        conversationId = res.body.conversationId;
        try { window.sessionStorage.setItem(storeKey, conversationId); } catch (e) { }
        waiting.textContent = res.body.reply;
      } else if (res.status === 429) {
        waiting.textContent = "Çok hızlı mesaj gönderdiniz, lütfen biraz bekleyin.";
      } else {
        waiting.textContent = (res.body && res.body.error) || "Bir sorun oluştu.";
      }
    }).catch(function () {
      waiting.textContent = "Bağlantı kurulamadı.";
    }).then(function () {
      send.disabled = false;
      input.focus();
    });
  });
})();
