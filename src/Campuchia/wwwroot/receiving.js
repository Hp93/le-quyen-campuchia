import { byId } from "./breakdown.js";

const base = "/api/host/receiving";
const statuses = {
  unconfigured: "Cần thiết lập", unchecked: "Chưa kiểm tra", pending: "Đang kiểm tra",
  awaiting_confirmation: "Cần xác nhận tên", passed: "Đã kiểm tra", failed: "Cần xử lý",
  expired: "Chưa nhận được"
};
const reasons = {
  recipient_required: "Chọn Chỉnh sửa để lưu tên và số tài khoản TPBank.",
  token_required: "Mở Cấu hình SePay và nhập API Token cho môi trường đang chọn.",
  secret_required: "Nhập khóa bí mật webhook cho môi trường này.",
  target_required: "Cấu hình địa chỉ HTTPS để nhận webhook.",
  invalid_token: "SePay từ chối API Token. Tạo token trong API Access của đúng môi trường rồi lưu lại.",
  api_forbidden: "API Token không được phép đọc tài khoản. Kiểm tra quyền và công ty trong SePay.",
  account_missing: "Không tìm thấy số tài khoản TPBank trong danh sách tài khoản của API Token này.",
  account_inactive: "Tài khoản chưa hoạt động trong SePay. Kiểm tra trạng thái tài khoản.",
  account_type: "Hãy chọn tài khoản TPBank cá nhân trong SePay.",
  account_connection: "Hãy chọn tài khoản TPBank có kết nối ngân hàng qua API trong SePay.",
  account_va_only: "Tài khoản SePay này chỉ nhận thông báo qua tài khoản ảo. Hãy chọn tài khoản có thể nhận thông báo theo số tài khoản chính.",
  unusable_link: "Kiểm tra liên kết tài khoản cá nhân trong SePay.",
  provider_unavailable: "Chưa đọc được danh sách tài khoản từ SePay. Vui lòng thử lại.",
  rate_limited: "SePay giới hạn số yêu cầu.",
  name_mismatch: "Số tài khoản đã khớp. Hãy sao chép tên chủ tài khoản đúng như SePay hiển thị.",
  name_missing: "SePay chưa cung cấp tên. Hãy đối chiếu tên và số tài khoản trong SePay rồi xác nhận.",
  delivery_timeout: "Chưa thấy giao dịch thử. Kiểm tra địa chỉ nhận, khóa webhook và SePay CLI nếu đang chạy trên máy này.",
  invalid_beneficiary: "Nhập tên chủ tài khoản, tối đa 60 ký tự.",
  invalid_account_number: "Nhập từ 6 đến 20 chữ số.",
  invalid_credential: "Kiểm tra định dạng khóa đã nhập.",
  credential_reused: "Dùng khóa riêng cho mỗi mục và mỗi môi trường.",
  key_unavailable: "Không thể mở khóa đã lưu. Kiểm tra cấu hình bảo vệ khóa hoặc nhập khóa mới."
};
const date = new Intl.DateTimeFormat("vi-VN", { timeZone: "Asia/Ho_Chi_Minh", dateStyle: "short", timeStyle: "medium" });

export function setupReceiving(request) {
  const dialog = byId("receiving");
  const opener = byId("receiving-open");
  const summary = byId("receiving-summary");
  const recipient = byId("receiving-recipient-form");
  const sepay = byId("receiving-sepay-form");
  const error = byId("receiving-error");
  const loading = byId("receiving-loading");
  const reveal = byId("receiving-reveal");
  const image = byId("receiving-qr");
  const number = byId("receiving-number");
  const target = byId("receiving-target");
  const code = byId("receiving-code");
  const mode = sepay.elements.environment;
  let state;
  let generation = 0;
  let visibilityVersion = 0;
  let busy = false;
  let timer;
  let needsReload = false;

  const input = () => ({ revision: state.revision, environment: state.environment });
  const masked = () => state?.lastFour ? "•••• " + state.lastFour : "Chưa cấu hình";
  const clearSecrets = () => { sepay.elements.apiToken.value = sepay.elements.webhookSecret.value = ""; };
  const remask = () => {
    number.textContent = masked();
    reveal.textContent = "Hiện số";
    reveal.setAttribute("aria-pressed", "false");
    hideSample();
  };
  const refreshTarget = () => {
    const selected = state.modes[mode.value];
    target.value = selected.callbackUrl ?? "";
    byId("receiving-copy-target").disabled = !target.value;
    byId("receiving-delivery-mode").textContent = selected.deliveryMode === "cli"
      ? "Thử nghiệm qua SePay CLI. Dùng địa chỉ này trong lệnh chuyển tiếp."
      : selected.deliveryMode === "direct" ? "Nhập địa chỉ này trong SePay." : "Chưa cấu hình địa chỉ webhook.";
    sepay.elements.apiToken.placeholder = selected.hasApiToken ? "Đã lưu · Để trống để giữ nguyên" : "Chưa lưu";
    sepay.elements.webhookSecret.placeholder = selected.hasWebhookSecret ? "Đã lưu · Để trống để giữ nguyên" : "Chưa lưu";
  };

  function hideSample() {
    image.hidden = true;
    image.removeAttribute("src");
    byId("receiving-sample").setAttribute("aria-expanded", "false");
    byId("receiving-sample").textContent = "Xem QR mẫu";
  }

  function display(id, check, passed) {
    const row = byId(id);
    const badge = row.querySelector(".receiving-status");
    const detail = row.querySelector(".receiving-detail");
    let result = check.state === "passed" ? passed : statuses[check.state];
    if (check.evidence === "owner_confirmed") result = "Đã tự đối chiếu";
    if (id === "receiving-webhook-result" && check.state === "pending") result = "Chờ giao dịch thử";
    const tone = check.state === "passed" ? "success"
      : ["failed", "expired"].includes(check.state) ? "error"
        : ["awaiting_confirmation", "pending"].includes(check.state) ? "attention" : "neutral";
    const testHint = state?.environment === "test" && check.reason === "account_missing"
      ? "Dùng số tài khoản trong Test mode của SePay, giữ cả số 0 ở đầu." : null;
    const next = [reasons[check.reason], testHint, check.retryAfter && "Thử lại sau " + date.format(new Date(check.retryAfter)) + "."]
      .filter(Boolean).join(" ");
    if (badge.textContent !== result) badge.textContent = result;
    badge.dataset.tone = tone;
    if (detail.textContent !== next) detail.textContent = next;
    detail.hidden = !next;
  }

  function render({ keepAccount = false } = {}) {
    summary.hidden = false;
    sepay.hidden = recipient.hidden = true;
    clearSecrets();
    if (!keepAccount) remask();
    const test = state.environment === "test";
    const modeLabel = test ? "Thử nghiệm" : "Chính thức";
    byId("receiving-mode").textContent = modeLabel;
    byId("receiving-holder").textContent = state.beneficiary ?? "";
    reveal.hidden = !state.lastFour;
    display("receiving-recipient-result", state.recipient, "Đã khớp");
    display("receiving-api-result", state.api, "Đọc được tài khoản");
    display("receiving-webhook-result", state.webhook, "Đã nhận và xác thực");
    byId("receiving-confirm").hidden = state.recipient.state !== "awaiting_confirmation";
    byId("receiving-sample").hidden = !["awaiting_confirmation", "passed"].includes(state.recipient.state);
    byId("receiving-probe").hidden = !state.webhook.code;
    code.value = state.webhook.code ?? "";
    byId("receiving-instructions").textContent = test
      ? "Trong SePay, mô phỏng tiền vào 1.000 ₫ trên tài khoản thử nghiệm với đúng mã bên dưới."
      : "Dùng giao dịch kiểm tra đã được chủ tài khoản chấp thuận. Chuyển số tiền dương mà ngân hàng cho phép và chỉ ghi mã bên dưới trong nội dung chuyển khoản.";
    byId("receiving-ready").textContent = state.verified
      ? test ? "Đã xác minh · Có thể chia sẻ với mã QR thử nghiệm" : "Đã xác minh · Chia sẻ dùng tài khoản thử nghiệm"
      : "Chưa xác minh đầy đủ";
    const check = state.reconciliation;
    const date = check?.checkedThrough && new Intl.DateTimeFormat("vi-VN", {
      dateStyle: "short", timeStyle: "short", timeZone: "Asia/Ho_Chi_Minh"
    }).format(new Date(check.checkedThrough));
    const reconciliation = byId("receiving-reconciliation");
    reconciliation.hidden = !test;
    reconciliation.textContent = "Đối soát giao dịch · " + (check?.status === "running" ? "Đang kiểm tra"
      : check?.reason === "api_access_denied" || check?.reason === "account_unavailable" ? "Cần kiểm tra tài khoản"
      : check?.status === "failed" || check?.status === "interrupted" ? "Sẽ thử lại"
      : date ? "Đã kiểm tra đến " + date : "Chưa kiểm tra")
      + (check?.truncated ? " · Chỉ kiểm tra giao dịch trong " + check.hours + " giờ gần nhất" : "");
    countdown();
  }

  function countdown() {
    const remaining = Math.ceil((Date.parse(state?.webhook.expiresAt) - Date.now()) / 1000);
    byId("receiving-countdown").textContent = Number.isFinite(remaining) ? "Còn " + Math.max(0, remaining) + " giây" : "";
  }

  async function action(path = "", body, apply = null) {
    if (busy || !dialog.open) return;
    const current = ++generation;
    busy = true;
    error.textContent = "";
    dialog.setAttribute("aria-busy", "true");
    loading.hidden = !!state;
    const controls = [...dialog.querySelectorAll("button:not(#receiving-close):not(:disabled)")];
    controls.forEach(button => { button.disabled = true; });
    try {
      if (needsReload && body) {
        state = await request(base);
        if (current === generation && dialog.open) {
          needsReload = false;
          render();
          error.textContent = "Đã tải lại cấu hình. Hãy kiểm tra trước khi thử lại.";
        }
        return;
      }
      const result = await request(base + path, body);
      if (current !== generation || !dialog.open) return;
      if (result.conflict) {
        state = result.conflict.settings;
        render();
        error.textContent = "Cấu hình đã thay đổi hoặc đang kiểm tra. Hãy thử lại.";
      } else if (apply) {
        if (!document.hidden) apply(result);
      } else {
        const keepAccount = !path && state?.revision === result.revision;
        state = result;
        needsReload = false;
        render({ keepAccount });
      }
    } catch (failure) {
      if (current !== generation || !dialog.open) return;
      needsReload = failure instanceof TypeError;
      error.textContent = needsReload ? "Mất kết nối. Tải lại trạng thái trước khi thử lại."
        : reasons[failure.code] ?? failure.message;
      dialog.querySelector("[name='" + CSS.escape(failure.path ?? "") + "']:not([hidden])")?.focus();
    } finally {
      if (current === generation) {
        busy = false;
        loading.hidden = true;
        controls.forEach(button => { button.disabled = false; });
        dialog.removeAttribute("aria-busy");
      }
    }
  }

  function poll() {
    if (dialog.open && !document.hidden && !summary.hidden && !busy) {
      countdown();
      if (state?.webhook.state === "pending" || state?.environment === "test") action();
    }
  }

  opener.onclick = () => {
    state = null;
    summary.hidden = true;
    dialog.showModal();
    action();
    timer = setInterval(poll, 5000);
  };
  byId("receiving-close").onclick = () => dialog.close();
  dialog.onclose = () => {
    ++generation;
    clearInterval(timer);
    clearSecrets();
    recipient.reset();
    remask();
    code.value = target.value = "";
    dialog.querySelectorAll("button:disabled").forEach(button => { button.disabled = false; });
    dialog.removeAttribute("aria-busy");
    busy = false;
    opener.focus();
  };
  window.addEventListener("focus", poll);
  window.addEventListener("pagehide", () => { remask(); clearSecrets(); });
  document.addEventListener("visibilitychange", () => {
    if (document.hidden) { ++visibilityVersion; remask(); clearSecrets(); }
    else poll();
  });
  byId("receiving-edit").onclick = () => {
    remask();
    summary.hidden = true;
    recipient.hidden = false;
    recipient.elements.beneficiary.value = state.beneficiary ?? "";
    recipient.elements.accountNumber.value = "";
    recipient.elements.accountNumber.placeholder = masked();
    recipient.elements.accountNumber.required = !state.lastFour;
    recipient.elements.beneficiary.focus();
  };
  recipient.onsubmit = event => {
    event.preventDefault();
    const { beneficiary, accountNumber } = recipient.elements;
    const body = { ...input(), beneficiary: beneficiary.value };
    if (accountNumber.value) body.accountNumber = accountNumber.value;
    action("/recipient", body);
  };
  byId("receiving-config").onclick = () => {
    remask();
    clearSecrets();
    summary.hidden = true;
    sepay.hidden = false;
    mode.value = state.environment;
    refreshTarget();
    mode.focus();
  };
  mode.onchange = () => { clearSecrets(); refreshTarget(); };
  sepay.onsubmit = event => {
    event.preventDefault();
    if (busy) return;
    const { apiToken, webhookSecret } = sepay.elements;
    const body = { ...input(), environment: mode.value, apiToken: apiToken.value, webhookSecret: webhookSecret.value };
    clearSecrets();
    action("/sepay", body);
  };
  for (const button of dialog.querySelectorAll("[data-receiving-back]")) button.onclick = () => { error.textContent = ""; render(); };
  reveal.onclick = () => {
    if (reveal.getAttribute("aria-pressed") === "true") return remask();
    const visible = visibilityVersion;
    action("/reveal", input(), result => {
      if (visibilityVersion !== visible) return;
      number.textContent = result.accountNumber;
      reveal.textContent = "Ẩn số";
      reveal.setAttribute("aria-pressed", "true");
    });
  };
  byId("receiving-test-recipient").onclick = () => action("/checks/recipient", input());
  byId("receiving-test-sepay").onclick = () => action("/checks/sepay", input());
  byId("receiving-confirm").onclick = () => action("/checks/recipient/confirm", { ...input(), attemptId: state.recipient.attemptId });
  byId("receiving-sample").onclick = () => {
    if (!image.hidden) return hideSample();
    action("/sample", input(), ({ png }) => {
      image.src = "data:image/png;base64," + png;
      image.hidden = false;
      byId("receiving-sample").setAttribute("aria-expanded", "true");
      byId("receiving-sample").textContent = "Ẩn QR mẫu";
    });
  };
  for (const [button, field] of [["receiving-copy-target", target], ["receiving-copy-code", code]]) {
    byId(button).onclick = async () => {
      try { await navigator.clipboard.writeText(field.value); }
      catch { field.select(); }
    };
  }
}
