// 부품이 놓인 자리를 STEP 글에서 바로 읽는다. 엔진으로 뼈대를 읽는 것보다 훨씬 빨라서 부품 목록이 먼저 뜬다.
// 흔한 방식으로 적힌 파일만 다루고, 조금이라도 다르면 null을 돌려주어 엔진이 읽게 한다.
import { readStructure, strings } from './structure.js';

const IDENTITY = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];
const PREFIX = { MILLI: 1, CENTI: 10, DECI: 100, KILO: 1e6 };
// 형상을 다른 형상 속에 옮겨 넣거나 삼각형으로 적은 것. 엔진에 맡긴다.
const UNUSUAL = /^(MAPPED_ITEM|CARTESIAN_TRANSFORMATION_OPERATOR.*|.*TESSELLATED.*|.*TRIANGULATED.*|SURFACED_OPEN_SHELL)$/;

class Unreadable extends Error {}
const need = (value) => {
  if (value === undefined || value === null) throw new Unreadable();
  return value;
};
const numbers = (text) => (text.match(/[-+]?\d+\.?\d*(?:E[-+]?\d+)?/gi) ?? []).map(Number);

/** b로 옮긴 뒤 a로 옮기는 행렬(열 우선 4×4). */
function multiply(a, b) {
  const out = new Array(16);
  for (let c = 0; c < 4; c++) for (let r = 0; r < 4; r++) {
    let sum = 0;
    for (let k = 0; k < 4; k++) sum += a[r + k * 4] * b[k + c * 4];
    out[r + c * 4] = sum;
  }
  return out;
}

/** 돌리고 옮기기만 하는 행렬의 반대. */
function inverse(m) {
  const back = (k) => -(m[k * 4] * m[12] + m[k * 4 + 1] * m[13] + m[k * 4 + 2] * m[14]);
  return [m[0], m[4], m[8], 0, m[1], m[5], m[9], 0, m[2], m[6], m[10], 0, back(0), back(1), back(2), 1];
}

const cross = (a, b) => [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
const unit = (v) => {
  const length = Math.hypot(...v);
  if (!(length > 1e-9)) throw new Unreadable();
  return v.map((x) => x / length);
};

/**
 * 엔진이 뼈대를 읽은 것과 같은 모양의 { root, places, names }. places는 { unit, matrix, scale, base }이고,
 * 색(base)은 형상을 읽을 때 함께 오므로 비워 둔다.
 */
export function readLayout(step, pieces) {
  try {
    return layout(step, pieces);
  } catch (error) {
    if (error instanceof Unreadable) return null;
    throw error;
  }
}

function layout(step, { units, inShape }) {
  if (units.length === 0 || step.kindsLike(UNUSUAL).length > 0) return null;
  // 솔리드나 껍데기에 들지 않은 면이 있으면 엔진이 통째로 읽어야 한다.
  if (step.of(...step.kindsLike(/FACE$/)).some((n) => !inShape(n))) return null;

  const representations = step.of(...step.kindsLike(/SHAPE_REPRESENTATION$/));
  const homes = new Map();
  for (const n of representations) for (const item of step.refs(n)) homes.has(item) ? homes.get(item).push(n) : homes.set(item, [n]);
  plainStyles(step, homes);

  const scales = new Map();
  const scaleOf = (representation) => {
    const context = need(step.refs(representation).at(-1));
    if (!scales.has(context)) scales.set(context, lengthUnit(step, context));
    return scales.get(context);
  };

  const triple = (n) => {
    const found = numbers(step.body(n).replace(/'[^']*'/g, ''));
    return found.length === 3 ? found : need(null);
  };
  function placement(axes, scale) {
    if (step.kinds[axes] !== 'AXIS2_PLACEMENT_3D') throw new Unreadable();
    const [origin, z, x] = step.refs(axes);
    // 방향을 생략한 자리는 축을 고르는 규칙이 따로 있어 엔진에 맡긴다.
    const up = unit(triple(need(z))), toward = triple(need(x));
    const along = toward[0] * up[0] + toward[1] * up[1] + toward[2] * up[2];
    const right = unit(toward.map((v, i) => v - along * up[i]));
    return [...right, 0, ...cross(up, right), 0, ...up, 0, ...triple(origin).map((v) => v * scale), 1];
  }

  // 조립품에 부품을 넣은 것(NEXT_ASSEMBLY_USAGE_OCCURRENCE)마다의 자리
  const moved = new Map();
  for (const n of step.of('CONTEXT_DEPENDENT_SHAPE_REPRESENTATION')) {
    const [relation, definition] = step.refs(n);
    const usage = step.refs(need(definition)).at(-1);
    const [first, second, transformation] = step.refs(relation);
    if (step.kinds[usage] !== 'NEXT_ASSEMBLY_USAGE_OCCURRENCE' || step.kinds[transformation] !== 'ITEM_DEFINED_TRANSFORMATION' || moved.has(usage)) return null;
    const [from, to] = step.refs(transformation);
    // 축은 저마다 앞(부품)과 뒤(조립품)의 표현에 들어 있어야 한다. 거꾸로 적는 CAD도 있다.
    if (!homes.get(from)?.includes(first) || !homes.get(to)?.includes(second)) return null;
    moved.set(usage, { matrix: multiply(placement(to, scaleOf(second)), inverse(placement(from, scaleOf(first)))), child: first, parent: second });
  }
  if (step.kindsLike(/WITH_TRANSFORMATION/).length > 0) return null;

  const places = [], names = [], placed = new Set();
  const titles = units.map(({ item }) => strings(step.body(item))[0] ?? '');
  const visit = ({ name, units: held, children, usage, representations: own }, matrix) => {
    const at = usage === undefined ? matrix : multiply(matrix, need(moved.get(usage)).matrix);
    const meshes = held.map((u) => {
      placed.add(u);
      // 형상이 하나면 부품 이름을, 여럿이면 형상마다의 이름을 쓴다.
      names.push(held.length === 1 ? name : titles[u]);
      return places.push({ unit: u, matrix: at, scale: scaleOf(need(homes.get(units[u].item))[0]), base: null }) - 1;
    });
    for (const child of children) {
      const { child: part, parent } = need(moved.get(child.usage));
      if (!child.representations.has(part) || !own.has(parent)) throw new Unreadable();
    }
    return { name, meshes, children: children.map((child) => visit(child, at)) };
  };
  const root = { name: '', meshes: [], children: readStructure(step, units).map((top) => visit(top, IDENTITY)) };
  return placed.size === units.length ? { root, places, names } : null;
}

const metres = (body) => {
  const found = /\bSI_UNIT\s*\(\s*(?:\.(\w+)\.|\$)\s*,\s*\.METRE\.\s*\)/.exec(body);
  return found && (found[1] === undefined ? 1000 : need(PREFIX[found[1]]));
};

/** 길이 단위가 몇 mm인지. */
function lengthUnit(step, context) {
  const found = step.refs(context).filter((n) => /\bLENGTH_UNIT\b/.test(step.body(n)));
  if (found.length !== 1) throw new Unreadable();
  const body = step.body(found[0]);
  const direct = metres(body);
  if (direct) return direct;
  // 인치처럼 다른 단위로 정한 단위
  const measure = need(step.refs(found[0]).find((n) => step.kinds[n] === 'LENGTH_MEASURE_WITH_UNIT'));
  const value = /^\(\s*(?:LENGTH_MEASURE\s*\(\s*)?(\d+\.?\d*(?:E[-+]?\d+)?)/i.exec(step.body(measure))?.[1];
  return Number(need(value)) * need(metres(step.body(need(step.refs(measure)[0]))));
}

/** 놓인 자리마다 색을 달리 입힌 파일은 엔진이 읽는다. 형상 자체에 다시 입힌 색은 형상과 함께 읽힌다. */
function plainStyles(step, homes) {
  for (const n of step.of('PRESENTATION_STYLE_BY_CONTEXT')) if (!/SHAPE_REPRESENTATION$/.test(step.kinds[step.refs(n).at(-1)])) throw new Unreadable();
  for (const n of step.of('STYLED_ITEM')) {
    const target = step.refs(n).at(-1);
    if (/REPRESENTATION|MAPPED/.test(step.kinds[target] ?? '')) throw new Unreadable();
  }
}
