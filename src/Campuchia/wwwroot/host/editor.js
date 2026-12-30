import { paymentQr } from "../common/payment-qr.js";
import { byId, element, money, moneyLine, renderExpenses } from "../common/breakdown.js";
import { displayDate, displayUpdateTime, memberRows, renderEventStatus, renderFriend } from "../common/friend-view.js";
import { icon } from "../common/icons.js";
import { setupPayments } from "./payments.js";
import { setupReceiving } from "./receiving.js";

const dialog = byId("editor");
const form = dialog.querySelector("form");
let accepted = null;
let draft = null;
let token;
let busy = false;
const eventsPath = "/api/host/events";
const messages = {
  invalid_title: "Nhập tên sự kiện, tối đa 70 ký tự.",
  invalid_date: "Chọn ngày hợp lệ.",
  invalid_code: "Dùng 4 chữ cái không dấu hoặc chữ số.",
  duplicate_code: "Mã sự kiện đã được sử dụng.",
  code_locked: "Mã sự kiện đã cố định sau khi xuất bản.",
  sharing_qr_setup: "Xác minh tài khoản nhận tiền đang chọn trước khi bật chia sẻ.",
  sharing_qr_unavailable: "Kiểm tra mã QR của các thành viên cần thanh toán trước khi chia sẻ.",
  publish_requires_expense: "Thêm ít nhất một khoản chi để xuất bản.",
  invalid_sharing: "Không thể thay đổi trạng thái chia sẻ.",
  codes_exhausted: "Đã hết mã sự kiện.",
  members_exhausted: "Đã hết mã thành viên cho sự kiện này.",
  sole_member: "Hãy sửa hoặc xóa khoản chi chỉ có người này trước.",
  host_required: "Không thể xóa chủ nhóm.",
  host_name_readonly: "Tên chủ nhóm lấy từ tài khoản đăng nhập.",
  unknown_expense: "Khoản chi này đã bị xóa.",
  name_required: "Nhập tên thành viên.",
  name_length: "Tên thành viên dài tối đa 48 ký tự.",
  duplicate_name: "Tên này đã có trong nhóm.",
  label_required: "Nhập tên khoản chi.",
  label_length: "Tên khoản chi dài tối đa 60 ký tự.",
  invalid_amount: "Nhập số tiền nguyên dương, tối đa 12 chữ số (ví dụ 120.000).",
  invalid_payment_amount: "Số tiền thanh toán không hợp lệ.",
  invalid_payment_method: "Chọn phương thức thanh toán.",
  invalid_payment_time: "Nhập thời gian thanh toán hợp lệ.",
  invalid_payment_reference: "Chỉ dùng mã giao dịch cho chuyển khoản, tối đa 60 ký tự.",
  payment_reason_required: "Cần nhập lý do xác nhận.",
  payment_reason_length: "Lý do xác nhận dài tối đa 280 ký tự.",
  reversal_reason_length: "Lý do hủy dài tối đa 180 ký tự.",
  payment_total_limit: "Tổng tiền đã thu vượt giới hạn tính toán.",
  refund_storage_rejected: "Chưa lưu khoản hoàn tiền. Cơ sở dữ liệu từ chối bản ghi. Hãy kiểm tra phiên bản cơ sở dữ liệu trên máy chủ.",
  selection_required: "Chọn ít nhất một người để chia tiền.",
  body_limit: "Hóa đơn vượt quá giới hạn 256 KiB. Hãy rút gọn trước khi gửi lại.",
  total_limit: "Tổng chi vượt giới hạn tính toán.",
  required: "Thiếu thông tin bắt buộc.",
  unknown_host: "Chủ nhóm phải là thành viên trong nhóm.",
  duplicate_id: "Mã định danh bị trùng.",
  unknown_participant: "Người được chọn chưa có trong nhóm.",
  duplicate_participant: "Một thành viên được chọn nhiều lần.",
  invalid_json: "Dữ liệu hóa đơn không hợp lệ.",
  invalid_content_type: "Định dạng hóa đơn không hợp lệ."
};

function amountValue() {
  const raw = byId("amount").value;
  if (!/^(?:[0-9]{1,12}|[1-9][0-9]{0,2}(?:\.[0-9]{3}){1,3})$/.test(raw)) return null;
  return Number(raw.replaceAll(".", "")) || null;
}

const selectedIds = () => Array.from(byId("participants").querySelectorAll(":checked"), input => input.value);

function preview() {
  const count = selectedIds().length;
  const amount = amountValue();
  byId("selected-count").textContent = "Cùng chia (" + count + ")";
  const box = byId("preview");
  box.replaceChildren();
  if (!count) box.textContent = messages.selection_required;
  else if (amount) box.append(moneyLine("Mỗi người", Math.floor(amount / count)),
    moneyLine("Phần lẻ người tạo nhóm chịu", amount % count));
  else box.textContent = "Nhập số tiền để xem phần chia.";
}

function participantInputs(ids) {
  const selected = new Set(ids);
  byId("participants").replaceChildren(...accepted.bill.members.map(m => {
    const label = element("label", undefined, "check");
    const input = element("input");
    input.type = "checkbox";
    input.value = m.id;
    input.checked = selected.has(m.id);
    input.setAttribute("aria-describedby", "preview");
    label.append(input, element("span", m.name, "wrap"));
    return label;
  }));
  preview();
}

function clearErrors() {
  for (const node of form.querySelectorAll(".error")) node.textContent = "";
  for (const node of form.querySelectorAll("[aria-invalid]")) node.removeAttribute("aria-invalid");
}

function showError(field, code) {
  const text = messages[code] || messages.invalid_json;
  const error = byId(field + "-error") || byId("form-error");
  const input = field === "participants" ? byId(field).querySelector("input") : byId(field);
  if (field !== "participants" || code !== "selection_required") error.textContent = text;
  if (input) input.setAttribute("aria-invalid", "true");
  (input || error).focus();
  return null;
}

async function request(path, body, headers) {
  const response = await fetch(path, body ? {
    method: "POST",
    headers: { "Content-Type": "application/json", "X-CSRF-TOKEN": token, ...headers },
    body: JSON.stringify(body)
  } : { cache: "no-store", signal: AbortSignal.timeout(5000) });
  if (response.status === 401 || response.status === 403) {
    location.replace("/sign-in");
    throw new Error("Vui lòng đăng nhập lại.");
  }
  if (response.status === 404) throw new Error("Không tìm thấy sự kiện.");
  if (response.status >= 500) {
    const error = (await response.json().catch(() => null))?.errors?.[0];
    if (error?.code === "key_unavailable") throw Object.assign(new Error("Không thể mở khóa đã lưu. Kiểm tra cấu hình bảo vệ khóa hoặc nhập khóa mới."), error);
    if (error?.code === "refund_storage_rejected")
      throw Object.assign(new Error(messages[error.code]), error);
    throw new Error("Không thể hoàn tất yêu cầu trên máy chủ.");
  }
  if (response.status === 204) return;
  const data = await response.json();
  if (response.ok) return data;
  if (response.status === 409) return { conflict: data };
  const error = data.errors?.[0];
  throw Object.assign(new Error(messages[error?.code] || messages.invalid_json), error);
}

function showList(events) {
  byId("events").hidden = false;
  byId("empty-list").hidden = !!events.length;
  document.querySelector("table").hidden = !events.length;
  const headings = [...document.querySelectorAll("th")].map(th => th.textContent);
  byId("rows").replaceChildren(...events.map(item => {
    const row = element("tr");
    const link = element("a", item.title, "wrap");
    link.href = "/events/" + item.id;
    const name = element("td");
    name.append(link, element("small", "Mã " + item.code));
    row.append(name);
    const values = [displayDate(item.date), item.count, item.owing ? item.settled + "/" + item.owing : "—",
      money(item.total), money(item.collect), money(item.refund)];
    values.forEach((value, index) => {
      const cell = element("td");
      cell.dataset.label = headings[index + 1];
      cell.append(element("span", value));
      row.append(cell);
    });
    const status = element("td");
    const badge = element("span", undefined, "event-badge");
    status.dataset.label = headings.at(-1);
    renderEventStatus(badge, item.status === "complete" ? item.status : item.shareStatus === "draft" ? "draft" : item.status);
    status.append(badge);
    row.append(status);
    row.onclick = event => { if (!event.target.closest("a")) link.click(); };
    return row;
  }));
}

function showEvent(saved) {
  accepted = saved;
  byId("event").hidden = false;
  document.title = saved.title + " · Campuchia";
  byId("event-title").textContent = saved.title;
  const { bill, result, view } = saved;
  const complete = !!saved.completedAt;
  renderEventStatus(byId("event-state"), complete ? "complete" : saved.shareStatus === "draft" ? "draft" : view.status);
  for (const id of ["edit-details", "add-member", "add-expense"]) byId(id).hidden = complete;
  byId("event-lifecycle").textContent = complete ? "Mở lại sự kiện" : "Hoàn tất sự kiện";
  const date = element("span", undefined, "icon-label");
  date.append(icon("calendar"), document.createTextNode(displayDate(saved.date)));
  const people = element("span", undefined, "icon-label");
  people.append(icon("users"), document.createTextNode(view.activeMemberCount + " người"));
  byId("metadata").replaceChildren(date, people, element("span", "Mã " + saved.code));
  for (const warning of saved.qrWarnings ?? []) {
    const message = warning.code === "amount_limit" ? "Số tiền vượt giới hạn mã QR" : "Đã hết mã QR cho thành viên này";
    byId("metadata").append(element("span", message + " · " + warning.name + " · " + warning.memberCode));
  }
  if (saved.shareStatus !== "draft")
    byId("metadata").append(element("span", saved.shareStatus === "on" ? (saved.sharingBlock ? "Tạm dừng chia sẻ" : "Đang chia sẻ") : "Đã tắt chia sẻ"));

  const friends = view.members.filter(member => !member.isHost);
  const sum = key => friends.reduce((total, member) => total + (member[key] ?? 0), 0);
  const owing = friends.filter(member => member.shareVnd || member.netRepaidVnd ||
    ["review", "paid", "refunded"].includes(member.status));
  const settled = owing.filter(member => ["paid", "refunded"].includes(member.status)).length;
  byId("event-stats").replaceChildren(
    stat("wallet", "Tổng chi", result.totalVnd),
    stat("done", "Đã thu", sum("netRepaidVnd")),
    stat("clock", "Còn phải thu", sum("dueVnd"), "collect"),
    stat("refund", "Cần hoàn lại", sum("refundDueVnd")));
  byId("member-count").textContent = view.activeMemberCount;
  const progress = byId("member-progress");
  progress.hidden = !owing.length;
  progress.textContent = settled + "/" + owing.length + " đã thanh toán";
  const roster = byId("roster");
  roster.replaceChildren(...memberRows(roster, view, complete ? undefined : {
    members: new Map(bill.members.map(member => [member.code, member])),
    editMember: member => openEditor("member", member),
    confirmPayment: openPayment,
    recordRefund: openPayment,
    openDues: saved.openDues ?? []
  }));
  byId("expense-count").textContent = bill.expenses.length;
  byId("total").textContent = money(result.totalVnd);
  const updated = byId("event-updated");
  updated.dateTime = view.updatedAt;
  updated.replaceChildren(icon("clock"), document.createTextNode(displayUpdateTime(view.updatedAt)));
  renderExpenses(byId("expenses"), bill.expenses, complete ? undefined : expense => openEditor("expense", expense));
}

function stat(symbol, label, amount, id) {
  const item = element("div", undefined, "event-stat " + symbol);
  const tile = element("span", undefined, "icon-tile");
  tile.append(icon(symbol));
  const text = element("div", undefined, "stat-text");
  const value = element("dd", money(amount), amount >= 100000000 ? "long" : undefined);
  if (id) value.id = id;
  text.append(element("dt", label), value);
  item.append(text, tile);
  return item;
}

function pageError(error) {
  byId("page-error").hidden = false;
  byId("page-error").textContent = error.message + " Vui lòng tải lại trang.";
}

async function loadPage() {
  token = (await request("/api/host/session")).token;
  if (location.pathname === "/") showList(await request(eventsPath));
  else await openEvent();
}

const eventPath = "/api/host" + location.pathname;
const openPayment = setupPayments({ request, eventPath, showEvent });
setupReceiving(request);
const sharingDialog = byId("sharing-dialog");
const friendPreviewDialog = byId("friend-preview-dialog");
const shareDisclosure = "Ai biết hoặc đoán được mã sự kiện đều có thể xem tên, phần chia và trạng thái của mọi thành viên, cùng mã QR khi có. Mã QR hiển thị đầy đủ tên, số tài khoản người nhận và có thể lưu thành ảnh. Tắt chia sẻ không xóa ảnh đã lưu.";
let savingSharing = false;
let previewStream;
let previewVersion = 0;
let previewJson;
let previewEventPath;
const previewQr = paymentQr((path, view) => {
  if (!friendPreviewDialog.open || previewStream?.url !== new URL(path + "/updates", location.origin).href) return;
  if (view) updateFriendPreview(path, view);
  else refreshFriendPreview(path);
});

function updateFriendPreview(path, view) {
  const json = JSON.stringify(view);
  if (json === previewJson) return;
  previewJson = json;
  if (!view) {
    byId("friend-preview").replaceChildren(element("p", "Không tìm thấy sự kiện"));
    return;
  }
  renderFriend(byId("friend-preview"), view, "h2", (member, trigger) => previewQr.open(path, member, trigger));
}

async function refreshFriendPreview(path) {
  const version = ++previewVersion;
  try {
    let response = await fetch(path, { cache: "no-store", signal: AbortSignal.timeout(5000) });
    if (version !== previewVersion || !friendPreviewDialog.open) return;
    const unavailable = response.status === 404;
    if (unavailable) previewQr.sync(null);
    if (unavailable && path !== previewEventPath && previewEventPath)
      response = await fetch(previewEventPath, { cache: "no-store", signal: AbortSignal.timeout(5000) });
    if (!response.ok && response.status !== 404) throw new Error();
    const view = response.ok ? await response.json() : null;
    if (friendPreviewDialog.open && version === previewVersion) {
      if (!unavailable) previewQr.sync(view);
      updateFriendPreview(path, view);
    }
  } catch {
    if (friendPreviewDialog.open && version === previewVersion) {
      previewQr.suspend();
      updateFriendPreview(path, null);
    }
  }
}

friendPreviewDialog.addEventListener("close", () => {
  previewVersion++;
  previewEventPath = undefined;
  previewStream?.close();
  previewStream = undefined;
  previewQr.close();
});

async function openEvent() {
  showEvent(await request(eventPath));
}

function renderSharingStatus() {
  const sharing = accepted.shareStatus === "on";
  byId("share-url").value = new URL("/s/" + accepted.code, location.origin).href;
  byId("sharing-switch").setAttribute("aria-checked", String(sharing));
  const block = accepted.sharingBlock;
  byId("sharing-state").textContent = sharing ? (block ? "Tạm dừng chia sẻ" : "Đang chia sẻ") : "Đã tắt chia sẻ";
  byId("copy-link").disabled = !!block;
  byId("sharing-qr-setup").hidden = block !== "sharing_qr_setup";
  byId("sharing-qr-note").textContent = messages[block] ?? "";
  byId("sharing-note").textContent = "";
  byId("sharing-disclosure").textContent = accepted.shareStatus === "draft" ? shareDisclosure
    : sharing ? "Bạn bè sẽ không mở được liên kết khi chia sẻ đang tắt."
    : shareDisclosure + " Liên kết cũ sẽ hoạt động trở lại.";
}

async function changeSharing(from, to) {
  if (savingSharing) return;
  savingSharing = true;
  const errorText = byId("sharing-error");
  errorText.textContent = "";
  byId("sharing-switch").setAttribute("aria-disabled", "true");
  byId("sharing-cancel").disabled = true;
  try {
    const result = await request(eventPath + "/sharing", { from, to });
    if (result.conflict) {
      showEvent({ ...accepted, shareStatus: result.conflict.shareStatus });
      await openEvent();
      errorText.textContent = "Trạng thái chia sẻ đã thay đổi. Vui lòng kiểm tra lại.";
    } else {
      const code = result.path.split("/").at(-1);
      showEvent({ ...accepted, code, shareStatus: result.shareStatus,
        sharingBlock: result.shareStatus === "on" ? null : accepted.sharingBlock });
    }
  } catch (error) {
    if (error.code) errorText.textContent = error.message;
    else {
      errorText.textContent = "Chưa xác nhận trạng thái chia sẻ. Vui lòng thử lại.";
      try {
        await openEvent();
        if (accepted.shareStatus === to) errorText.textContent = "";
      } catch { /* Retain the last confirmed state. */ }
    }
  } finally {
    renderSharingStatus();
    byId("sharing-switch").removeAttribute("aria-disabled");
    byId("sharing-cancel").disabled = false;
    savingSharing = false;
  }
}

async function openSharingDialog(click) {
  const trigger = click.currentTarget;
  trigger.disabled = true;
  try {
    await openEvent();
    trigger.disabled = false;
    if (trigger.id === "open-preview") {
      renderFriend(byId("friend-preview"), accepted.view, "h2");
      previewJson = undefined;
      previewEventPath = eventPath + "/preview";
      friendPreviewDialog.showModal();
      if (accepted.shareStatus === "on") {
        const path = "/api/shared/" + accepted.code;
        previewStream = new EventSource(path + "/updates");
        previewStream.onmessage = previewStream.onerror = () => refreshFriendPreview(path);
        await refreshFriendPreview(path);
      }
    } else {
      byId("sharing-error").textContent = "";
      renderSharingStatus();
      sharingDialog.showModal();
    }
  } catch (error) {
    pageError(error);
  } finally {
    trigger.disabled = false;
  }
}

function example() {
  const code = byId("code").value;
  byId("example").textContent = /^[a-zA-Z0-9]{4}$/.test(code)
    ? "Ví dụ nội dung chuyển khoản · CPC" + code.toUpperCase() + "00101" : messages.invalid_code;
}

function openEditor(kind, item) {
  if (busy) return;
  form.reset();
  clearErrors();
  const creating = kind === "create";
  const details = creating || kind === "details";
  const member = kind === "member";
  const expense = kind === "expense";
  const editing = !!item && !creating;
  const title = details ? (creating ? "Tạo sự kiện" : "Sửa thông tin sự kiện")
    : member ? (editing ? "Sửa thành viên" : "Thêm người")
    : (editing ? "Sửa khoản chi" : "Thêm khoản chi");
  const submitLabel = creating ? "Tạo bản nháp" : editing ? "Lưu thay đổi" : "Thêm";
  draft = { kind, id: item?.id, submitLabel, revision: accepted?.revision };
  correctionStep();
  if (creating) draft.createKey = crypto.randomUUID();
  byId("dialog-title").textContent = title;
  byId("event-fields").hidden = !details;
  byId("member-fields").hidden = !member;
  byId("host-note").hidden = !creating;
  if (creating) byId("host-note").textContent = item.hostName + " là người tạo nhóm và trả tất cả các khoản chi.";
  byId("expense-fields").hidden = !expense;
  for (const id of ["delete-prompt", "conflict", "suggest"]) byId(id).hidden = true;
  byId("delete").hidden = !editing || details;
  byId("delete").textContent = member ? "Xóa thành viên" : "Xóa khoản chi";
  byId("submit").textContent = editLabel();
  byId("cancel").textContent = "Hủy";
  if (details) {
    byId("title").value = item.title ?? "";
    byId("date").value = item.date;
    byId("code").value = item.code;
    byId("code").readOnly = !creating && item.shareStatus !== "draft";
    example();
  }
  if (member) byId("name").value = item?.name ?? "";
  if (expense) {
    byId("label").value = item?.label ?? "";
    byId("amount").value = item?.amount ?? "";
    participantInputs(item?.participantIds ?? accepted.bill.members.map(m => m.id));
  }
  dialog.showModal();
  byId(details ? "title" : member ? "name" : "label").focus();
}

function candidate() {
  const { kind, id, revision } = draft;
  const change = { revision, id };
  if (kind === "create" || kind === "details") {
    const title = byId("title").value.trim();
    const date = byId("date").value;
    const code = byId("code").value;
    if (!title) return showError("title", "invalid_title");
    if (!date) return showError("date", "invalid_date");
    if (!/^[a-zA-Z0-9]{4}$/.test(code)) return showError("code", "invalid_code");
    if (kind === "details") return { kind, revision, title, date, code };
    return { title, date, code, createKey: draft.createKey };
  }
  if (kind === "member") {
    const name = byId("name").value.trim().normalize("NFC");
    if (!name) return showError("name", "name_required");
    return { ...change, kind: id ? "renameMember" : "addMember", name };
  }
  if (kind !== "expense") return { ...change, kind };
  const label = byId("label").value.trim();
  if (!label) return showError("label", "label_required");
  if (label.length > 60) return showError("label", "label_length");
  const amount = amountValue();
  if (!amount) return showError("amount", "invalid_amount");
  const participantIds = selectedIds();
  if (!participantIds.length) return showError("participants", "selection_required");
  return { ...change, kind: id ? "editExpense" : "addExpense", label, amount, participantIds };
}

function confirmRemoval() {
  const removingMember = draft.kind === "member" || draft.kind === "removeMember";
  draft.kind = removingMember ? "removeMember" : "deleteExpense";
  draft.submitLabel = byId("delete").textContent;
  clearErrors();
  for (const id of ["expense-fields", "member-fields", "delete"]) byId(id).hidden = true;
  byId("dialog-title").textContent = draft.submitLabel + "?";
  const prompt = byId("delete-prompt");
  prompt.hidden = false;
  const { members, expenses } = accepted.bill;
  if (removingMember) {
    const member = members.find(m => m.id === draft.id);
    const affected = expenses.filter(e => e.participantIds.includes(member.id));
    const sole = affected.filter(e => e.participantIds.length === 1);
    prompt.textContent = "Xóa " + member.name + " khỏi nhóm?";
    if (affected.length) prompt.textContent += " Khoản chi liên quan: " + affected.map(e => e.label).join(", ") + ".";
    if (sole.length) prompt.textContent += " Hãy sửa hoặc xóa trước: " + sole.map(e => e.label).join(", ") + ".";
  } else {
    const expense = expenses.find(e => e.id === draft.id);
    prompt.textContent = "Xóa “" + expense.label + "” và tính lại phần chia của các thành viên?";
  }
  byId("submit").textContent = editLabel();
  byId("cancel").focus();
}

function review(current, pending) {
  correctionStep();
  showEvent(current);
  const { members, expenses } = current.bill;
  const target = pending.kind.endsWith("Member") ? members : expenses;
  if (pending.id && !target.some(item => item.id === pending.id)) {
    dialog.close();
    byId("save-status").textContent = "Mục này đã bị xóa. Đã tải lại sự kiện.";
    return;
  }
  draft.revision = current.revision;
  if (draft.kind === "details" && current.shareStatus !== "draft") {
    byId("code").readOnly = true;
    byId("code").value = current.code;
    example();
  }
  const selectionChanged = pending.participantIds?.some(id => !members.some(member => member.id === id));
  if (draft.kind === "expense") participantInputs(pending.participantIds);
  if (draft.kind === "removeMember" || draft.kind === "deleteExpense") confirmRemoval();
  const box = byId("conflict");
  box.hidden = false;
  box.replaceChildren(element("strong", "Sự kiện đã thay đổi. Kiểm tra trước khi lưu lại."),
    element("p", current.title + " · " + current.code + " · " + displayDate(current.date)),
    element("p", members.map(m => m.name).join(", ")));
  if (selectionChanged) box.append(element("p", "Có thành viên đã bị xóa. Hãy kiểm tra lại người cùng chia."));
  const names = new Map(members.map(member => [member.id, member.name]));
  for (const expense of expenses) {
    box.append(moneyLine(expense.label, expense.amount),
      element("small", expense.participantIds.map(id => names.get(id)).join(", ")));
  }
  for (const member of current.result.members) box.append(moneyLine(names.get(member.id), member.costVnd));
  const sum = key => current.view.members.reduce((total, member) => total + (member[key] ?? 0), 0);
  box.append(moneyLine("Tổng chi", current.result.totalVnd), moneyLine("Đã thu", sum("netRepaidVnd")),
    moneyLine("Còn phải thu", sum("dueVnd")), moneyLine("Cần hoàn lại", sum("refundDueVnd")));
  byId("cancel").textContent = "Bỏ thay đổi";
  draft.submitLabel = draft.kind === "removeMember" || draft.kind === "deleteExpense"
    ? byId("delete").textContent : "Lưu thay đổi";
  byId("submit").textContent = editLabel();
  byId("cancel").focus();
}

function setBusy(value) {
  busy = value;
  for (const id of ["fields", "submit", "cancel", "delete", "correction-back"]) byId(id).disabled = busy;
}

function requiresCorrection() {
  return ["expense", "removeMember", "deleteExpense"].includes(draft.kind) &&
    (accepted.shareStatus !== "draft" || accepted.requiresCorrectionPreview);
}

function editLabel() {
  return draft.correction ? "Lưu thay đổi" : requiresCorrection() ? "Xem thay đổi" : draft.submitLabel;
}

function correctionStep(comparison, command) {
  const box = byId("correction-preview");
  const wasReviewing = !!draft.correction;
  if (comparison) draft.formTitle = byId("dialog-title").textContent;
  draft.correction = comparison && { command, token: comparison.previewToken };
  box.hidden = byId("correction-back").hidden = !comparison;
  byId("fields").hidden = !!comparison;
  if (wasReviewing) {
    byId("dialog-title").textContent = draft.formTitle;
    byId("delete").hidden = !draft.id || draft.kind !== "expense";
  }
  if (!comparison) return;
  byId("conflict").hidden = true;
  byId("delete").hidden = true;
  byId("dialog-title").textContent = "Xem thay đổi";
  const { before, after, affectedCodes, shareStatus } = comparison;
  const compare = (label, a, b) => element("p", label + " · " + a + " → " + b);
  const status = side => shareStatus === "draft" ? "Bản nháp" :
    side.view.status === "complete" ? "Đã hoàn tất" : "Đang diễn ra";
  const expense = (side, id) => {
    const line = side.bill.expenses.find(row => row.id === id);
    if (!line) return "—";
    const names = line.participantIds.map(pid => side.bill.members.find(row => row.id === pid).name);
    return line.label + " · " + money(line.amount) + " · " + names.join(", ");
  };
  box.replaceChildren(element("strong", "Hiện tại → Sau thay đổi"));
  if (command.kind === "removeMember") {
    const member = before.bill.members.find(row => row.id === command.id);
    box.append(element("p", "Xóa " + member.name + " · " + member.code + ". Lịch sử thanh toán được giữ nguyên."));
    for (const line of before.bill.expenses.filter(row => row.participantIds.includes(command.id)))
      box.append(compare("Khoản chi", expense(before, line.id), expense(after, line.id)));
  } else {
    box.append(compare("Khoản chi", expense(before, command.id), expense(after, command.id ?? "new")));
  }
  for (const [label, a, b] of [
    ["Tổng chi", before.result.totalVnd, after.result.totalVnd], ["Đã thu", before.net, after.net],
    ["Còn phải thu", before.collect, after.collect], ["Cần hoàn lại", before.refund, after.refund],
    ["Phần tham gia của chủ nhóm", before.view.hostDetail.participationVnd, after.view.hostDetail.participationVnd],
    ["Phần lẻ chủ nhóm chịu", before.view.hostDetail.hostRemainderVnd, after.view.hostDetail.hostRemainderVnd]
  ]) box.append(compare(label, money(a), money(b)));
  box.append(compare("Trạng thái", status(before), status(after)));
  const unchanged = element("details");
  unchanged.append(element("summary", "Thành viên không thay đổi"));
  const old = new Map(before.view.members.map(row => [row.code, row]));
  const next = new Map(after.view.members.map(row => [row.code, row]));
  const balance = (row, reopened = false) => !row ? "Đã rời nhóm · Phần chia " + money(0) : row.isHost
    ? "Chi phí " + money(row.shareVnd)
    : "Phần chia " + money(row.shareVnd) + " · Đã trả " + money(row.netRepaidVnd) + " · " +
      (row.status === "review" ? "Đang kiểm tra · " : "") +
      (row.refundDueVnd ? "Cần hoàn lại " + money(row.refundDueVnd) : row.dueVnd
        ? (reopened ? "Cần thanh toán thêm " : "Cần thanh toán ") + money(row.dueVnd)
        : row.status === "refunded" ? "Đã hoàn tiền" : row.status === "paid" ? "Đã thanh toán" : "Không cần thanh toán");
  for (const code of [...new Set([...old.keys(), ...next.keys()])].sort()) {
    const a = old.get(code), b = next.get(code);
    const parent = affectedCodes.includes(code) ? box : unchanged;
    parent.append(compare((b ?? a).name + " · " + code, balance(a),
      balance(b, a?.status === "paid" || a?.status === "refunded")));
  }
  if (unchanged.children.length > 1) box.append(unchanged);
  box.append(element("p", shareStatus === "on"
    ? "Các khoản đã trả được giữ nguyên. Bạn bè sẽ thấy thay đổi sau khi lưu."
    : "Các khoản đã trả được giữ nguyên. Thay đổi này vẫn ở chế độ riêng tư."));
  box.focus();
}

byId("correction-back").onclick = () => {
  correctionStep();
  clearErrors();
  byId("submit").textContent = editLabel();
  (draft.kind === "expense" ? byId("label") : byId("submit")).focus();
};

form.onsubmit = async event => {
  event.preventDefault();
  if (busy) return;
  clearErrors();
  const pending = draft.correction?.command ?? candidate();
  if (!pending) return;
  const creating = draft.kind === "create";
  const comparing = !draft.correction && requiresCorrection();
  setBusy(true);
  byId("submit").textContent = comparing ? "Đang tính…" : "Đang lưu…";
  byId("save-status").textContent = "";
  let result;
  try {
    const headers = draft.correction && { "X-Correction-Preview": draft.correction.token };
    result = await request(creating ? eventsPath : eventsPath + "/" + accepted.id + "/changes" +
      (comparing ? "/preview" : ""), pending, headers);
  } catch (error) {
    setBusy(false);
    if (!error.code) {
      byId("form-error").textContent = comparing ? "Chưa tải được thay đổi. Vui lòng thử lại." :
        "Chưa xác nhận đã lưu. Vui lòng thử lại.";
      byId("submit").textContent = "Thử lại";
      byId("submit").focus();
      return;
    }
    if (draft.correction) correctionStep();
    byId("submit").textContent = editLabel();
    const field = error.path?.split(".").pop();
    showError(field === "participantIds" ? "participants" : field, error.code);
    if (error.code === "duplicate_code") suggestCode();
    return;
  }
  if (creating) {
    location.assign("/events/" + result.id);
    return;
  }
  setBusy(false);
  if (result.conflict) return review(result.conflict, pending);
  if (comparing) {
    correctionStep(result, pending);
    byId("submit").textContent = editLabel();
    return;
  }
  dialog.close();
  showEvent(result);
  byId("save-status").textContent = "Đã lưu";
  const edited = [...byId("expenses").children].find(row => row.dataset.id === draft.id);
  const focus = draft.kind === "member" || draft.kind === "removeMember" ? "add-member"
    : draft.kind === "details" ? "edit-details" : "add-expense";
  (draft.kind === "expense" && edited ? edited : byId(focus)).focus();
};

async function suggestCode() {
  const original = draft;
  try {
    const { code } = await request(eventsPath + "/new-defaults");
    if (original !== draft) return;
    const button = byId("suggest");
    button.hidden = false;
    button.textContent = "Dùng mã " + code;
    button.onclick = () => {
      byId("code").value = code;
      changed();
    };
  } catch { /* The code can also be entered manually. */ }
}

function changed() {
  byId("submit").textContent = editLabel();
  clearErrors();
  if (draft.kind === "create" || draft.kind === "details") {
    byId("suggest").hidden = true;
    example();
  }
  if (draft.kind === "expense") {
    preview();
    if (byId("amount").value && !amountValue()) byId("amount-error").textContent = messages.invalid_amount;
  }
}

form.oninput = changed;
byId("create").onclick = async () => {
  byId("create").disabled = true;
  try {
    openEditor("create", await request(eventsPath + "/new-defaults"));
  } catch (error) { pageError(error); }
  finally { byId("create").disabled = false; }
};
byId("edit-details").onclick = () => openEditor("details", accepted);
byId("add-member").onclick = () => openEditor("member");
byId("add-expense").onclick = () => openEditor("expense");
byId("cancel").onclick = () => dialog.close();
byId("delete").onclick = confirmRemoval;
dialog.oncancel = event => { if (busy) event.preventDefault(); };
for (const id of ["all", "none"]) {
  byId(id).onclick = () => {
    for (const box of byId("participants").querySelectorAll("input")) box.checked = id === "all";
    changed();
  };
}
byId("logout").onclick = async () => {
  try {
    await request("/api/host/sign-out", {});
    location.replace("/sign-in");
  } catch (error) { pageError(error); }
};
byId("open-preview").onclick = openSharingDialog;
byId("share-event").onclick = openSharingDialog;
byId("sharing-switch").onclick = () => {
  const from = accepted.shareStatus;
  changeSharing(from, from === "on" ? "off" : "on");
};
sharingDialog.oncancel = event => { if (savingSharing) event.preventDefault(); };
byId("sharing-qr-setup").onclick = () => {
  sharingDialog.close();
  byId("receiving-open").click();
};
byId("copy-link").onclick = async () => {
  try {
    await navigator.clipboard.writeText(byId("share-url").value);
    byId("sharing-note").textContent = "Đã sao chép liên kết.";
  } catch {
    byId("share-url").select();
    byId("sharing-note").textContent = "Chọn và sao chép liên kết ở trên.";
  }
};
for (const [id, name] of Object.entries({
  "events-link": "grid", logout: "logout", "share-event": "share", "edit-details": "edit", "open-preview": "eye",
  "add-member": "plus", "add-expense": "plus", "copy-link": "copy"
})) {
  byId(id).prepend(icon(name));
}
window.addEventListener("pageshow", event => { if (event.persisted) location.reload(); });
const lifecycleDialog = byId("lifecycle-dialog");
let lifecycleSnapshot;

function showLifecycle(snapshot) {
  lifecycleSnapshot = snapshot;
  const complete = !!snapshot.completedAt;
  byId("lifecycle-title").textContent = complete ? "Mở lại sự kiện" : "Hoàn tất sự kiện";
  const members = snapshot.view.members;
  const sum = key => members.reduce((total, member) => total + (member[key] ?? 0), 0);
  byId("lifecycle-summary").replaceChildren(
    moneyLine("Còn phải thu", sum("dueVnd")),
    moneyLine("Cần hoàn lại", sum("refundDueVnd")),
    element("p", "Đang kiểm tra · " + members.filter(member => member.status === "review").length),
    element("p", complete ? "Có thể tiếp tục chỉnh sửa và nhận thanh toán."
      : "Các khoản chưa thanh toán sẽ được giữ lại. Sự kiện sẽ ngừng nhận thanh toán cho đến khi bạn mở lại.")
  );
}

byId("event-lifecycle").onclick = () => {
  showLifecycle(accepted);
  byId("lifecycle-error").textContent = "";
  lifecycleDialog.showModal();
};
byId("lifecycle-cancel").onclick = () => lifecycleDialog.close();
byId("lifecycle-confirm").onclick = async event => {
  const button = event.currentTarget;
  button.disabled = true;
  try {
    const result = await request(eventPath + (lifecycleSnapshot.completedAt ? "/reopen" : "/complete"),
      { revision: lifecycleSnapshot.revision });
    showEvent(result.conflict ?? result);
    if (result.conflict) {
      showLifecycle(result.conflict);
      byId("lifecycle-error").textContent = "Số dư đã thay đổi. Vui lòng kiểm tra lại.";
    } else lifecycleDialog.close();
  } catch (error) {
    byId("lifecycle-error").textContent = error.message;
  } finally {
    button.disabled = false;
  }
};

let refreshing = false;
let lastList;
async function refreshSaved() {
  if (refreshing || document.hidden || busy) return;
  refreshing = true;
  const before = accepted;
  try {
    if (friendPreviewDialog.open && previewEventPath)
      await refreshFriendPreview(previewStream ? new URL(previewStream.url).pathname.replace(/\/updates$/, "") : previewEventPath);

    if (before) {
      const latest = await request(eventPath);
      if (!document.hidden && !busy && accepted === before &&
          (latest.revision !== before.revision || latest.shareStatus !== before.shareStatus)) {
        showEvent(latest);
        if (dialog.open) {
          const warning = byId("conflict");
          warning.textContent = "Số dư đã thay đổi. Vui lòng kiểm tra lại.";
          warning.hidden = false;
        }
      }
    } else if (location.pathname === "/") {
      const rows = await request(eventsPath);
      const serialized = JSON.stringify(rows);
      if (!document.hidden && lastList !== serialized) {
        lastList = serialized;
        showList(rows);
      }
    }
  } catch {
    // The next visible check can recover from a temporary connection failure.
  } finally {
    refreshing = false;
  }
}
let savedTimer;
function pollSaved() {
  clearInterval(savedTimer);
  if (!document.hidden) savedTimer = setInterval(refreshSaved, 5000);
}
document.addEventListener("visibilitychange", () => { pollSaved(); refreshSaved(); });
window.addEventListener("focus", refreshSaved);
window.addEventListener("online", refreshSaved);
window.addEventListener("pageshow", event => { if (event.persisted) refreshSaved(); });
loadPage().then(pollSaved).catch(pageError);
