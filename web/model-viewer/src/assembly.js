// 엔진이 읽은 뼈대(step.js split의 skeleton)와 글에서 읽은 구조를 합쳐 화면에 보일 조립 구조로 만든다.
import { boxOf, buildModel } from './model.js';
import { readMarker } from './step.js';
import { placeMeshes, readStructure } from './structure.js';

const IDENTITY = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];

/**
 * model은 화면에 보일 구조(없으면 null), users는 형상 순번마다 그 형상을 쓰는 parts 번호들이다.
 * whole은 나누지 못해 뼈대에 통째로 남은 형상(면만 있는 파일 등)으로, 순번은 units 뒤로 이어진다.
 */
export function assemble(result, step, { units, outline }) {
  const places = result.meshes.map((mesh, i) => {
    const mark = readMarker(mesh, units.length);
    return { unit: mark?.unit ?? units.length + i, matrix: mark?.matrix ?? IDENTITY, scale: mark?.scale ?? 1, base: mesh.color ?? null };
  });
  const empty = (m) => result.meshes[m].index.array.length === 0;
  const drop = (node) => ({ ...node, meshes: node.meshes.filter((m) => !empty(m)), children: node.children.map(drop) });
  const root = placeMeshes(drop(result.root), readStructure(step, units), (i) => places[i].unit);
  const model = buildModel(root, result.meshes.map((m) => m.name), (i) => places[i]);
  const users = new Map(), whole = new Map();
  if (!model) return { model, users, whole };

  model.parts.forEach((part, i) => {
    if (users.has(part.unit)) users.get(part.unit).push(i);
    else users.set(part.unit, [i]);
  });
  for (const unit of users.keys()) if (unit >= units.length) whole.set(unit, result.meshes[unit - units.length]);
  // 형상을 읽기 전에도 시점을 맞출 수 있게 꼭짓점으로 크기를 어림해 둔다.
  for (const [unit, numbers] of users) {
    const corners = whole.get(unit)?.attributes.position.array ?? outline(unit);
    for (const i of numbers) {
      const { matrix, scale } = model.parts[i];
      model.parts[i].box = boxOf(corners.length > 0 ? Array.from(corners, (v) => v * scale) : [0, 0, 0], matrix);
    }
  }
  return { model, users, whole };
}
