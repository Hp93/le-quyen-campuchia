import { byId } from "./breakdown.js";
import { renderFriend } from "./friend-view.js";

import { paymentQr } from "./payment-qr.js";

const path = "/api/shared/" + location.pathname.split("/")[2];
const bill = byId("shared-bill");
const notice = byId("shared-notice");
const retry = byId("shared-retry");
let stream;
let pending = false;
let loading = false;
let last;
const qr = paymentQr((_, view) => {
  if (!view || JSON.stringify(view) !== last) refresh();
});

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
