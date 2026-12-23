// STEP 글에서 조립 구조와 부품 이름을 읽는다. 엔진은 두 단계 아래의 조립품을 한 덩어리로 뭉치고
// Creo처럼 형상을 한 겹 싸서 내보낸 파일의 부품 이름을 "SOLID"로 돌려주므로, 자리만 엔진 것을 쓴다.

const MAX_DEPTH = 100;

export const strings = (text) => [...text.matchAll(/'((?:[^']|'')*)'/g)].map((m) => decode(m[1]));

/** STEP 글자 표기(\X2\BCFC\X0\, \X\B0, '')를 푼다. */
function decode(text) {
  return text
    .replace(/\\X2\\([0-9A-F]*)\\X0\\/gi, (_, hex) => String.fromCharCode(...(hex.match(/.{4}/g) ?? []).map((h) => parseInt(h, 16))))
    .replace(/\\X\\([0-9A-F]{2})/gi, (_, hex) => String.fromCharCode(parseInt(hex, 16)))
    .replace(/''/g, "'")
    .replace(/\\\\/g, '\\')
    .trim();
}

/** 맨 위 제품들. 마디는 { name, units: [형상 순번], representations, usage, children }이고 usage는 조립품에 넣은 요소다. units는 step.js split의 것이다. */
export function readStructure(step, units) {
  const push = (map, key, value) => {
    if (map.has(key)) map.get(key).push(value);
    else map.set(key, [value]);
  };
  const unitsOf = new Map();
  units.forEach(({ item }, i) => push(unitsOf, item, i));

  // 형상 표현끼리의 이음(위치 없이 같은 부품을 가리키는 것)은 양쪽으로 따라간다.
  const linked = new Map();
  for (const n of step.of('SHAPE_REPRESENTATION_RELATIONSHIP')) {
    const [a, b] = step.refs(n);
    push(linked, a, b);
    push(linked, b, a);
  }
  const shapes = new Map();
  for (const n of step.of('SHAPE_DEFINITION_REPRESENTATION')) {
    const [definition, representation] = step.refs(n);
    if (step.kinds[definition] === 'PRODUCT_DEFINITION_SHAPE') push(shapes, step.refs(definition).at(-1), representation);
  }
  const children = new Map();
  const used = new Set();
  for (const n of step.of('NEXT_ASSEMBLY_USAGE_OCCURRENCE')) {
    const [parent, child] = step.refs(n);
    push(children, parent, { child, usage: n });
    used.add(child);
  }

  function unitsIn(definition) {
    const seen = new Set(), found = [], queue = [...(shapes.get(definition) ?? [])];
    while (queue.length > 0) {
      const n = queue.pop();
      if (seen.has(n)) continue;
      seen.add(n);
      queue.push(...(linked.get(n) ?? []));
      for (const item of step.refs(n)) if (!seen.has(item) && unitsOf.has(item)) {
        seen.add(item);
        found.push(...unitsOf.get(item));
      }
    }
    return { units: found, representations: seen };
  }
  function nameOf(definition) {
    const formation = step.refs(definition)[0];
    const product = formation === undefined ? undefined : step.refs(formation).find((n) => step.kinds[n] === 'PRODUCT');
    const [id, name] = product === undefined ? [] : strings(step.body(product));
    return name || id || '';
  }

  const known = new Map();
  function node(definition, depth, usage) {
    if (depth > MAX_DEPTH) return { name: '', units: [], representations: new Set(), children: [] };
    if (!known.has(definition)) known.set(definition, { name: nameOf(definition), ...unitsIn(definition) });
    return { ...known.get(definition), usage, children: (children.get(definition) ?? []).map((next) => node(next.child, depth + 1, next.usage)) };
  }
  return step.of('PRODUCT_DEFINITION', 'PRODUCT_DEFINITION_WITH_ASSOCIATED_DOCUMENTS')
    .filter((n) => !used.has(n))
    .map((n) => node(n, 0));
}

/**
 * 엔진이 놓은 형상을 글에서 읽은 구조에 차례로 넣은 뿌리 마디. 마디마다 형상이 꼭 맞을 때만 쓰고,
 * 하나라도 어긋나면 이름이 뒤바뀔 수 있으므로 엔진이 준 구조를 그대로 둔다.
 * unitOf(i)는 엔진의 i번째 형상이 어느 unit인지 알려 준다.
 */
export function placeMeshes(root, roots, unitOf) {
  const order = [];
  const collect = (at) => {
    order.push(...at.meshes);
    at.children.forEach(collect);
  };
  collect(root);
  let next = 0, fits = true;
  const place = ({ name, units, children }) => {
    const meshes = order.slice(next, next += units.length);
    const sorted = (list) => [...list].sort((a, b) => a - b).join();
    if (sorted(meshes.map(unitOf)) !== sorted(units)) fits = false;
    return { name, meshes, children: fits ? children.map(place) : [] };
  };
  const placed = { name: '', meshes: [], children: roots.map(place) };
  return fits && next === order.length ? placed : root;
}
