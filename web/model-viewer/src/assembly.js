// 부품이 놓인 자리와 이름(layout)을 화면에 보일 조립 구조로 만든다.
import { boxOf, buildModel, place } from './model.js';
import { readMarker } from './step.js';
import { placeMeshes, readStructure } from './structure.js';

const IDENTITY = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];

/** 엔진이 읽은 뼈대로 만든 { root, places, names, whole }. whole은 나누지 못해 뼈대에 통째로 남은 형상(면만 있는 파일 등)으로, 순번은 units 뒤로 이어진다. */
export function engineLayout(result, step, { units }) {
  const whole = new Map();
  const places = result.meshes.map((mesh, i) => {
    const mark = readMarker(mesh, units.length);
    if (!mark) whole.set(units.length + i, mesh);
    return { unit: mark?.unit ?? units.length + i, matrix: mark?.matrix ?? IDENTITY, scale: mark?.scale ?? 1, base: mesh.color ?? null };
  });
  const empty = (m) => result.meshes[m].index.array.length === 0;
  const drop = (node) => ({ ...node, meshes: node.meshes.filter((m) => !empty(m)), children: node.children.map(drop) });
  const root = placeMeshes(drop(result.root), readStructure(step, units), (i) => places[i].unit);
  return { root, places, names: result.meshes.map((m) => m.name), whole };
}

/** layout(readLayout이나 engineLayout)으로 만든 화면에 보일 구조(model, 없으면 null)와, 형상 순번마다 그 형상을 쓰는 parts 번호들(users). */
export function assemble({ root, places, names, whole }, { outline }) {
  const model = buildModel(root, names, (i) => places[i]);
  const users = new Map();
  if (!model) return { model, users };

  model.parts.forEach((part, i) => {
    if (users.has(part.unit)) users.get(part.unit).push(i);
    else users.set(part.unit, [i]);
  });
  // 형상을 읽기 전에도 시점을 맞추고 분해할 수 있게 꼭짓점으로 크기와 무게중심을 어림해 둔다.
  for (const [unit, numbers] of users) {
    const corners = whole?.get(unit)?.attributes.position.array ?? outline(unit);
    for (const i of numbers) {
      const { matrix, scale } = model.parts[i];
      const points = corners.length > 0 ? Array.from(corners, (v) => v * scale) : [0, 0, 0];
      const center = [0, 1, 2].map((k) => points.reduce((sum, v, at) => (at % 3 === k ? sum + v : sum), 0) / (points.length / 3));
      Object.assign(model.parts[i], { box: boxOf(points, matrix), center: place(center, matrix) });
    }
  }
  return { model, users };
}
