// STEP 글에서 조립 구조와 부품 이름을 직접 읽는다. 엔진(occt-import-js 0.0.23)은 두 단계 아래의 조립품을 한 덩어리로
// 뭉치고, Creo처럼 형상을 한 겹 싸서 내보낸 파일의 부품 이름을 "SOLID"로 돌려준다. 형상은 엔진 것을 그대로 쓴다.

const SOLIDS = ['MANIFOLD_SOLID_BREP', 'BREP_WITH_VOIDS', 'FACETED_BREP'];
const SHELLS = ['CLOSED_SHELL', 'OPEN_SHELL'];
// 속 빈 형상의 안쪽 껍데기처럼 방향만 덧붙여 다른 껍데기를 가리키는 것.
const ORIENTED = ['ORIENTED_CLOSED_SHELL', 'ORIENTED_OPEN_SHELL'];
const KINDS = [
  'PRODUCT', 'PRODUCT_DEFINITION', 'PRODUCT_DEFINITION_SHAPE', 'NEXT_ASSEMBLY_USAGE_OCCURRENCE', 'SHAPE_DEFINITION_REPRESENTATION',
  'SHAPE_REPRESENTATION_RELATIONSHIP', 'SHELL_BASED_SURFACE_MODEL', ...SOLIDS, ...SHELLS, ...ORIENTED,
  'PRODUCT_DEFINITION_FORMATION\\w*', 'PRODUCT_DEFINITION_WITH_ASSOCIATED_DOCUMENTS', '(?:\\w+_)?SHAPE_REPRESENTATION',
];
const ENTITY = new RegExp(`#(\\d+)\\s*=\\s*(${KINDS.join('|')})\\s*\\(([^;']*(?:'[^']*'[^;']*)*);`, 'g');
const MAX_DEPTH = 100;

const refs = (text) => [...text.replace(/'[^']*'/g, '').matchAll(/#(\d+)/g)].map((m) => m[1]);
const strings = (text) => [...text.matchAll(/'((?:[^']|'')*)'/g)].map((m) => decode(m[1]));

/** STEP 글자 표기(\X2\BCFC\X0\, \X\B0, '')를 푼다. */
function decode(text) {
  return text
    .replace(/\\X2\\([0-9A-F]*)\\X0\\/gi, (_, hex) => String.fromCharCode(...(hex.match(/.{4}/g) ?? []).map((h) => parseInt(h, 16))))
    .replace(/\\X\\([0-9A-F]{2})/gi, (_, hex) => String.fromCharCode(parseInt(hex, 16)))
    .replace(/''/g, "'")
    .replace(/\\\\/g, '\\')
    .trim();
}

/** 맨 위 제품들. 마디는 { name, faces: [형상마다 면의 수], children }. */
export function readStructure(text) {
  const entities = new Map();
  for (const [, id, kind, body] of text.matchAll(ENTITY)) entities.set(id, { kind, body });
  const each = function* (kind) {
    for (const [id, entity] of entities) if (entity.kind === kind) yield [id, entity.body];
  };
  const kindOf = (id) => entities.get(id)?.kind;
  const push = (map, key, value) => {
    if (map.has(key)) map.get(key).push(value);
    else map.set(key, [value]);
  };

  // 형상 표현끼리의 이음(위치 없이 같은 부품을 가리키는 것)은 양쪽으로 따라간다.
  const linked = new Map();
  for (const [, body] of each('SHAPE_REPRESENTATION_RELATIONSHIP')) {
    const [a, b] = refs(body);
    push(linked, a, b);
    push(linked, b, a);
  }
  const shapes = new Map();
  for (const [, body] of each('SHAPE_DEFINITION_REPRESENTATION')) {
    const [definition, representation] = refs(body);
    if (kindOf(definition) !== 'PRODUCT_DEFINITION_SHAPE') continue;
    push(shapes, refs(entities.get(definition).body).at(-1), representation);
  }
  const children = new Map();
  const used = new Set();
  for (const [, body] of each('NEXT_ASSEMBLY_USAGE_OCCURRENCE')) {
    const [parent, child] = refs(body);
    push(children, parent, child);
    used.add(child);
  }

  function faceCount(shell) {
    const inner = refs(entities.get(shell)?.body ?? '');
    return ORIENTED.includes(kindOf(shell)) ? refs(entities.get(inner[0])?.body ?? '').length : inner.length;
  }
  function facesOf(definition) {
    const seen = new Set(), items = new Set(), queue = [...(shapes.get(definition) ?? [])];
    while (queue.length > 0) {
      const id = queue.pop();
      if (seen.has(id)) continue;
      seen.add(id);
      queue.push(...(linked.get(id) ?? []));
      for (const item of refs(entities.get(id)?.body ?? '')) items.add(item);
    }
    const solids = [], shells = [];
    for (const id of items) {
      const kind = kindOf(id);
      if (SOLIDS.includes(kind)) solids.push(refs(entities.get(id).body).reduce((sum, shell) => sum + faceCount(shell), 0));
      else if (kind === 'SHELL_BASED_SURFACE_MODEL') shells.push(...refs(entities.get(id).body).map(faceCount));
    }
    return [...solids, ...shells];
  }

  function nameOf(definition) {
    const product = refs(entities.get(refs(entities.get(definition).body)[0])?.body ?? '').find((id) => kindOf(id) === 'PRODUCT');
    const [id, name] = product ? strings(entities.get(product).body) : [];
    return name || id || '';
  }

  const known = new Map();
  function node(definition, depth) {
    if (depth > MAX_DEPTH || !entities.has(definition)) return { name: '', faces: [], children: [] };
    if (!known.has(definition)) known.set(definition, { name: nameOf(definition), faces: facesOf(definition) });
    return { ...known.get(definition), children: (children.get(definition) ?? []).map((child) => node(child, depth + 1)) };
  }
  return [...each('PRODUCT_DEFINITION'), ...each('PRODUCT_DEFINITION_WITH_ASSOCIATED_DOCUMENTS')]
    .filter(([id]) => !used.has(id))
    .map(([id]) => node(id, 0));
}

/**
 * 엔진이 읽은 형상을 글에서 읽은 구조에 차례로 넣은 뿌리 마디. 형상의 수와 저마다의 면 수가 모두 맞을 때만 쓰고,
 * 하나라도 어긋나면 이름이 뒤바뀔 수 있으므로 엔진이 준 구조를 그대로 둔다.
 */
export function placeMeshes(result, roots) {
  const order = [];
  const collect = (at) => {
    order.push(...at.meshes);
    at.children.forEach(collect);
  };
  collect(result.root);
  let next = 0, fits = true;
  const place = ({ name, faces, children }) => ({
    name,
    meshes: faces.map((count) => {
      const mesh = order[next++];
      if (mesh === undefined || result.meshes[mesh].brep_faces.length !== count) fits = false;
      return mesh;
    }),
    children: children.map(place),
  });
  const root = { name: '', meshes: [], children: roots.map(place) };
  return fits && next === order.length ? root : result.root;
}
