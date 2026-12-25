const formatter = new Intl.NumberFormat("vi-VN");
export const money = value => formatter.format(value) + " ₫";
export const byId = id => document.getElementById(id);

export function element(tag, text, className) {
  const node = document.createElement(tag);
  if (text !== undefined) node.textContent = text;
  if (className) node.className = className;
  return node;
}

export function moneyLine(label, value) {
  const line = element("div", undefined, "line");
  line.append(element("span", label, "wrap"), element("b", money(value), "amount"));
  return line;
}

export function renderBill({ bill, result }, editExpense, editMember) {
  const expanded = new Set(Array.from(byId("shares").querySelectorAll("details[open]"), d => d.dataset.id));
  const names = new Map(bill.members.map(m => [m.id, m.name]));
  const splits = new Map(result.splits.map(s => [s.expenseId, s]));
  const costs = new Map(result.members.map(m => [m.id, m]));
  byId("member-count").textContent = bill.members.length;
  byId("expense-count").textContent = bill.expenses.length;
  byId("add-member").textContent = "Thêm người";
  byId("add-expense").disabled = false;
  byId("total").textContent = money(result.totalVnd);
  byId("collect").textContent = money(result.collectVnd);

  byId("roster").replaceChildren(...bill.members.map(m => {
    if (m.id === bill.hostId) return element("span", m.name + " (Bạn) · " + m.code, "person host-tag");
    const chip = element("button", m.name, "person");
    chip.append(element("span", " · " + m.code, "member-code"));
    chip.setAttribute("aria-label", "Sửa thành viên " + m.name + " · " + m.code);
    chip.onclick = () => editMember(m);
    return chip;
  }));

  byId("expenses").replaceChildren(...bill.expenses.map(e => {
    const row = element("button", undefined, "expense");
    row.type = "button";
    row.dataset.id = e.id;
    row.setAttribute("aria-label", "Sửa khoản chi " + e.label);
    const label = element("span", e.label, "wrap");
    label.append(element("small", e.participantIds.length + " người · Sửa khoản chi"));
    row.append(label, element("span", money(e.amount), "amount"));
    row.onclick = () => editExpense(e);
    return row;
  }));
  if (!bill.expenses.length) byId("expenses").append(element("p", "Chưa có khoản chi.", "empty"));

  byId("shares").replaceChildren(...bill.members.map(m => {
    const host = m.id === bill.hostId;
    const cost = costs.get(m.id);
    const details = element("details");
    details.dataset.id = m.id;
    const summary = element("summary");
    summary.append(element("span", m.name), element("b", money(cost.costVnd), "amount"));
    details.append(summary);
    function populate() {
      if (!details.open || details.children.length > 1) return;
      const box = element("div", undefined, "breakdown");
      for (const e of bill.expenses) {
        const split = splits.get(e.id);
        const joined = e.participantIds.includes(m.id);
        if (!joined && !(host && split.remainderVnd)) continue;
        const item = element("div", undefined, "detail");
        item.append(moneyLine(e.label, e.amount),
          element("small", "Cùng chia (" + e.participantIds.length + "): " + e.participantIds.map(id => names.get(id)).join(", "), "wrap"),
          moneyLine("Phần tham gia", joined ? split.eachVnd : 0));
        if (host && split.remainderVnd) item.append(moneyLine("Phần lẻ người tạo nhóm chịu", split.remainderVnd));
        box.append(item);
      }
      if (!box.children.length) box.append(element("small", "Chưa có khoản chi liên quan."));
      if (host) {
        const totals = element("div", undefined, "host-costs");
        totals.append(moneyLine("Phần tham gia", cost.participationVnd),
          moneyLine("Phần lẻ người tạo nhóm chịu", result.hostRemainderVnd));
        box.append(totals);
      }
      details.append(box);
    }
    details.ontoggle = populate;
    if (expanded.has(m.id)) {
      details.open = true;
      populate();
    }
    return details;
  }));
}
