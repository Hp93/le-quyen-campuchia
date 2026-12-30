import { byId, element, money, moneyLine } from "../common/breakdown.js";

const clock = new Intl.DateTimeFormat("vi-VN", {
  dateStyle: "short", timeStyle: "short", timeZone: "Asia/Ho_Chi_Minh"
});
const localClock = new Intl.DateTimeFormat("sv-SE", {
  year: "numeric", month: "2-digit", day: "2-digit", hour: "2-digit", minute: "2-digit",
  hourCycle: "h23", timeZone: "Asia/Ho_Chi_Minh"
});
const methods = { cash: "Tiền mặt", verified_bank: "Chuyển khoản đã xác minh", sepay: "SePay · Tự động" };
const fieldIds = {
  method: "payment-method", paidAt: "payment-time", reason: "payment-reason", reference: "payment-reference"
};

export function setupPayments({ request, eventPath, showEvent }) {
  const dialog = byId("payment-dialog");
  const history = byId("payment-history");
  const historyButton = byId("open-payment-history");
  const submit = byId("payment-submit");
  const cancel = byId("payment-cancel");
  const fields = byId("payment-fields");
  const errorBox = byId("payment-error");
  const method = byId("payment-method");
  const reference = byId("payment-reference");
  const paidAt = byId("payment-time");
  const reason = byId("payment-reason");
  const path = eventPath + "/payments";
  let action;
  let saving = false;

  function showError(message, field) {
    for (const input of fields.querySelectorAll("[aria-invalid]")) input.removeAttribute("aria-invalid");
    errorBox.textContent = message;
    const target = fieldIds[field] && byId(fieldIds[field]);
    if (target) target.setAttribute("aria-invalid", "true");
    if (message) (target || errorBox).focus();
  }

  function setMethod() {
    const cash = method.value === "cash";
    byId("payment-reference-field").hidden = cash;
    if (cash) reference.value = "";
  }

  function showPaymentSummary(member, lines, refund) {
    byId("payment-summary").replaceChildren(element("strong", member.name + " · " + member.code),
      ...lines.map(line => moneyLine(line.label, line.amount)),
      ...(refund ? [moneyLine("Phần chia", member.shareVnd), moneyLine("Đã trả sau hoàn tiền", member.netRepaidVnd)] : []),
      moneyLine(refund ? "Cần hoàn lại" : "Còn phải thu", refund ? member.refundDueVnd : member.dueVnd));
  }

  function openAction(next) {
    action = next;
    const reverse = !!next.receipt;
    dialog.querySelector("form").reset();
    showError("");
    fields.disabled = false;
    submit.disabled = false;
    submit.textContent = reverse ? "Hủy ghi nhận" : "Xác nhận";
    byId("payment-title").textContent = reverse ? "Hủy ghi nhận" :
      next.refund ? "Ghi nhận hoàn tiền" : "Xác nhận đã thanh toán";
    byId("payment-details").hidden = reverse;
    byId("payment-note").textContent = reverse
      ? "Số dư sẽ được tính lại. Dùng khi giao dịch đã được ghi nhận nhầm."
      : next.refund ? "Chỉ ghi nhận khi đã hoàn lại đủ tiền. Trang này không chuyển tiền."
        : "Chỉ ghi nhận khi đã nhận đủ tiền. Trang này không chuyển tiền.";
    reason.maxLength = reverse ? 180 : 280;
    if (reverse) {
      const receipt = next.receipt;
      byId("payment-summary").replaceChildren(
        element("strong", receipt.memberName + " · " + receipt.memberCode),
        moneyLine("Đã ghi nhận", Math.abs(receipt.amountVnd)),
        element("p", clock.format(new Date(receipt.paidAt)), "hint"));
    } else {
      showPaymentSummary(next.member, next.lines, next.refund);
      paidAt.value = localClock.format(new Date()).replace(" ", "T");
      setMethod();
    }
    dialog.showModal();
    (reverse ? reason : method).focus();
  }

  function focusMember(code) {
    const summary = [...byId("roster").querySelectorAll("details[data-member]")]
      .find(row => row.dataset.member === code)?.querySelector("summary");
    (summary ?? historyButton).focus();
  }

  function closeAction() {
    dialog.close();
    if (action.trigger.isConnected) action.trigger.focus();
    else focusMember(action.member?.code);
  }

  let historyVersion = 0;
  let lastHistory;
  async function refreshHistory(message = "", background = false) {
    const version = ++historyVersion;
    const entries = byId("payment-history-entries");
    const status = byId("payment-history-message");
    if (!background) {
      status.textContent = "Đang tải…";
      entries.replaceChildren();
    }
    try {
      const result = await request(path);
      if (version !== historyVersion || !history.open) return;
      const serialized = JSON.stringify(result);
      if (background && lastHistory === serialized) return;
      lastHistory = serialized;
      entries.replaceChildren();
      for (const receipt of result.entries) {
        const row = element("article", undefined, "payment-entry wrap");
        const reversal = !!receipt.reversesEntryId;
        const direction = receipt.amountVnd < 0 ? "Hoàn tiền" : "Thanh toán";
        row.append(element("strong", (reversal ? "Hủy ghi nhận · " : "") + direction + " · " +
          receipt.memberName + " · " + receipt.memberCode + " · " + money(Math.abs(receipt.amountVnd))),
        element("p", "Ghi nhận lúc " + clock.format(new Date(receipt.recordedAt)) + " · " + receipt.actorName, "hint"),
        element("p", receipt.reason));
        if (!reversal) {
          row.append(element("p", methods[receipt.method] + " · " + clock.format(new Date(receipt.paidAt)), "hint"));
          const breakdown = element("details");
          breakdown.append(element("summary", receipt.kind === "refund" ? "Chi tiết khoản đã hoàn tiền" : "Chi tiết khoản đã thanh toán"));
          for (const line of receipt.breakdown) {
            breakdown.append(moneyLine((line.after ?? line.before ?? line.lastKnown)?.label ?? "Khoản chi", line.amount));
            if (!line.complete) breakdown.append(element("p", "Lịch sử khoản chi không đầy đủ.", "error"));
            for (const [label, version] of [["Trước khi xóa", line.lastKnown], ["Trước thay đổi", line.before], ["Khi ghi nhận khoản nợ", line.after]]) {
              if (!version) continue;
              breakdown.append(element("p", label + " · " + version.label),
                moneyLine("Tổng khoản chi", version.amount), moneyLine("Phần mỗi người", version.each),
                moneyLine("Phần lẻ chủ nhóm", version.hostRemainder), moneyLine("Phần của thành viên", version.share),
                element("p", version.participants.map(person => person.name + " · " + person.code).join(", "), "hint"));
            }
            if (!line.after && (line.before || line.lastKnown)) {
              breakdown.append(moneyLine("Phần sau khi xóa", 0));
            }
            if (line.settled?.length) {
              breakdown.append(moneyLine("Đã ghi nhận trước đó", line.settled.reduce((sum, item) => sum + item.amount, 0)));
            }
          }
          row.append(breakdown);
          if (receipt.reference) row.append(element("p", "Mã giao dịch · " + receipt.reference, "hint"));
        }
        if (receipt.reversedByEntryId) row.append(element("strong", "Đã hủy ghi nhận", "danger"));
        if (receipt.canReverse) {
          const button = element("button", "Hủy ghi nhận", "outline");
          button.type = "button";
          button.onclick = () => openAction({ receipt, trigger: button });
          row.append(button);
        }
        entries.append(row);
      }
      status.textContent = message || (result.entries.length ? "" : "Chưa có khoản thanh toán nào.");
    } catch (error) {
      if (background || version !== historyVersion || !history.open) return;
      status.textContent = error.message;
      const retry = element("button", "Thử lại", "outline");
      retry.type = "button";
      retry.onclick = () => refreshHistory(message);
      entries.append(retry);
    }
    if (message && history.open) status.focus();
  }

  let historyTimer;
  function pollHistory() {
    clearInterval(historyTimer);
    if (!history.open || document.hidden) return;
    historyTimer = setInterval(() => refreshHistory("", true), 5000);
  }
  document.addEventListener("visibilitychange", () => {
    pollHistory();
    if (!document.hidden && history.open) refreshHistory("", true);
  });
  window.addEventListener("focus", () => {
    if (history.open && !document.hidden) refreshHistory("", true);
  });
  history.addEventListener("close", () => { historyVersion++; pollHistory(); });
  historyButton.onclick = () => {
    history.showModal();
    pollHistory();
    void refreshHistory();
  };
  history.onclose = () => historyButton.focus();
  method.onchange = setMethod;
  cancel.onclick = closeAction;
  dialog.oncancel = event => {
    event.preventDefault();
    if (!saving) closeAction();
  };

  function newSubmission() {
    const note = reason.value.trim();
    if (!note) {
      showError(action.receipt ? "Cần nhập lý do hủy ghi nhận." : "Cần nhập lý do xác nhận.", "reason");
      return;
    }
    const common = { reason: note };
    if (action.receipt) return { ...common, paymentId: action.receipt.entryId };
    if (!/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}$/.test(paidAt.value)) {
      showError("Nhập thời gian thanh toán hợp lệ.", "paidAt");
      return;
    }
    return { ...common, memberId: action.id, dueIds: action.lines.map(line => line.dueId),
      amount: action.refund ? action.member.refundDueVnd : action.member.dueVnd,
      method: method.value, paidAt: paidAt.value + ":00+07:00", reference: reference.value.trim() || null };
  }

  async function showConflict({ draft }) {
    showEvent(draft);
    const message = "Sự kiện đã thay đổi. Kiểm tra thông tin mới trước khi xác nhận.";
    if (action.receipt) {
      dialog.close();
      await refreshHistory(message);
      return;
    }
    const member = draft.view.members.find(row => row.code === action.member.code);
    action.lines = draft.openDues.filter(line => line.memberId === action.id);
    if (member) showPaymentSummary(member, action.lines, action.refund);
    action.member = member ?? action.member;
    const eligible = action.refund ? member?.status === "refund_due" :
      member?.status === "due" && draft.bill.members.some(row => row.id === action.id);
    const refundWarning = "Kiểm tra số tiền đã hoàn trước khi xác nhận lại.";
    if (!eligible) {
      fields.disabled = true;
      submit.disabled = true;
      showError("Thành viên này không còn khoản có thể xác nhận." + (action.refund ? " " + refundWarning : ""));
    } else {
      showError(action.refund ? message + " " + refundWarning : message);
    }
  }

  dialog.querySelector("form").onsubmit = async event => {
    event.preventDefault();
    if (saving || submit.disabled) return;
    const payload = action.payload ?? newSubmission();
    if (!payload) return;
    action.payload = payload;
    saving = true;
    submit.disabled = cancel.disabled = fields.disabled = true;
    submit.textContent = "Đang lưu…";
    showError("");
    const reversal = !!action.receipt;
    try {
      const result = await request(reversal ? path + "/reverse" : action.refund ? path + "/refunds" : path, payload);
      action.payload = null;
      fields.disabled = submit.disabled = false;
      submit.textContent = reversal ? "Hủy ghi nhận" : "Xác nhận";
      if (result.conflict) {
        await showConflict(result.conflict);
        return;
      }
      showEvent(result.draft);
      const message = reversal ? "Đã hủy ghi nhận." : result.reversed
        ? "Giao dịch này đã được hủy ghi nhận."
        : action.refund ? "Đã ghi nhận hoàn tiền." : "Đã ghi nhận thanh toán.";
      byId("save-status").textContent = message;
      dialog.close();
      if (reversal) await refreshHistory(message);
      else focusMember(action.member.code);
    } catch (error) {
      submit.disabled = false;
      if (error.code) {
        action.payload = null;
        fields.disabled = false;
        submit.textContent = reversal ? "Hủy ghi nhận" : "Xác nhận";
        showError(error.message, error.path);
      } else {
        submit.textContent = "Thử lại";
        showError("Chưa xác nhận đã lưu. Thử lại để kiểm tra kết quả.");
      }
    } finally {
      saving = cancel.disabled = false;
    }
  };

  return async (member, balance, trigger, refund = false) => {
    trigger.disabled = true;
    try {
      const current = await request(eventPath);
      const latest = current.view.members.find(row => row.code === balance.code);
      const lines = current.openDues.filter(line => line.memberCode === balance.code);
      if (current.completedAt || !lines.length || latest?.status !== (refund ? "refund_due" : "due") ||
          (!refund && !current.bill.members.some(row => row.id === member.id))) {
        showEvent(current);
        byId("save-status").textContent = "Thành viên này không còn khoản có thể xác nhận.";
        focusMember(balance.code);
        return;
      }
      trigger.disabled = false;
      openAction({ id: lines[0].memberId, member: latest, lines, trigger, refund });
    } catch (error) {
      byId("save-status").textContent = error.message;
    } finally {
      trigger.disabled = false;
    }
  };
}
