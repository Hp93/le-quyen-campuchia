import { byId, element, moneyLine, renderBill } from "./breakdown.js";

const dialog = byId("editor");
const form = dialog.querySelector("form");
let accepted = null;
let draft = null;
let retryBill = null;
let busy = false;
let nextId = 0;
const messages = {
  name_required: "Nhập tên thành viên.",
  name_length: "Tên thành viên dài tối đa 48 ký tự.",
  duplicate_name: "Tên này đã có trong nhóm.",
  label_required: "Nhập tên khoản chi.",
  label_length: "Tên khoản chi dài tối đa 60 ký tự.",
  invalid_amount: "Nhập số tiền nguyên dương, tối đa 12 chữ số (ví dụ 120.000).",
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

function openEditor(kind, expense) {
  if (busy) return;
  clearErrors();
  retryBill = null;
  form.reset();
  draft = { kind, id: expense?.id ?? String(++nextId), existing: Boolean(expense) };
  const member = kind === "member";
  const title = member ? (accepted ? "Thêm người" : "Thêm chủ nhóm")
    : (expense ? "Sửa khoản chi" : "Thêm khoản chi");
  byId("dialog-title").textContent = title;
  byId("member-fields").hidden = !member;
  byId("expense-fields").hidden = member;
  byId("delete-prompt").hidden = true;
  byId("delete").hidden = !expense;
  draft.submitLabel = expense ? "Lưu thay đổi" : "Thêm";
  byId("submit").textContent = draft.submitLabel;
  if (!member) {
    byId("label").value = expense?.label ?? "";
    byId("amount").value = expense?.amountVnd ?? "";
    participantInputs(expense?.participantIds ?? accepted.bill.members.map(m => m.id));
  }
  dialog.showModal();
  byId(member ? "name" : "label").focus();
}

function candidate() {
  const bill = accepted?.bill ?? { hostId: draft.id, members: [], expenses: [] };
  if (draft.kind === "member") {
    const name = byId("name").value.trim().normalize("NFC");
    if (!name) return showError("name", "name_required");
    if (name.length > 48) return showError("name", "name_length");
    // Catch common duplicates immediately. The API checks all Unicode case pairs.
    const foldAscii = text => text.replace(/[a-z]/g, c => c.toUpperCase());
    const folded = foldAscii(name);
    if (bill.members.some(m => foldAscii(m.name) === folded))
      return showError("name", "duplicate_name");
    return { ...bill, members: [...bill.members, { id: draft.id, name }] };
  }
  if (draft.kind === "delete") return { ...bill, expenses: bill.expenses.filter(e => e.id !== draft.id) };
  const label = byId("label").value.trim();
  if (!label) return showError("label", "label_required");
  if (label.length > 60) return showError("label", "label_length");
  const amountVnd = amountValue();
  if (!amountVnd) return showError("amount", "invalid_amount");
  const participantIds = selectedIds();
  if (!participantIds.length) return showError("participants", "selection_required");
  const expense = { id: draft.id, label, amountVnd, participantIds };
  return { ...bill, expenses: draft.existing
    ? bill.expenses.map(e => e.id === draft.id ? expense : e) : [...bill.expenses, expense] };
}

function setBusy(value) {
  busy = value;
  for (const id of ["fields", "submit", "cancel", "delete"]) byId(id).disabled = busy;
}

form.onsubmit = async event => {
  event.preventDefault();
  if (busy) return;
  clearErrors();
  const bill = retryBill || candidate();
  if (!bill) return;
  setBusy(true);
  let response, result;
  try {
    response = await fetch("/api/bills/calculate", {
      method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(bill)
    });
    if (response.status >= 500) throw new Error("unavailable");
    result = await response.json();
  } catch {
    setBusy(false);
    retryBill = bill;
    byId("form-error").textContent = "Không thể kết nối để tính hóa đơn. Vui lòng thử lại.";
    byId("submit").textContent = "Thử lại";
    byId("submit").focus();
    return;
  }
  setBusy(false);
  retryBill = null;
  if (!response.ok) {
    byId("submit").textContent = draft.submitLabel;
    const error = result.errors?.[0] ?? {};
    const fields = { name: "name", label: "label", amountVnd: "amount", participantIds: "participants" };
    showError(fields[error.path?.split(".").pop()], error.code);
    return;
  }
  accepted = { bill, result };
  dialog.close();
  renderBill(accepted, expense => openEditor("expense", expense));
  const edited = Array.from(byId("expenses").children).find(row => row.dataset.id === draft.id);
  (edited || byId(draft.kind === "member" ? "add-member" : "add-expense")).focus();
};

function changed() {
  retryBill = null;
  byId("submit").textContent = draft.submitLabel;
  clearErrors();
  if (draft.kind === "expense") {
    preview();
    if (byId("amount").value && !amountValue()) byId("amount-error").textContent = messages.invalid_amount;
  }
}
form.oninput = changed;
byId("add-member").onclick = () => openEditor("member");
byId("add-expense").onclick = () => openEditor("expense");
byId("cancel").onclick = () => dialog.close();
dialog.oncancel = event => { if (busy) event.preventDefault(); };
for (const id of ["all", "none"]) {
  byId(id).onclick = () => {
    for (const box of byId("participants").querySelectorAll("input")) box.checked = id === "all";
    changed();
  };
}
byId("delete").onclick = () => {
  draft.kind = "delete";
  draft.submitLabel = "Xóa khoản chi";
  retryBill = null;
  clearErrors();
  byId("expense-fields").hidden = true;
  byId("delete").hidden = true;
  byId("dialog-title").textContent = "Xóa khoản chi?";
  byId("delete-prompt").hidden = false;
  const expense = accepted.bill.expenses.find(e => e.id === draft.id);
  byId("delete-prompt").textContent = "Xóa “" + expense.label + "” và tính lại phần chia của các thành viên?";
  byId("submit").textContent = draft.submitLabel;
  byId("cancel").focus();
};
