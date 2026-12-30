import { byId, element } from "../common/breakdown.js";
import { renderFriend } from "../common/friend-view.js";

import { paymentQr } from "../common/payment-qr.js";

const path = "/api/shared/" + location.pathname.split("/")[2];
const bill = byId("shared-bill");
const notice = byId("shared-notice");
const retry = byId("shared-retry");
let stream;
let pending = false;
let loading = false;
let last;
let celebrated = false;
const qr = paymentQr((_, view) => {
  if (!view || JSON.stringify(view) !== last) refresh();
});

function celebrate() {
  celebrated = true;
  if (matchMedia("(prefers-reduced-motion: reduce)").matches) return;

  const colors = ["var(--main)", "var(--gold)", "var(--purple)", "var(--lilac)"];
  const confetti = element("div", undefined, "friend-confetti");
  confetti.setAttribute("aria-hidden", "true");
  bill.append(confetti);
  for (let i = 0; i < 48; i++) {
    const piece = element("span");
    piece.style.background = colors[i % colors.length];
    confetti.append(piece);
    const spread = (Math.random() - 0.5) * 92;
    const height = 24 + Math.random() * 29;
    const spin = (Math.random() < 0.5 ? -1 : 1) * (360 + Math.random() * 720);
    const frames = [];
    for (let step = 0; step <= 40; step++) {
      const t = step / 40;
      // Launch quickly, slow at the peak, then flutter down.
      const rise = Math.min(t / 0.24, 1);
      const fall = (t - 0.24) / 0.76;
      const x = spread * (1 - (1 - t) ** 6) + 3 * t * Math.sin(16 * t + i);
      const y = t < 0.24 ? -height * rise * (2 - rise) : -height + (height + 50) * fall ** 1.5;
      frames.push({ transform: `translate(${x}vw, ${y}vh) rotate(${spin * t}deg) rotateX(${900 * t}deg)` });
    }
    piece.animate(frames, { duration: 1900 + Math.random() * 800, delay: Math.random() * 100, fill: "forwards" });
  }
  setTimeout(() => confetti.remove(), 2900);
}

function message(text, canRetry) {
  last = undefined;
  bill.replaceChildren();
  bill.hidden = true;
  document.title = "Phần chia · Campuchia";
  notice.textContent = text;
  notice.hidden = false;
  retry.hidden = !canRetry;
}

async function refresh() {
  pending = true;
  if (loading) return;
  loading = true;
  try {
    while (pending) {
      pending = false;
      const response = await fetch(path, { cache: "no-store", signal: AbortSignal.timeout(5000) });
      if (response.status === 404) {
        qr.sync(null);
        stream?.close();
        stream = undefined;
        message("Không tìm thấy sự kiện", false);
        return;
      }
      if (!response.ok) throw new Error();
      const view = await response.json();
      if (!navigator.onLine) throw new Error();
      qr.sync(view);
      const json = JSON.stringify(view);
      if (json !== last) {
        renderFriend(bill, view, "h1", (member, trigger) => qr.open(path, member, trigger));
        document.title = view.title + " · Campuchia";
        last = json;
      }
      bill.hidden = false;
      if (view.status !== "complete") celebrated = false;
      else if (!celebrated && !document.hidden) celebrate();
      notice.hidden = true;
      retry.hidden = true;
      if (!stream || stream.readyState === EventSource.CLOSED) {
        stream = new EventSource(path + "/updates");
        stream.onmessage = stream.onerror = refresh;
      }
    }
  } catch {
    qr.suspend();
    message("Không thể tải sự kiện. Vui lòng kiểm tra kết nối.", true);
  } finally {
    loading = false;
  }
}

retry.onclick = refresh;
let pollTimer;
function pollVisible() {
  clearInterval(pollTimer);
  if (!document.hidden) pollTimer = setInterval(refresh, 5000);
}
document.addEventListener("visibilitychange", () => { pollVisible(); if (!document.hidden) refresh(); });
window.addEventListener("focus", refresh);
pollVisible();
window.addEventListener("online", refresh);
window.addEventListener("offline", () => message("Hãy kết nối lại để xem sự kiện.", true));
window.addEventListener("pageshow", event => { if (event.persisted) refresh(); });
refresh();
