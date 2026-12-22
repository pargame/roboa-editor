// 분해할 때 부품마다 옮겨 갈 거리.
import { centerOf, reachOf, shift, sizeOf, union } from './box.js';

// 벌어진 부품 사이의 틈(조립품 크기에 대한 비율)
const GAP = 0.12;
// 큰 묶음이 먼저 벌어지고, 묶음 안의 부품은 막대가 이만큼 온 뒤에 벌어진다.
const INNER_FROM = 0.4;
const OUTER_UNTIL = 0.7;
// 이보다 조금 겹치면 서로 비켜 있는 것으로 본다.
const TOUCH = 0.05;

/** 파일에 적힌 거리가 있으면 그것을 쓰고, 없으면 조립품마다 쌓인 방향을 찾아 그 방향으로 벌린다. */
export function explosion(tree, parts) {
  if (parts.some((p) => p.move)) return parts.map((p) => ({ all: p.move ?? [0, 0, 0] }));
  const moves = parts.map(() => ({ outer: [0, 0, 0], inner: [0, 0, 0] }));
  const visit = (node, depth) => {
    const children = node.children.map((child) => ({ child, box: union(child.parts.map((p) => parts[p].box)) }));
    if (children.length > 1) stack(children, reachOf(union(children.map((c) => c.box)))).forEach((move, i) => {
      for (const part of children[i].child.parts) move.forEach((v, k) => { moves[part][depth === 0 ? 'outer' : 'inner'][k] += v; });
    });
    node.children.forEach((child) => visit(child, depth + 1));
  };
  visit(tree, 0);
  return moves;
}

/** 막대가 amount(0~1)일 때 옮긴 거리. */
export function moveAt({ all, outer, inner }, amount) {
  if (all) return all.map((v) => v * amount);
  const first = Math.min(amount / OUTER_UNTIL, 1), then = Math.max((amount - INNER_FROM) / (1 - INNER_FROM), 0);
  return outer.map((v, k) => v * first + inner[k] * then);
}

/**
 * 한 축을 따라 차례로 벌린다. 축은 부품의 두께를 모두 더한 것이 가장 얇은 쪽이다. 앞뒤로 겹친 것만 비키므로
 * 나란히 있는 부품(기판 위의 부품 등)은 나란한 채로 함께 움직인다. 가장 큰 부품은 제자리에 둔다.
 */
function stack(children, reach) {
  const thickness = [0, 1, 2].map((k) => children.reduce((sum, { box }) => sum + sizeOf(box)[k], 0));
  const axis = thickness.indexOf(Math.min(...thickness));
  const gap = reach * GAP;
  const across = [0, 1, 2].filter((k) => k !== axis);
  const overlaps = (a, b) => across.every((k) => {
    const common = Math.min(a[k + 3], b[k + 3]) - Math.max(a[k], b[k]);
    return common > Math.min(a[k + 3] - a[k], b[k + 3] - b[k]) * TOUCH;
  });
  const biggest = children.reduce((best, c) => (reachOf(c.box) > reachOf(best.box) ? c : best));
  // 다른 부품을 감싸는 큰 부품은 가운데가 아니라 감싼 것들의 반대쪽 끝에 있는 것으로 본다.
  const middle = centerOf(biggest.box)[axis];
  const inside = children.filter((c) => c !== biggest && overlaps(c.box, biggest.box));
  const lean = inside.reduce((sum, c) => sum + centerOf(c.box)[axis] - middle, 0);
  const keyOf = (c) => (c === biggest && inside.length > 0 ? biggest.box[lean >= 0 ? axis : axis + 3] : centerOf(c.box)[axis]);
  const order = [...children].sort((a, b) => keyOf(a) - keyOf(b));
  const moved = new Map();
  for (const c of order) {
    let least = 0;
    for (const [below, by] of moved)
      if (overlaps(below.box, c.box)) least = Math.max(least, below.box[axis + 3] + by + gap - c.box[axis]);
    moved.set(c, least);
  }
  const still = moved.get(biggest);
  return children.map((c) => [0, 1, 2].map((k) => (k === axis ? moved.get(c) - still : 0)));
}

export const exploded = (box, move, amount) => shift(box, moveAt(move, amount));
