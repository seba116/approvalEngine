// Fixed 24px line icons. Labels on the controls supply accessible names.
const studioPaths = {
  brand: 'M8 5a4 4 0 1 0 8 0 4 4 0 1 0-8 0M12 9v2M5 15v-2q0-2 2-2h10q2 0 2 2v1M1.5 18.5a3.5 3.5 0 1 0 7 0 3.5 3.5 0 1 0-7 0M15.5 18.5a3.5 3.5 0 1 0 7 0 3.5 3.5 0 1 0-7 0M17.5 18.5l1 1 2-2',
  layers: 'M2 7l10-5 10 5-10 5zM2 12l10 5 10-5M2 17l10 5 10-5',
  list: 'M3 5h4v4H3zM3 15h4v4H3zM11 7h10M11 17h10',
  policy: 'M5 2h10l4 4v14q0 2-2 2H5q-2 0-2-2V4q0-2 2-2ZM14 2v5h5M7 11h7M7 15h3M12 17l2 2 6-7',
  play: 'M6 4q0-2 2-1l13 8q1.5 1 0 2L8 21q-2 1-2-1Z',
  flask: 'M8 2h8M9 2v7L3 19q-1 3 2 3h14q3 0 2-3L15 9V2M7 14h10',
  repeat:'M3 11a9 9 0 0 1 16-5l2 2M21 3v5h-5M21 13a9 9 0 0 1-16 5l-2-2M3 21v-5h5',
  chart:'M4 20v-6m7 6V4m7 16V9',
  people:'M5 7a4 4 0 1 0 8 0 4 4 0 1 0-8 0M2 21v-2a5 5 0 0 1 5-5h4a5 5 0 0 1 5 5v2M17 3a4 4 0 0 1 0 8M18 14a5 5 0 0 1 4 5v2',
  workflow:'M9 5a3 3 0 1 0 6 0 3 3 0 1 0-6 0M5 16v-3q0-2 2-2h10q2 0 2 2v3M12 8v3M2 19a3 3 0 1 0 6 0 3 3 0 1 0-6 0M16 19a3 3 0 1 0 6 0 3 3 0 1 0-6 0',
  decision:'M12 1l4 4-4 4-4-4zM5 15l4 4-4 4-4-4zM19 15l4 4-4 4-4-4zM5 15v-2q0-2 2-2h10q2 0 2 2v2M12 9v2',
  approve:'M4 7a4 4 0 1 0 8 0 4 4 0 1 0-8 0M2 21v-2a5 5 0 0 1 5-5h2q2 0 3 1M13 18l3 3 6-7',
  edit:'M3 17l14-14q1-1 2 0l2 2q1 1 0 2L7 21l-5 1zM14 6l4 4M3 17l4 4M13 21h8',
  search:'M3 10a7 7 0 1 0 14 0 7 7 0 1 0-14 0M15 15l6 6',
  plus:'M4 12h16M12 4v16', down:'M5 9l7 7 7-7', arrow:'M4 12h16M13 5l7 7-7 7',
  copy:'M14 8V5q0-2-2-2H5Q3 3 3 5v7q0 2 2 2h3M10 9h9q2 0 2 2v8q0 2-2 2h-8q-2 0-2-2v-8q0-2 2-2Z',
  lock:'M7 10V7a5 5 0 0 1 10 0v3M6 10h12q2 0 2 2v8q0 2-2 2H6q-2 0-2-2v-8q0-2 2-2Z',
  save:'M4 3h13l4 4v13q0 1-1 1H4q-1 0-1-1V4q0-1 1-1ZM7 3v6h10V3M7 21v-8h10v8',
  trash:'M3 6h18M9 6V3h6v3M5 6l1 14h12l1-14M10 10v6m4-6v6',
  close:'M6 6l12 12M6 18L18 6',
  undo:'M9 4L3 10l6 6M3 10h11a6 6 0 0 1 0 12h-2',
  restore:'M21 10h-7V3M14 10l7-7M3 14h7v7M10 14l-7 7',
  expand:'M14 3h7v7M21 3l-7 7M10 21H3v-7M3 21l7-7',
  check:'M3 12l6 6L21 5', more:'M5 12h.1M12 12h.1M19 12h.1',
  mode:'M3 12a9 9 0 1 0 18 0 9 9 0 1 0-18 0'
};

function studioIcon(name, size = 20) {
  const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  const path = document.createElementNS(svg.namespaceURI, 'path');
  svg.setAttribute('viewBox','0 0 24 24');
  svg.setAttribute('width',size);
  svg.setAttribute('height',size);
  svg.setAttribute('aria-hidden','true');
  svg.setAttribute('class','studio-icon');
  path.setAttribute('fill','none');
  path.setAttribute('stroke','currentColor');
  path.setAttribute('stroke-width',name === 'more' ? 3.5 : 1.8);
  path.setAttribute('stroke-linecap','round');
  path.setAttribute('stroke-linejoin','round');
  path.setAttribute('d',studioPaths[name]);
  svg.append(path);
  return svg;
}
