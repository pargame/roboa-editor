// 읽은 구조와 형상을 화면이 쓰는 모양으로 바꾼다. 화면이 멈추지 않게 모두 일꾼(reader.js, engine.js)에서 돈다.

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
const GENERIC = /^(solid|compound|shell|compsolid|face|open cascade.*|=>\[.*\])?[\s_\-.\d]*$/i;

/**
 * 조립 구조(tree)와 부품 목록(parts), 고를 수 있는 구성(options). tree의 마디는 { name, parts: [부품 번호], children }이고
 * parts는 아래 마디의 것까지 모두 담는다. children이 없는 마디가 부품 하나이고, 이름 없는 덩어리 여럿으로 된 부품은
 * parts도 여럿이다. parts의 항목은 placeOf(i)가 준 자리에 물려받은 속성 { isCase, move, when }과 부품의 순번(leaf)을 더한 것이다.
 */
export function buildModel(root, names, placeOf) {
  const parts = [];
  let options = [], leaves = 0;

  function leaf(name, meshes, traits) {
    const first = parts.length;
    parts.push(...meshes.map((mesh) => ({ ...placeOf(mesh), ...traits, leaf: leaves })));
    leaves++;
    return { name: name || '부품', parts: meshes.map((_, i) => first + i), children: [] };
  }

  function visit(node, owner, above, depth) {
    const name = GENERIC.test(node.name) ? owner : node.name;
    const traits = inherit(above, node.traits);
    if (node.traits?.options) options = readOptions(node.traits.options) ?? options;
    const unnamed = node.meshes.filter((m) => GENERIC.test(names[m]));
    // 조립품에 든 부품은 덩어리가 여럿이어도 부품 하나다. 파일 전체가 제품 하나면 덩어리마다 나눈다.
    if (depth > 1 && node.children.length === 0 && unnamed.length > 0 && unnamed.length === node.meshes.length) return leaf(name, unnamed, traits);
    const children = [
      ...node.meshes.map((m) => {
        const number = unnamed.indexOf(m) + 1;
        return leaf(number === 0 ? names[m] : unnamed.length > 1 ? `${name || '부품'} ${number}` : name, [m], traits);
      }),
      ...node.children.map((child) => visit(child, name, traits, depth + 1)).filter(Boolean),
    ];
    if (children.length === 0) return null;
    // 하나만 든 마디는 접는다. 이름은 부품 것을 쓴다.
    if (children.length === 1) return children[0];
    return { name: name || '조립품', parts: children.flatMap((c) => c.parts), children };
  }

  const tree = visit(root, '', { isCase: false, move: null, when: [] }, 0);
  return tree && { tree, parts, options };
}

function inherit(above, traits = {}) {
  const move = traits.explode?.trim().split(/\s+/).map(Number);
  return {
    isCase: above.isCase || traits.case === 'true',
    move: move?.length === 3 && move.every(Number.isFinite) ? move : above.move,
    when: [...above.when, ...(traits.option ?? '').split(';').map((s) => s.split('=').map((v) => v.trim())).filter((s) => s.length === 2)],
  };
}

function readOptions(text) {
  try {
    const list = JSON.parse(text);
    return Array.isArray(list) ? list.filter((o) => o?.key && Array.isArray(o.choices)) : null;
  } catch {
    return null;
  }
}

/** 엔진이 돌려준 형상 여러 조각을 하나로 이은 것. color는 면마다 입힌 색이고, 입히지 않은 자리는 NaN으로 둔다. */
export function geometry(meshes) {
  const vertices = meshes.reduce((n, m) => n + m.attributes.position.array.length, 0);
  const position = new Float32Array(vertices), color = new Float32Array(vertices).fill(NaN);
  const normal = meshes.every((m) => m.attributes.normal) ? new Float32Array(vertices) : null;
  const index = new Uint32Array(meshes.reduce((n, m) => n + m.index.array.length, 0));
  const faces = [];
  let at = 0, side = 0;
  for (const mesh of meshes) {
    position.set(mesh.attributes.position.array, at);
    normal?.set(mesh.attributes.normal.array, at);
    mesh.index.array.forEach((v, i) => { index[side + i] = v + at / 3; });
    for (const { first, last, color: paint } of mesh.brep_faces) {
      faces.push({ first: first + side / 3, last: last + side / 3 });
      if (paint) for (let i = first * 3; i < (last + 1) * 3; i++) color.set(paint, index[side + i] * 3);
    }
    at += mesh.attributes.position.array.length;
    side += mesh.index.array.length;
  }
  return { position, normal, index, color, base: meshes.find((m) => m.color)?.color ?? null, edges: edges(faces, index, position, normal) };
}

const DEFAULT_COLOR = [0.48, 0.52, 0.58];

/** 색을 입히지 않은 자리를 부품의 색으로 채운 색. */
export function paint(color, base) {
  return color.map((v, i) => (Number.isNaN(v) ? (base ?? DEFAULT_COLOR)[i % 3] : v));
}

/** 자리(matrix, 열 우선 4×4)로 옮긴 점들의 테두리 상자. */
export function boxOf(points, m) {
  const box = [Infinity, Infinity, Infinity, -Infinity, -Infinity, -Infinity];
  for (let i = 0; i < points.length; i += 3) {
    const x = points[i], y = points[i + 1], z = points[i + 2];
    for (let k = 0; k < 3; k++) {
      const v = m[k] * x + m[k + 4] * y + m[k + 8] * z + m[k + 12];
      if (v < box[k]) box[k] = v;
      if (v > box[k + 3]) box[k + 3] = v;
    }
  }
  return box;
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
