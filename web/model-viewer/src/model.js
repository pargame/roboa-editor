// STEP을 읽은 결과(occt-import-js)를 화면이 쓰는 모양으로 바꾼다. 화면이 멈추지 않게 worker.js에서 돈다.

/** 부품 이름이 EUC-KR(CP949)로 적힌 파일은 UTF-8로 바꾼다. 엔진은 UTF-8로만 읽는다. */
export function toUtf8(bytes) {
  if (!bytes.some((b) => b >= 0x80)) return bytes;
  try {
    new TextDecoder('utf-8', { fatal: true }).decode(bytes);
    return bytes;
  } catch {
    return new TextEncoder().encode(new TextDecoder('euc-kr').decode(bytes));
  }
}

// CAD가 이름 없는 형상에 붙이는 이름. 이런 부품은 위 조립품의 이름으로 부른다.
const GENERIC = /^(solid|compound|shell|compsolid|face|open cascade.*)?[\s_\-.\d]*$/i;

/**
 * 조립 구조(tree)와 부품 목록(parts). tree의 마디는 { name, parts: [부품 번호], children, box }이고
 * parts는 아래 마디의 것까지 모두 담는다. 부품 하나가 마디 하나(children 없음)다.
 */
export function buildModel(result, root = result.root) {
  const parts = [];

  function leaf(mesh, owner, number) {
    const name = GENERIC.test(mesh.name) ? [owner || '부품', number].filter(Boolean).join(' ') : mesh.name;
    const part = { name, ...geometry(mesh) };
    parts.push(part);
    return { name, parts: [parts.length - 1], children: [], box: part.box };
  }

  function visit(node, owner) {
    const name = GENERIC.test(node.name) ? owner : node.name;
    const meshes = node.meshes.map((i) => result.meshes[i]).filter((m) => m.index.array.length > 0);
    const unnamed = meshes.filter((m) => GENERIC.test(m.name)).length;
    let count = 0;
    const children = [
      ...meshes.map((m) => leaf(m, name, GENERIC.test(m.name) && unnamed > 1 ? ++count : 0)),
      ...node.children.map((child) => visit(child, name)).filter(Boolean),
    ];
    if (children.length === 0) return null;
    // 하나만 든 마디는 접는다. 이름은 부품 것을 쓴다.
    if (children.length === 1) return children[0];
    return { name: name || '조립품', parts: children.flatMap((c) => c.parts), children, box: union(children.map((c) => c.box)) };
  }

  const tree = visit(root, '');
  return tree && { tree, parts };
}

function geometry(mesh) {
  const position = Float32Array.from(mesh.attributes.position.array);
  const normal = mesh.attributes.normal ? Float32Array.from(mesh.attributes.normal.array) : null;
  const index = Uint32Array.from(mesh.index.array);
  const box = [Infinity, Infinity, Infinity, -Infinity, -Infinity, -Infinity];
  for (let i = 0; i < position.length; i++) {
    const axis = i % 3;
    if (position[i] < box[axis]) box[axis] = position[i];
    if (position[i] > box[axis + 3]) box[axis + 3] = position[i];
  }
  return { position, normal, index, box, color: colors(mesh, index, position.length), edges: edges(mesh.brep_faces, index, position, normal) };
}

const DEFAULT_COLOR = [0.48, 0.52, 0.58];

function colors(mesh, index, length) {
  const base = mesh.color ?? DEFAULT_COLOR;
  const color = new Float32Array(length);
  for (let i = 0; i < length; i++) color[i] = base[i % 3];
  for (const face of mesh.brep_faces) {
    if (!face.color) continue;
    for (let i = face.first * 3; i < (face.last + 1) * 3; i++) color.set(face.color, index[i] * 3);
  }
  return color;
}

// 이보다 나란한 두 면은 매끈하게 이어진 것으로 본다(약 20도). 엔진의 법선은 삼각형의 평균이라 매끈한 자리도 조금 어긋난다.
const SMOOTH = 0.94;

/**
 * 면과 면이 꺾여 만나는 모서리 선. 면마다 삼각형을 따로 나눠 두었으므로, 한 면 안에서 한 번만 쓰인 변이 그 면의 테두리다.
 * 매끈하게 이어지는 자리(반쪽 원통 둘을 이은 자리 등)에는 긋지 않는다.
 */
export function edges(faces, index, position, normal) {
  const ids = new Map();
  const idOf = (v) => {
    const key = `${position[v * 3]},${position[v * 3 + 1]},${position[v * 3 + 2]}`;
    let id = ids.get(key);
    if (id === undefined) ids.set(key, id = ids.size);
    return id;
  };
  const parallel = (v, w) => normal !== null
    && normal[v * 3] * normal[w * 3] + normal[v * 3 + 1] * normal[w * 3 + 1] + normal[v * 3 + 2] * normal[w * 3 + 2] > SMOOTH;
  const vertices = position.length / 3;
  const found = new Map();
  for (const face of faces) {
    const sides = new Float64Array((face.last - face.first + 1) * 3);
    let n = 0;
    for (let t = face.first; t <= face.last; t++)
      for (let k = 0; k < 3; k++) {
        const a = index[t * 3 + k], b = index[t * 3 + (k + 1) % 3];
        sides[n++] = Math.min(a, b) * vertices + Math.max(a, b);
      }
    sides.sort();
    for (let i = 0; i < n; i++) {
      if (sides[i] === sides[i - 1] || sides[i] === sides[i + 1]) continue;
      const a = Math.floor(sides[i] / vertices), b = sides[i] % vertices;
      const p = idOf(a), q = idOf(b);
      if (p === q) continue;
      const key = Math.min(p, q) * vertices + Math.max(p, q);
      const seen = found.get(key);
      if (!seen) found.set(key, { a, b, p, smooth: false });
      else seen.smooth = parallel(seen.a, seen.p === p ? a : b) && parallel(seen.b, seen.p === p ? b : a);
    }
  }
  const lines = [];
  for (const { a, b, smooth } of found.values())
    if (!smooth) for (const v of [a, b]) lines.push(position[v * 3], position[v * 3 + 1], position[v * 3 + 2]);
  return Float32Array.from(lines);
}

export function union(boxes) {
  return boxes.reduce((all, box) => all.map((v, i) => (i < 3 ? Math.min(v, box[i]) : Math.max(v, box[i]))));
}

export const centerOf = (box) => [0, 1, 2].map((i) => (box[i] + box[i + 3]) / 2);
export const sizeOf = (box) => [0, 1, 2].map((i) => box[i + 3] - box[i]);

/**
 * 끝까지 분해했을 때 부품마다 옮겨 갈 거리. 조립품마다 가운데에서 바깥으로 밀어내므로, 큰 묶음이 먼저 벌어지고
 * 그 안의 부품도 저마다 벌어진다. 가운데가 겹치는 부품(축에 끼운 것 등)은 조립품의 긴 쪽을 따라 차례로 뺀다.
 */
export function explosion(tree, count) {
  const moves = Array.from({ length: count }, () => [0, 0, 0]);
  const visit = (node) => {
    if (node.children.length === 0) return;
    const center = centerOf(node.box), size = sizeOf(node.box);
    const reach = Math.hypot(...size), long = size.indexOf(Math.max(...size));
    const bySize = [...node.children].sort((a, b) => Math.hypot(...sizeOf(b.box)) - Math.hypot(...sizeOf(a.box)));
    let stacked = 0;
    for (const child of bySize) {
      const move = centerOf(child.box).map((v, i) => v - center[i]);
      if (Math.hypot(...move) < reach * 0.02) {
        const step = Math.ceil(stacked / 2) * (stacked % 2 ? 1 : -1);
        move[long] += step * reach * 0.5;
        stacked++;
      }
      for (const part of child.parts) move.forEach((v, i) => { moves[part][i] += v; });
      visit(child);
    }
  };
  visit(tree);
  return moves;
}
