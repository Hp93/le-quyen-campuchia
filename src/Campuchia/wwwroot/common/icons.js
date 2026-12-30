const paths = {
  grid: "M3 4h18v16H3zM3 9h18M3 14h18M10 9v11",
  users: "M3 20v-2a5 5 0 0 1 5-5h3a5 5 0 0 1 5 5v2M13 7a3.5 3.5 0 1 1-7 0 3.5 3.5 0 0 1 7 0M16 4a3.5 3.5 0 0 1 0 7m2 3q4 1 4 6",
  crown: "M3 6l5 5 4-7 4 7 5-5-2 11H5zM6 20h12",
  calendar: "M5 5h14q2 0 2 2v12q0 2-2 2H5q-2 0-2-2V7q0-2 2-2M3 10h18M8 3v4m8-4v4M8 14h1m3 0h1m3 0h1m-9 3h1m3 0h1",
  share: "M9 10.5l7-4M9 13.5l7 4M9 12a3 3 0 1 1-6 0 3 3 0 0 1 6 0M21 5a3 3 0 1 1-6 0 3 3 0 0 1 6 0M21 19a3 3 0 1 1-6 0 3 3 0 0 1 6 0",
  edit: "M15 5l4 4M4 16 17 3q1.5-1.5 3 0l1 1q1.5 1.5 0 3L8 20l-5 1z",
  wallet: "M20 9V7H5a2 2 0 0 1 0-4h13v4M3 5v13q0 2 2 2h15v-4m1-5h-5a2.5 2.5 0 0 0 0 5h5zM16.5 13.5h.1",
  done: "M21 12a9 9 0 1 1-18 0 9 9 0 1 1 18 0m-13 0 3 3 5-6",
  clock: "M21 12a9 9 0 1 1-18 0 9 9 0 1 1 18 0M12 7v5l3 2",
  refund: "m9 5-6 6 6 6m-6-6h11q7 0 7 8",
  plus: "M5 12h14M12 5v14",
  down: "m6 9 6 6 6-6",
  right: "m9 6 6 6-6 6",
  back: "M20 12H4m7-7-7 7 7 7",
  food: "M4 3v5a3.5 3.5 0 0 0 7 0V3M7.5 3v18M19 21V3q-5 2-5 11h5",
  mic: "M20 8a5 5 0 1 1-10 0 5 5 0 1 1 10 0M10 9 3 19l2 2 10-8M5 21q4 3 7-1t8-1M12 4l7 7",
  ice: "M5 10a7 7 0 0 1 14 0a2 2 0 0 1 0 4H5a2 2 0 0 1 0-4ZM6 10h12M7 14l5 8 5-8M9 7l1-1",
  taxi: "M3 17v-5l3-7h12l3 7v5H3zm0-6h18M6 17v3m12-3v3M6 14h1m10 0h1",
  qr: "M3 3h7v7H3zM14 3h7v7h-7zM3 14h7v7H3zM14 14h3v3h-3zM18 14h3v3m-7 4h3m4-3v3h-2",
  close: "M6 6l12 12M18 6 6 18",
  save: "M12 3v12m-5-5 5 5 5-5M4 16v5h16v-5",
  history: "M3 4v6h6M3 10a9 9 0 1 1 1 7m8-10v5l4 2",
  copy: "M9 9h12v12H9zM5 15H3V3h12v2",
  eye: "M2 12Q12-4 22 12 12 28 2 12Zm13 0a3 3 0 1 1-6 0 3 3 0 1 1 6 0",
  logout: "M10 4H4v16h6m-1-8h12m-5-5 5 5-5 5",
};

const svgNamespace = "http://www.w3.org/2000/svg";

export function icon(name) {
  const svg = document.createElementNS(svgNamespace, "svg");
  svg.classList.add("ic");
  svg.setAttribute("viewBox", "0 0 24 24");
  svg.setAttribute("aria-hidden", "true");
  const path = document.createElementNS(svgNamespace, "path");
  path.setAttribute("d", paths[name]);
  svg.append(path);
  return svg;
}
