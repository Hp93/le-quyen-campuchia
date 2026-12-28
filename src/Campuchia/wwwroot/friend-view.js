import { element, money, moneyLine } from "./breakdown.js";
import { icon } from "./icons.js";

export const displayDate = date => date.split("-").reverse().join("/");

export function renderEventStatus(badge, status) {
  badge.classList.remove("draft", "ongoing", "complete");
  badge.classList.add(status);
  badge.textContent = status === "draft" ? "Bản nháp" : status === "complete" ? "Đã hoàn tất" : "Đang diễn ra";
  if (status === "complete") badge.prepend(icon("done"));
}

const updateTime = new Intl.DateTimeFormat("vi-VN", {
  dateStyle: "short", timeStyle: "short", timeZone: "Asia/Ho_Chi_Minh"
});
export const displayUpdateTime = value => "Cập nhật lúc " + updateTime.format(new Date(value));

const statuses = {
  host: ["crown", "Chủ nhóm · Đã chi"],
  host_refund: ["refund", "Chủ nhóm · Cần hoàn tiền"],
  due: ["clock", "Cần thanh toán"],
  paid: ["done", "Đã thanh toán"],
  review: ["clock", "Đang kiểm tra · Vui lòng không chuyển thêm"],
  refund_due: ["refund", "Người tạo nhóm cần hoàn lại"],
  refunded: ["done", "Đã hoàn tiền"],
  none: [null, "Không cần thanh toán"]
};
const pendingReasons = {
  review: "Chờ kiểm tra giao dịch",
  refund: "Chờ chủ nhóm hoàn tiền",
  review_and_refund: "Chờ kiểm tra và hoàn tiền"
};

function memberBreakdown(member, hostDetail, showParticipants, owner, members) {
  const detail = element("div", undefined, "breakdown");
  if (member.isHost && hostDetail.refundRecipients.length) {
    detail.append(element("h3", "Cần hoàn tiền"));
    if (owner?.recordRefund) {
      for (const recipient of members.filter(row => row.refundDueVnd > 0)) {
        detail.append(moneyLine(recipient.name + " · " + recipient.code, recipient.refundDueVnd));
        if (recipient.status === "refund_due") detail.append(refundButton(owner, recipient));
      }
    } else {
      for (const refund of hostDetail.refundRecipients) detail.append(moneyLine(refund.name, refund.amountVnd));
    }
  }
  for (const expense of member.lines) {
    const line = moneyLine(expense.label, expense.participationVnd);
    line.classList.add("detail");
    line.firstChild.append(element("small",
      " · " + money(expense.amountVnd) + " / " + expense.selectedNames.length + " người", "expense-context"));
    detail.append(line);
  }
  if (!member.lines.length) detail.append(element("p", "Chưa có khoản chi liên quan.", "hint"));
  if (member.isHost) {
    const participation = moneyLine("Phần tham gia", hostDetail.participationVnd);
    participation.classList.add("breakdown-total");
    detail.append(participation, moneyLine("Phần lẻ người tạo nhóm chịu", hostDetail.hostRemainderVnd));
  }
  const total = moneyLine("Tổng phần chia", member.shareVnd);
  total.classList.add("breakdown-total");
  detail.append(total);
  if (!member.isHost) {
    detail.append(moneyLine("Đã trả", member.netRepaidVnd));
    const references = member.paymentReferences ?? (member.paymentReference ? [member.paymentReference] : []);
    const history = element("div", undefined, "line");
    const codes = element("div", undefined, "friend-references");
    if (!references.length) codes.textContent = "Chưa có";
    for (const code of references) {
      const reference = element("b", code, "friend-reference");
      if (!member.hasOpenRequest || code !== member.paymentReference) reference.classList.add("past");
      codes.append(reference);
    }
    history.append(element("span", "Mã tham chiếu"), codes);
    detail.append(history);
    if (member.status === "review") {
      const review = element("div", undefined, "line breakdown-balance");
      review.append(element("span", "Trạng thái"), element("b", "Đang kiểm tra"));
      detail.append(review);
    } else if (member.refundDueVnd || member.dueVnd) {
      const balance = member.refundDueVnd ? moneyLine("Cần hoàn lại", member.refundDueVnd)
        : moneyLine("Cần thanh toán", member.dueVnd);
      balance.classList.add("breakdown-balance");
      detail.append(balance);
    }
  }
  if (member.lines.length) {
    const participants = element("details", undefined, "breakdown-participants");
    participants.open = showParticipants;
    const summary = element("summary", "Người cùng chia");
    summary.prepend(icon("down"));
    participants.append(summary);
    for (const expense of member.lines) {
      const names = element("p", undefined, "wrap");
      names.append(element("strong", expense.label + " · "),
        document.createTextNode(expense.selectedNames.join(", ")));
      if (expense.hostRemainderVnd) {
        names.append(element("small", " · Phần lẻ " + money(expense.hostRemainderVnd)));
      }
      participants.append(names);
    }
    detail.append(participants);
  }
  return detail;
}

function refundButton(owner, member) {
  const button = element("button", "Ghi nhận hoàn tiền", "outline");
  button.type = "button";
  button.setAttribute("aria-label", button.textContent + " · " + member.name + " · " + member.code);
  button.onclick = () => owner.recordRefund(null, member, button, true);
  return button;
}

function memberRow(member, hostDetail, owner, previous, members, openQr) {
  const refunds = hostDetail.refundRecipients;
  const status = member.isHost && refunds.length ? "host_refund" : member.status;
  const amount = status === "host_refund" ? refunds.reduce((sum, row) => sum + row.amountVnd, 0)
    : status === "refund_due" ? member.refundDueVnd : status === "due" ? member.dueVnd : member.shareVnd;
  const [symbol, text] = statuses[status];
  const row = element("div", undefined, "friend-row " + status);
  const details = element("details");
  details.dataset.member = member.code;
  details.open = previous?.open ?? false;
  const summary = element("summary");
  const avatar = element("span", undefined, "member-avatar");
  avatar.append(icon(symbol ?? "done"));
  avatar.setAttribute("aria-hidden", "true");
  const label = element("span", undefined, "friend-member-name");
  const name = member.name + (owner && member.isHost ? " (Bạn)" : "");
  const title = element("span", name, owner && member.isHost ? "host-tag" : undefined);
  if (owner) title.append(element("span", " · " + member.code, "member-code"));
  const badge = element("small", text, "friend-status");
  label.append(title, badge);
  summary.append(avatar, label, element("b", money(amount), "amount"), icon("down"));
  details.append(summary);
  row.append(details);
  if (openQr && member.qrKey) {
    const qr = element("button", "Mã QR", "primary friend-qr icon-label");
    qr.type = "button";
    qr.setAttribute("aria-label", qr.textContent + " · " + member.name + " · " + member.code);
    qr.prepend(icon("qr"));
    qr.onclick = () => openQr(member, qr);
    row.append(qr);
  }
  const editable = owner?.members.get(member.code);
  if (editable && !member.isHost) {
    const edit = element("button", undefined, "quiet edit-member");
    edit.type = "button";
    edit.setAttribute("aria-label", "Sửa thành viên " + member.name + " · " + member.code);
    edit.append(icon("edit"));
    edit.onclick = () => owner.editMember(editable);
    row.append(edit);
  }
  function populate() {
    if (!details.open || details.children.length > 1) return;
    const breakdown = memberBreakdown(member, hostDetail, previous?.showParticipants ?? false, owner, members);
    const openDues = owner?.openDues.filter(line => line.memberCode === member.code) ?? [];
    if (openDues.length) {
      breakdown.append(element("h3", "Các khoản chưa quyết toán"),
        ...openDues.map(line => moneyLine(line.label, line.amount)));
    }
    if (editable && member.status === "due" && owner.confirmPayment) {
      const confirm = element("button", "Xác nhận đã thanh toán", "outline confirm-payment");
      confirm.type = "button";
      confirm.onclick = () => owner.confirmPayment(editable, member, confirm);
      breakdown.append(confirm);
    }
    if (owner?.recordRefund && member.status === "refund_due") breakdown.append(refundButton(owner, member));
    details.append(breakdown);
  }
  details.addEventListener("toggle", populate);
  populate();
  return row;
}

export function memberRows(container, view, owner, openQr) {
  const expanded = new Map([...container.querySelectorAll("details[data-member][open]")].map(row => [
    row.dataset.member, { open: true, showParticipants: !!row.querySelector(".breakdown-participants[open]") }
  ]));
  return view.members.map(member => memberRow(member, view.hostDetail, owner, expanded.get(member.code), view.members, openQr));
}

function metadata(value, symbol) {
  const row = element("span", undefined, "icon-label");
  row.append(icon(symbol), document.createTextNode(value));
  return row;
}

export function renderFriend(container, view, heading = "h1", openQr) {
  const active = document.activeElement;
  const focused = container.contains(active)
    ? active.closest(".friend-row")?.querySelector("details[data-member]")?.dataset.member
    : undefined;
  const participantSummary = !!active.closest(".breakdown-participants");
  const card = element("article", undefined, "friend-card");
  const header = element("div", undefined, "friend-heading");
  const art = element("img", undefined, "event-art");
  art.src = "/event-art.svg";
  art.alt = "";
  const meta = element("div", undefined, "event-meta");
  meta.append(metadata(displayDate(view.date), "calendar"), metadata(view.activeMemberCount + " thành viên", "users"));
  const badge = element("p", undefined, "friend-event-status");
  renderEventStatus(badge, view.status);
  header.append(element(heading, view.title, "wrap"), badge, meta, art);
  const list = element("div", undefined, "friend-list");
  const pending = !view.friendsToPay && view.pendingReason ? " · " + pendingReasons[view.pendingReason] : "";
  const count = element("h2", undefined, "friend-count icon-label");
  count.append(icon(view.status === "complete" ? "done" : "users"),
    document.createTextNode(view.friendsToPay + " người cần thanh toán" + pending));
  list.append(count, ...memberRows(container, view, undefined, openQr));
  card.append(header);
  if (view.status === "complete") {
    card.append(element("p", "Cảm ơn mọi người đã tham gia! Hẹn gặp lại nhé!", "friend-thanks"));
  }
  card.append(list);
  const time = element("time", undefined, "hint icon-label");
  time.append(icon("clock"), document.createTextNode(displayUpdateTime(view.updatedAt)));
  time.dateTime = view.updatedAt;
  container.replaceChildren(card, time);
  if (focused) {
    const row = container.querySelector('[data-member="' + focused + '"]');
    const target = active.matches(".friend-qr") ? row?.closest(".friend-row")?.querySelector(".friend-qr") : null;
    (target ?? row?.querySelector(participantSummary ? ".breakdown-participants summary" : "summary"))?.focus({ preventScroll: true });
  }
}
