import { icon } from "./icons.js";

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

const expenseTypes = [
  [/karaoke|hát/iu, "mic"],
  [/kem/iu, "ice"],
  [/taxi|vé xe|grab/iu, "taxi"],
  [/ăn|bún|cơm|phở|cà phê/iu, "food"]
];

export function renderExpenses(container, expenses, editExpense) {
  const rows = expenses.map(expense => {
    const type = expenseTypes.find(([pattern]) => pattern.test(expense.label))?.[1] ?? "wallet";
    const row = element(editExpense ? "button" : "div", undefined, "expense");
    if (editExpense) row.type = "button";
    row.dataset.id = expense.id;
    if (editExpense) row.setAttribute("aria-label", "Sửa khoản chi " + expense.label);
    const tile = element("span", undefined, "icon-tile " + type);
    tile.append(icon(type));
    const label = element("span", expense.label, "expense-label wrap");
    label.append(element("small", expense.participantIds.length + " người"));
    row.append(tile, label, element("span", money(expense.amount), "amount"));
    if (editExpense) {
      row.append(icon("right"));
      row.onclick = () => editExpense(expense);
    }
    return row;
  });
  container.replaceChildren(...(rows.length ? rows : [element("p", "Chưa có khoản chi.", "empty")]));
}
