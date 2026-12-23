// 분해할 때 부품마다 옮겨 갈 거리. 기준 부품은 제자리에 두고, 나머지는 기준점에서 떨어진 거리에 비례해 벌리되, 앞뒤로 겹쳐 있던 부품 사이는 적어도 GAP(작은 부품은 제 크기)만큼 떨어지게 한다.
// 먼 부품은 가까운 부품보다 덜 가지 않으므로 얼마나 벌리든 놓인 순서가 바뀌지 않는다.
import { centerOf, reachOf, shift, sizeOf, union } from './box.js';

// 가장 먼 부품과 기준점 사이를 더 벌릴 거리(기준 부품의 크기에 대한 비율)
const SPREAD = 2.4;
const SIDE_SPREAD = 1.2;
const GAP = 0.12;
// 옆으로 빠지는 부품은 가까이 있어도 이만큼은 간다(가장 먼 부품에 대한 비율).
const SIDE_LEAST = 0.4;
const AXES = [0, 1, 2];

/** 부품의 { leaf, box, center }로 부품마다 끝까지 벌렸을 때 옮길 거리를 정한다. center는 겉면의 무게중심이고 없으면 상자의 가운데를 쓴다. 덩어리가 여럿이면 큰 덩어리일수록 무겁게 평균한다. along(0·1·2)을 주면 모두 그 축으로만 벌린다. */
export function explosion(parts, along = null) {
  const pieces = piecesOf(parts);
  if (pieces.length > 1) spread(pieces, along);
  return parts.map((part) => pieces[part.leaf].move);
}

/** 축을 고르지 않았을 때 벌리는 축. */
export const usualAxis = (parts) => reference(piecesOf(parts)).axis;

function piecesOf(parts) {
  const bodies = [];
  parts.forEach((part) => (bodies[part.leaf] ??= []).push(part));
  return bodies.map((all) => {
    const box = union(all.map((p) => p.box));
    return { box, middle: centerOf(box), center: balanceOf(all), single: all.length === 1, move: [0, 0, 0] };
  });
}

function balanceOf(all) {
  const weights = all.map(({ box }) => reachOf(box) ** 2 || Number.MIN_VALUE), total = weights.reduce((a, b) => a + b);
  return AXES.map((k) => all.reduce((sum, { box, center }, i) => sum + (center ?? centerOf(box))[k] * (weights[i] / total), 0));
}

function spread(pieces, along) {
  const usual = reference(pieces);
  const chosen = along !== null && along !== usual.axis;
  // 고른 축으로는 열린 쪽이 없으므로 기준 부품의 가운데에서 양쪽으로 벌린다.
  const { base, axis, origin, exit } = chosen ? { base: usual.base, axis: along, origin: usual.base.center[along], exit: 0 } : usual;
  const reach = reachOf(base.box);
  // 축을 따라 가는 것끼리, 옆으로는 같은 면으로 빠지는 것끼리 거리를 견준다. 함체 뒤의 벽이나 기둥은 멀어서, 속의 부품과 견주면 속이 벌어지지 않는다.
  const ways = new Map();
  for (const piece of pieces) {
    if (piece === base) continue;
    const side = chosen ? null : sideOf(piece, base, axis);
    const [k, distance] = side ?? [axis, piece.center[axis] - origin];
    const key = side ? `${k}${Math.sign(distance)}` : exit !== 0 && distance * exit < 0 ? 'behind' : 'axis';
    if (!ways.has(key)) ways.set(key, []);
    ways.get(key).push({ piece, k, distance, side });
  }
  for (const way of ways.values()) {
    // 고른 축으로는 멀리 있는 안테나나 받침대도 함께 가므로, 그것에 맞추면 속이 벌어지지 않는다. 기준 부품의 크기를 넘는 거리는 더 벌리지 않는다.
    const farthest = Math.min(Math.max(...way.map(({ distance }) => Math.abs(distance))), chosen ? reach / 2 : Infinity);
    if (farthest === 0) continue;
    for (const { piece, k, distance, side } of way) {
      const ratio = Math.min(Math.max(distance / farthest, -1), 1);
      piece.move[k] = side ? reach * SIDE_SPREAD * (Math.sign(distance) * SIDE_LEAST + ratio * (1 - SIDE_LEAST)) : reach * SPREAD * ratio + (distance * exit > 0 ? exit : 0);
    }
    separate(way, base, exit, reach * GAP);
  }
}

/** 같은 쪽으로 가는 부품들을 기준점에서 가까운 것부터 보며, 앞서 놓은 부품보다 덜 가지 않게 하고, 앞뒤로 겹치면 gap만큼(작은 부품은 제 크기만큼) 떨어질 때까지 더 보낸다. 나란한 부품은 나란히 둔다. */
function separate(way, base, exit, gap) {
  for (const sign of [1, -1]) {
    // 열린 쪽으로 꺼내는 부품은 이미 기준 부품을 빠져나왔다.
    const layers = !way[0].side && exit * sign > 0 ? [] : [{ box: base.box, end: sign > 0 ? base.box[way[0].k + 3] : -base.box[way[0].k] }];
    const going = way.filter(({ distance }) => distance * sign > 0).sort((a, b) => (a.piece.center[a.k] - b.piece.center[b.k]) * sign);
    let by = 0;
    for (const { piece: { box, move }, k } of going) {
      const across = AXES.filter((other) => other !== k);
      const low = sign > 0 ? box[k] : -box[k + 3], high = sign > 0 ? box[k + 3] : -box[k];
      by = Math.max(by, move[k] * sign);
      for (const layer of layers) if (across.every((a) => box[a] < layer.box[a + 3] && layer.box[a] < box[a + 3])) by = Math.max(by, layer.end + Math.min(gap, reachOf(box)) - low);
      move[k] = by * sign;
      layers.push({ box, end: high + by });
    }
  }
}

/** 기준 부품과 벌릴 축, 기준점. 다른 부품을 가장 많이 담은 부품(함체 등)이면 막힌 쪽 끝을 기준점으로 삼아 열린 쪽으로 꺼낸다. exit는 속의 부품이 그 부품을 빠져나올 거리다. */
function reference(pieces) {
  const inside = (box, p) => p[0] > box[0] && p[0] < box[3] && p[1] > box[1] && p[1] < box[4] && p[2] > box[2] && p[2] < box[5];
  // 네 귀퉁이 나사처럼 흩어진 덩어리들의 상자는 비어 있으므로 담은 것으로 치지 않는다.
  const held = pieces.map(({ box, single }) => !single ? 0 : pieces.reduce((n, other) => (other.box !== box && inside(box, other.middle) ? n + 1 : n), 0));
  const most = Math.max(...held);
  const biggest = pieces.reduce((a, b) => (reachOf(b.box) > reachOf(a.box) ? b : a));
  const base = pieces[held.indexOf(most)];
  if (most > 0 && (base === biggest || most >= pieces.length / 3)) {
    const middle = centerOf(base.box), size = sizeOf(base.box);
    // 겉면이 치우친 쪽이 막힌 쪽이다.
    const lean = AXES.map((k) => (size[k] > 0 ? (base.center[k] - middle[k]) / size[k] : 0));
    const axis = AXES.reduce((a, k) => (Math.abs(lean[k]) > Math.abs(lean[a]) ? k : a));
    if (Math.abs(lean[axis]) > 0.02) {
      const closed = Math.sign(lean[axis]);
      return { base, axis, origin: base.box[closed > 0 ? axis + 3 : axis], exit: -closed * size[axis] };
    }
  }
  // 담은 것이 없으면 가장 큰 부품에서 쌓인 방향(두께의 합이 가장 얇은 축)으로 벌린다.
  const thickness = AXES.map((k) => pieces.reduce((sum, { box }) => sum + sizeOf(box)[k], 0));
  const axis = thickness.indexOf(Math.min(...thickness));
  return { base: biggest, axis, origin: biggest.center[axis], exit: 0 };
}

/** 기준 부품의 옆면 하나로만 튀어나온 부품(안테나, 거치대 등)이 빠질 축과, 그 면에서 떨어진 거리. 없으면 null. */
function sideOf({ box, center }, base, axis) {
  const gap = (k) => Math.max(box[k] - base.box[k + 3], base.box[k] - box[k + 3], 0);
  let best = null;
  for (const k of AXES) {
    const below = box[k] < base.box[k], above = box[k + 3] > base.box[k + 3];
    if (k === axis || below === above) continue;
    const distance = above ? center[k] - base.box[k + 3] : base.box[k] - center[k];
    if (!best || distance > best.distance) best = { k, distance, sign: above ? 1 : -1 };
  }
  // 축을 따라 더 멀리 떨어져 있으면 앞이나 뒤에 놓인 것이다.
  if (best && gap(axis) > gap(best.k)) return null;
  // 벽에 걸친 부품은 무게중심이 안쪽에 있어도 바깥으로 뺀다.
  return best && [best.k, best.sign * Math.max(best.distance, 1e-3)];
}

export const moveAt = (move, amount) => move.map((v) => v * amount);
export const exploded = (box, move, amount) => shift(box, moveAt(move, amount));
