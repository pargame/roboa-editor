// STEP 글을 요소 단위로 읽고, 엔진이 부품을 하나씩 따로 읽을 수 있게 나눈다.
// 엔진(occt-import-js)은 조립품을 통째로 주면 부품이 놓인 횟수만큼 같은 일을 되풀이하고 한 번에 하나만 한다.
// 그래서 형상을 표식으로 바꾼 뼈대로 자리·색·이름을 읽고, 형상은 저마다 작은 파일로 만들어 여러 일꾼이 나눠 읽는다.

const SOLIDS = ['MANIFOLD_SOLID_BREP', 'BREP_WITH_VOIDS', 'FACETED_BREP'];
const SURFACE = 'SHELL_BASED_SURFACE_MODEL';
const STYLES = ['STYLED_ITEM', 'OVER_RIDING_STYLED_ITEM'];
const [HASH, QUOTE, SEMICOLON, EQUALS, SLASH, STAR, OPEN] = [...'#\';=/*('].map((c) => c.charCodeAt(0));
const isDigit = (c) => c >= 48 && c <= 57;
const isWord = (c) => (c >= 65 && c <= 90) || c === 95 || isDigit(c) || (c >= 97 && c <= 122);

const decoder = new TextDecoder();
const encoder = new TextEncoder();

/** 파일의 요소들. 요소는 순번으로 가리키고, 내용은 원래 바이트에서 그때그때 읽는다. */
export function scan(bytes) {
  const ids = [], from = [], to = [], kinds = [], order = new Map(), byKind = new Map();
  const size = bytes.length;
  // 따옴표와 주석을 건너뛰며 다음 세미콜론을 찾는다.
  const statementEnd = (at) => {
    for (; at < size; at++) {
      const c = bytes[at];
      if (c === SEMICOLON) return at;
      if (c === QUOTE) at = bytes.indexOf(QUOTE, at + 1);
      else if (c === SLASH && bytes[at + 1] === STAR) {
        do at = bytes.indexOf(SLASH, at + 2); while (at > 0 && bytes[at - 1] !== STAR);
      }
      if (at < 0) return size;
    }
    return size;
  };
  let first = -1, last = 0;
  for (let at = 0; at < size;) {
    while (at < size && bytes[at] <= 32) at++;
    if (bytes[at] === SLASH && bytes[at + 1] === STAR) {
      do at = bytes.indexOf(SLASH, at + 2); while (at > 0 && bytes[at - 1] !== STAR);
      if (at < 0) break;
      at++;
      continue;
    }
    const start = at;
    const end = statementEnd(at);
    if (bytes[at] === HASH) {
      let id = 0;
      for (at++; isDigit(bytes[at]); at++) id = id * 10 + bytes[at] - 48;
      while (at < end && bytes[at] !== EQUALS) at++;
      at++;
      while (at < end && bytes[at] <= 32) at++;
      const word = at;
      while (at < end && isWord(bytes[at])) at++;
      let kind = '';
      for (let i = word; i < at; i++) kind += String.fromCharCode(bytes[i]);
      if (first < 0) first = start;
      last = end + 1;
      order.set(id, ids.length);
      if (byKind.has(kind)) byKind.get(kind).push(ids.length);
      else byKind.set(kind, [ids.length]);
      ids.push(id);
      from.push(start);
      to.push(end + 1);
      kinds.push(kind);
    }
    at = end + 1;
  }

  const refs = (n) => {
    const found = [];
    let at = from[n];
    while (bytes[at] !== EQUALS) at++;
    for (const end = to[n]; at < end; at++) {
      if (bytes[at] === QUOTE) at = bytes.indexOf(QUOTE, at + 1);
      else if (bytes[at] === HASH) {
        let id = 0;
        for (at++; isDigit(bytes[at]); at++) id = id * 10 + bytes[at] - 48;
        at--;
        const target = order.get(id);
        if (target !== undefined) found.push(target);
      }
    }
    return found;
  };
  return {
    bytes, ids, kinds, first, last, refs,
    count: ids.length,
    of: (...names) => names.flatMap((name) => byKind.get(name) ?? []),
    kindsLike: (pattern) => [...byKind.keys()].filter((kind) => pattern.test(kind)),
    /** 종류 뒤의 내용(괄호부터 세미콜론 앞까지). */
    body(n) {
      let at = from[n];
      while (bytes[at] !== OPEN) at++;
      return decoder.decode(bytes.subarray(at, to[n] - 1));
    },
    slice: (n) => bytes.subarray(from[n], to[n]),
  };
}

/**
 * 형상(units)과 뼈대로 나눈다. unit은 { item, shell }이고 shell은 면 모음(SURFACE)의 껍데기 하나일 때만 있다.
 * skeleton은 형상마다 표식(직각 삼각형) 하나를 둔 파일, piece(n)은 n번째 형상만 든 파일, weight는 읽는 데 드는 양이다.
 */
export function split(step) {
  const units = [];
  for (const item of step.of(...SOLIDS)) units.push({ item });
  for (const item of step.of(SURFACE)) for (const shell of step.refs(item)) units.push({ item, shell });
  const items = new Set(units.map((u) => u.item));

  const mark = new Int32Array(step.count).fill(-1);
  const reach = (starts, stamp, stop) => {
    const found = [], queue = [...starts];
    while (queue.length > 0) {
      const n = queue.pop();
      if (mark[n] === stamp || stop?.(n)) continue;
      mark[n] = stamp;
      found.push(n);
      queue.push(...step.refs(n));
    }
    // 조립품은 적힌 차례대로 읽힌다.
    return found.sort((a, b) => a - b);
  };

  // 형상에만 쓰이는 요소는 뼈대에서 뺀다. 면마다 입힌 색도 형상 쪽에서 읽는다.
  const shape = new Uint8Array(step.count);
  units.forEach((unit, i) => {
    unit.entities = reach([unit.shell ?? unit.item], i);
    for (const n of unit.entities) shape[n] = 1;
  });
  for (const item of items) shape[item] = 0;
  const styles = new Map();
  const dropped = new Set();
  for (const n of step.of(...STYLES)) {
    const target = step.refs(n).at(step.kinds[n] === 'STYLED_ITEM' ? -1 : -2);
    if (target === undefined) continue;
    if (styles.has(target)) styles.get(target).push(n);
    else styles.set(target, [n]);
    if (shape[target]) dropped.add(n);
  }
  const contexts = new Map();
  for (const n of step.of(...step.kindsLike(/SHAPE_REPRESENTATION$/))) {
    const inside = step.refs(n);
    for (const item of inside) if (items.has(item) && !contexts.has(item)) contexts.set(item, inside.at(-1));
  }

  const top = step.ids.reduce((a, b) => Math.max(a, b), 0) + 1;
  const head = step.bytes.subarray(0, step.first), tail = step.bytes.subarray(step.last);

  function skeleton() {
    const gone = (n) => dropped.has(n) || (shape[n] === 1 && /FACE|SHELL|BREP/.test(step.kinds[n]));
    const holders = new Map();
    for (const n of step.of('MECHANICAL_DESIGN_GEOMETRIC_PRESENTATION_REPRESENTATION', 'DRAUGHTING_MODEL', 'PRESENTATION_LAYER_ASSIGNMENT', ...step.kindsLike(/SHAPE_REPRESENTATION$/)))
      if (step.refs(n).some(gone)) holders.set(n, prune(step, n, gone));

    const starts = [];
    for (let n = 0; n < step.count; n++) if (!shape[n] && !items.has(n) && !dropped.has(n)) starts.push(n);
    const text = [];
    let id = top;
    const shells = new Map();
    units.forEach((unit, i) => {
      text.push(marker(id, i));
      if (shells.has(unit.item)) shells.get(unit.item).push(id);
      else shells.set(unit.item, [id]);
      id += MARKER_SIZE;
    });
    for (const [item, list] of shells) text.push(`#${step.ids[item]}=${SURFACE}(${firstText(step.body(item))},(${list.map((s) => `#${s}`)}));`);
    text.push(...holders.values());
    const kept = reach(starts.filter((n) => !holders.has(n)), units.length, (n) => items.has(n) || holders.has(n) || dropped.has(n));
    return join([head, ...kept.map(step.slice), encoder.encode(text.join('\n')), tail]);
  }

  function piece(i) {
    const { item, shell, entities } = units[i];
    const stamp = units.length + 1 + i;
    const worn = [...(shell === undefined ? [] : styles.get(item) ?? []), ...entities.flatMap((n) => styles.get(n) ?? [])];
    const context = contexts.get(item);
    const all = reach([...entities, ...worn, ...(context === undefined ? [] : [context])], stamp, (n) => n === item && shell !== undefined);
    const alone = shell === undefined ? '' : `#${step.ids[item]}=${SURFACE}('',(#${step.ids[shell]}));`;
    const text = alone + wrapper(top, step.ids[item], context === undefined ? null : step.ids[context], worn.map((n) => step.ids[n]));
    return join([head, ...all.map(step.slice), encoder.encode(text), tail]);
  }

  /** 형상의 꼭짓점들. 다 읽기 전에 크기를 어림하는 데 쓴다. */
  function outline(i) {
    const corners = units[i].entities.filter((n) => step.kinds[n] === 'VERTEX_POINT').map((n) => step.refs(n)[0]);
    return corners.flatMap((n) => step.body(n).replace(/'[^']*'/g, '').match(/-?\d+\.?\d*(?:E[-+]?\d+)?/gi)?.slice(0, 3).map(Number) ?? []);
  }

  return { units, skeleton, piece, outline, inShape: (n) => shape[n] === 1, weight: (i) => units[i].entities.length };
}

const firstText = (body) => /^\(\s*('(?:[^']|'')*')/.exec(body)?.[1] ?? "''";

/** 목록에서 빠진 요소를 가리키는 번호를 지운 요소. */
function prune(step, n, gone) {
  const lost = new Set(step.refs(n).filter(gone).map((r) => String(step.ids[r])));
  const body = step.body(n).replace(/\((\s*#\d+\s*(?:,\s*#\d+\s*)*)\)/g, (_, list) => {
    return `(${list.split(',').map((r) => r.trim()).filter((r) => !lost.has(r.slice(1))).join(',')})`;
  });
  return `#${step.ids[n]}=${step.kinds[n]}${body};`;
}

function join(chunks) {
  const all = new Uint8Array(chunks.reduce((sum, c) => sum + c.length + 1, 0));
  let at = 0;
  for (const chunk of chunks) {
    all.set(chunk, at);
    at += chunk.length;
    all[at++] = 10;
  }
  return all;
}

// 표식: 직각을 낀 두 변의 길이가 LEG와 LEG×2 + 순번인 삼각형. 엔진이 옮겨 놓은 자리에서 순번과 위치를 되읽는다.
const LEG = 100;
const MARKER_SIZE = 40;

function marker(id, number) {
  const corners = [[0, 0], [LEG, 0], [0, LEG * 2 + number]];
  const lines = [];
  let next = id + 1;
  const add = (text) => {
    lines.push(`#${next}=${text};`);
    return `#${next++}`;
  };
  const points = corners.map(([x, y]) => add(`CARTESIAN_POINT('',(${x}.,${y}.,0.))`));
  const vertices = points.map((p) => add(`VERTEX_POINT('',${p})`));
  const sides = corners.map(([x, y], i) => {
    const [u, v] = corners[(i + 1) % 3], length = Math.hypot(u - x, v - y);
    const direction = add(`DIRECTION('',(${((u - x) / length).toFixed(15)},${((v - y) / length).toFixed(15)},0.))`);
    const line = add(`LINE('',${points[i]},${add(`VECTOR('',${direction},1.)`)})`);
    return add(`ORIENTED_EDGE('',*,*,${add(`EDGE_CURVE('',${vertices[i]},${vertices[(i + 1) % 3]},${line},.T.)`)},.T.)`);
  });
  const bound = add(`FACE_OUTER_BOUND('',${add(`EDGE_LOOP('',(${sides}))`)},.T.)`);
  const axes = [add("DIRECTION('',(0.,0.,1.))"), add("DIRECTION('',(1.,0.,0.))")];
  const plane = add(`PLANE('',${add(`AXIS2_PLACEMENT_3D('',${points[0]},${axes})`)})`);
  lines.push(`#${id}=OPEN_SHELL('',(${add(`ADVANCED_FACE('',(${bound}),${plane},.T.)`)}));`);
  return lines.join('');
}

/** 뼈대에서 읽은 형상이 표식이면 { unit, matrix, scale }. matrix는 열 우선 4×4이고 scale은 파일의 길이 단위(mm)다. */
export function readMarker(mesh, count) {
  const p = mesh.attributes.position.array, normal = mesh.attributes.normal?.array;
  if (mesh.index.array.length !== 3 || p.length !== 9 || !normal) return null;
  const at = (i) => [p[i * 3], p[i * 3 + 1], p[i * 3 + 2]];
  const minus = (a, b) => a.map((v, i) => v - b[i]);
  for (let o = 0; o < 3; o++) {
    let x = minus(at((o + 1) % 3), at(o)), y = minus(at((o + 2) % 3), at(o));
    if (Math.hypot(...x) > Math.hypot(...y)) [x, y] = [y, x];
    const a = Math.hypot(...x), b = Math.hypot(...y);
    if (Math.abs(x[0] * y[0] + x[1] * y[1] + x[2] * y[2]) > a * b * 1e-6) continue;
    const number = (b / a - 2) * LEG, unit = Math.round(number);
    if (Math.abs(number - unit) > 0.01 || unit < 0 || unit >= count) return null;
    return {
      unit, scale: a / LEG,
      matrix: [...x.map((v) => v / a), 0, ...y.map((v) => v / b), 0, normal[0], normal[1], normal[2], 0, ...at(o), 1],
    };
  }
  return null;
}

/** 형상 하나를 제품 하나로 싼다. 단위는 원래 파일의 것(context)을 쓴다. */
function wrapper(id, item, context, worn) {
  const n = (k) => `#${id + k}`;
  return `${n(0)}=APPLICATION_CONTEXT('');${n(1)}=PRODUCT_CONTEXT('',${n(0)},'mechanical');${n(2)}=PRODUCT('','','',(${n(1)}));`
    + `${n(3)}=PRODUCT_DEFINITION_FORMATION('','',${n(2)});${n(4)}=PRODUCT_DEFINITION_CONTEXT('',${n(0)},'design');`
    + `${n(5)}=PRODUCT_DEFINITION('','',${n(3)},${n(4)});${n(6)}=PRODUCT_DEFINITION_SHAPE('','',${n(5)});`
    + `${n(7)}=SHAPE_REPRESENTATION('',(#${item}),${context === null ? '$' : `#${context}`});${n(8)}=SHAPE_DEFINITION_REPRESENTATION(${n(6)},${n(7)});`
    + (worn.length > 0 ? `${n(9)}=MECHANICAL_DESIGN_GEOMETRIC_PRESENTATION_REPRESENTATION('',(${worn.map((w) => `#${w}`)}),${context === null ? '$' : `#${context}`});` : '');
}
