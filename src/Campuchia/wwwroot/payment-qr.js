import { element, money } from "./breakdown.js";
import { icon } from "./icons.js";

function button(label, action, style = "outline", symbol) {
  const control = element("button", label, style);
  if (symbol) {
    control.classList.add("icon-label");
    control.prepend(icon(symbol));
  }
  control.type = "button";
  control.onclick = action;
  return control;
}

export function paymentQr(renderBill) {
  const dialog = element("dialog", undefined, "payment-qr");
  const title = element("h2", "Mã QR");
  title.id = "payment-qr-title";
  dialog.setAttribute("aria-labelledby", title.id);
  const notice = element("p", "", "hint");
  notice.setAttribute("role", "status");
  const details = element("div", undefined, "qr-details");
  const header = element("header", undefined, "qr-header");
  const body = element("div", undefined, "qr-body");
  const actions = element("footer", undefined, "qr-footer");
  const close = button("", () => dialog.close(), "quiet qr-close");
  close.setAttribute("aria-label", "Đóng");
  close.append(icon("close"));
  header.append(title, close);
  body.append(details, notice);
  actions.hidden = true;
  dialog.append(header, body, actions);
  document.body.append(dialog);

  let selection;
  let request;
  let imageUrl;
  let timer;

  function setActions(...controls) {
    actions.replaceChildren(...controls);
    actions.hidden = controls.length === 0;
  }

  function clear() {
    details.replaceChildren();
    setActions();
    if (imageUrl) URL.revokeObjectURL(imageUrl);
    imageUrl = undefined;
  }

  function invalidate() {
    request?.abort();
    request = undefined;
    clear();
  }

  async function fetchCurrent(url, signal, options) {
    const response = await fetch(url, {
      ...options, cache: "no-store", signal: AbortSignal.any([signal, AbortSignal.timeout(5000)])
    });
    return response;
  }

  function showPending(checked) {
    if (!checked) {
      notice.textContent = "Đang chờ ngân hàng xác nhận. Giữ nguyên số tiền và nội dung chuyển khoản.";
      return;
    }

    notice.replaceChildren("Chưa nhận được xác nhận. ",
      element("strong", "Nếu bạn đã chuyển khoản, vui lòng không chuyển lại."),
      " Hãy liên hệ người tạo nhóm.");
  }

  function showPayment(payment, blob, checked) {
    title.textContent = "Thanh toán cho " + payment.name;
    const test = payment.environment === "test";
    const image = element("img");
    image.alt = test ? "Mã VietQR thử nghiệm" : "Mã VietQR thanh toán";
    imageUrl = URL.createObjectURL(blob);
    image.src = imageUrl;
    const fields = element("div", undefined, "qr-fields breakdown");
    for (const [label, value] of [
      ["Ngân hàng", payment.bank], ["Người nhận", payment.beneficiary],
      ["Số tài khoản", payment.accountNumber], ["Nội dung", payment.reference]
    ]) {
      const line = element("div", undefined, "line");
      line.append(element("span", label), element("b", value));
      fields.append(line);
    }
    const summary = element("div", undefined, "qr-summary");
    summary.append(element("p", money(payment.amount), "qr-amount"));
    if (test) summary.append(element("p", "Thử nghiệm · Không chuyển tiền thật", "qr-warning"));
    summary.append(image);
    details.append(summary, fields);
    setActions(button("Lưu ảnh", () => check("save"), "outline", "save"),
      button("Kiểm tra trạng thái", () => check("check"), "primary", "history"));
    showPending(checked);
  }

  async function check(action) {
    if (!selection || !dialog.open || document.hidden) return;
    if (request && action === "poll") return;
    const current = selection;
    if (action === "check") current.checked = true;
    const wasVisible = !!imageUrl;
    const focused = dialog.contains(document.activeElement) ? document.activeElement.textContent : null;
    const keepImage = wasVisible && action !== "open" && action !== "recover";
    request?.abort();
    if (!keepImage) clear();
    const controller = new AbortController();
    request = controller;
    const { signal } = controller;
    const isCurrent = () => !signal.aborted && selection === current && dialog.open && !document.hidden && navigator.onLine;
    const read = (url, options) => fetchCurrent(url, signal, options);
    const qr = (operation, method) => read(current.path + "/members/" + current.code + "/qr/" + operation,
      { method, headers: { "X-QR-Key": current.key } });
    const requireSuccess = response => {
      if (!response.ok) throw new QrResponseError(response.status);
    };
    if (!keepImage) notice.textContent = "Đang kiểm tra phần chia…";
    try {
      if (!navigator.onLine) throw new Error();
      const bill = await read(current.path);
      const view = bill.ok ? await bill.json() : null;
      if (!isCurrent()) return;
      if (!view && bill.status !== 404) throw new Error();
      renderBill?.(current.path, view);
      const member = view?.members.find(row => row.code === current.code);
      if (!member?.qrKey || member.qrKey !== current.key) {
        clear();
        if (!view) notice.textContent = "Không tìm thấy sự kiện";
        else if (view.status === "complete") notice.textContent = "Đã hoàn tất";
        else if (member?.status === "paid") notice.textContent = "✓ Đã thanh toán";
        else if (member?.status === "review") notice.textContent = "Đang kiểm tra · Vui lòng không chuyển thêm";
        else if (member?.status === "refund_due") notice.textContent = "Cần hoàn tiền";
        else if (!member) notice.textContent = "Thành viên không còn trong sự kiện";
        else if (!member.qrKey) notice.textContent = "Không cần thanh toán";
        else {
          notice.textContent = current.amount === member.dueVnd
            ? "Mã QR cũ đã hết hiệu lực."
            : "Số tiền thay đổi từ " + money(current.amount) + " thành " + money(member.dueVnd) + ".";
          setActions(button("Xem mã QR mới", () => open(current.path, member, current.trigger)));
        }
        return;
      }

      if (!current.issued && action === "poll") {
        clear();
        notice.textContent = "Hãy kiểm tra lại để mở mã QR.";
        setActions(button("Thử lại", () => check("open")));
        return;
      }

      if (keepImage && action !== "save") {
        const status = await qr("status");
        if (!isCurrent()) return;
        requireSuccess(status);
        const data = await status.json();
        if (isCurrent()) {
          title.textContent = "Thanh toán cho " + data.name;
          if (action === "check") showPending(current.checked);
        }
        return;
      }

      if (!current.issued) {
        const response = await qr("open", "POST");
        if (!isCurrent()) return;
        requireSuccess(response);
        current.payment = await response.json();
        current.issued = true;
      }

      const response = await qr("image");
      if (!isCurrent()) return;
      requireSuccess(response);
      const png = await response.blob();
      if (!isCurrent()) return;
      if (action === "save" && keepImage) {
        const url = URL.createObjectURL(png);
        const link = element("a");
        link.href = url;
        link.download = "campuchia-thu-nghiem.png";
        link.click();
        setTimeout(() => URL.revokeObjectURL(url), 1000);
      } else {
        clear();
        showPayment({ ...current.payment, name: member.name }, png, current.checked);
      }
    } catch (error) {
      if (signal.aborted || selection !== current) return;
      clear();
      if (action !== "recover" && error instanceof QrResponseError && [404, 409].includes(error.status)) {
        if (request === controller) request = undefined;
        await check("recover");
        return;
      }
      notice.textContent = error instanceof QrResponseError && error.status === 400
        ? "Không thể mở mã QR. Vui lòng thử lại."
        : "Vui lòng kết nối lại để kiểm tra phần chia mới nhất.";
      setActions(button("Thử lại", () => check(current.issued ? "refresh" : "open")));
    } finally {
      if (request === controller) {
        request = undefined;
        if (focused && !dialog.contains(document.activeElement))
          ([...actions.children].find(control => control.textContent === focused) ?? close).focus();
      }
    }
  }

  function open(path, member, trigger) {
    invalidate();
    selection = { path, key: member.qrKey, code: member.code, amount: member.dueVnd, trigger, issued: false };
    title.textContent = "Thanh toán cho " + member.name;
    if (!dialog.open) dialog.showModal();
    close.focus();
    schedule();
    check("open");
  }

  function schedule() {
    clearInterval(timer);
    if (dialog.open && !document.hidden) timer = setInterval(() => check("poll"), 5000);
  }

  function refresh() {
    if (!dialog.open) return;
    invalidate();
    check("refresh");
  }

  dialog.addEventListener("close", () => {
    const previous = selection;
    selection = undefined;
    invalidate();
    clearInterval(timer);
    if (previous?.trigger?.isConnected) previous.trigger.focus();
    else if (previous?.trigger) {
      const row = [...document.querySelectorAll("details[data-member]")].find(
        item => item.dataset.member === previous.code && item.getClientRects().length);
      row?.querySelector("summary")?.focus();
    }
  });
  document.addEventListener("visibilitychange", () => { schedule(); refresh(); });
  window.addEventListener("focus", refresh);
  window.addEventListener("online", refresh);
  window.addEventListener("offline", refresh);
  window.addEventListener("pageshow", event => { if (event.persisted) refresh(); });
  return { open, refresh, close: () => { if (dialog.open) dialog.close(); } };
}

class QrResponseError extends Error {
  constructor(status) {
    super();
    this.status = status;
  }
}
