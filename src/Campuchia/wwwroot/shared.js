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
        stream?.close();
        stream = undefined;
        message("Không tìm thấy sự kiện", false);
        return;
      }
      if (!response.ok) throw new Error();
      const json = await response.text();
      if (!navigator.onLine) throw new Error();
      if (json !== last) {
        const view = JSON.parse(json);
        renderFriend(bill, view, "h1", (member, trigger) => qr.open(path, member, trigger));
        document.title = view.title + " · Campuchia";
        last = json;
      }
      bill.hidden = false;
      notice.hidden = true;
      retry.hidden = true;
      if (!stream || stream.readyState === EventSource.CLOSED) {
        stream = new EventSource(path + "/updates");
        stream.onmessage = stream.onerror = () => {
          refresh();
          qr.refresh();
        };
      }
    }
  } catch {
    message("Không thể tải sự kiện. Vui lòng kiểm tra kết nối.", true);
  } finally {
    loading = false;
  }
}

function revalidate() {
  bill.hidden = true;
  refresh();
}

retry.onclick = revalidate;
let pollTimer;
function pollVisible() {
  clearInterval(pollTimer);
  if (!document.hidden) pollTimer = setInterval(refresh, 5000);
}
document.addEventListener("visibilitychange", () => { pollVisible(); if (!document.hidden) revalidate(); });
window.addEventListener("focus", revalidate);
pollVisible();
window.addEventListener("online", revalidate);
window.addEventListener("offline", () => message("Hãy kết nối lại để xem sự kiện.", true));
window.addEventListener("pageshow", event => { if (event.persisted) revalidate(); });
refresh();
