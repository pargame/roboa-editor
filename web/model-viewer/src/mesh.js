// 면의 구분 없이 삼각형만 있는 모양을 화면에 그릴 모양(model.js geometry와 같은 것)으로 만든다.
import { balance } from './model.js';

// 이보다 덜 꺾여 만나는 두 삼각형은 둥근 면을 나눈 것으로 본다(약 32도).
const SMOOTH = 0.85;

/**
 * 매끈하게 이어지는 삼각형끼리는 꼭짓점의 법선을 함께 쓰고, 꺾인 자리는 나눠서 모서리 선을 긋는다.
 * tint는 삼각형마다 입힌 색의 번호(colors의 순번 + 1)이고, 입히지 않은 삼각형은 0이다.
 */
export function solidify({ position, index, tint, colors }) {
  const id = weld(position), points = position.length / 3;
  // 한 점이나 한 줄로 찌그러진 삼각형은 넓이가 없어 법선도 없다.
  const sides = [], normals = [], tints = [];
  for (let t = 0; t < index.length; t += 3) {
    const [a, b, c] = [id[index[t]], id[index[t + 1]], id[index[t + 2]]];
    if (a === undefined || b === undefined || c === undefined || a === b || b === c || c === a) continue;
    const [ax, ay, az] = [position[a * 3], position[a * 3 + 1], position[a * 3 + 2]];
    const ux = position[b * 3] - ax, uy = position[b * 3 + 1] - ay, uz = position[b * 3 + 2] - az;
    const vx = position[c * 3] - ax, vy = position[c * 3 + 1] - ay, vz = position[c * 3 + 2] - az;
    sides.push(a, b, c);
    normals.push(uy * vz - uz * vy, uz * vx - ux * vz, ux * vy - uy * vx);
    tints.push(tint[t / 3]);
  }
  const size = (t) => Math.hypot(normals[t * 3], normals[t * 3 + 1], normals[t * 3 + 2]);
  const next = (s) => (s % 3 === 2 ? s - 2 : s + 1);

  // 삼각형의 귀퉁이들을 법선을 함께 쓰는 무리로 묶는다.
  const group = Int32Array.from(sides, (_, i) => i);
  const top = (s) => {
    while (group[s] !== s) s = group[s] = group[group[s]];
    return s;
  };
  const lines = [];
  const draw = (s) => { for (const v of [sides[s], sides[next(s)]]) lines.push(position[v * 3], position[v * 3 + 1], position[v * 3 + 2]); };
  const open = new Map();
  for (let s = 0; s < sides.length; s++) {
    const p = sides[s], q = sides[next(s)], key = Math.min(p, q) * points + Math.max(p, q);
    const other = open.get(key);
    if (other === undefined) {
      open.set(key, s);
      continue;
    }
    open.delete(key);
    const t = Math.floor(s / 3), u = Math.floor(other / 3), area = size(t) * size(u);
    if (area === 0) continue;
    if ((normals[t * 3] * normals[u * 3] + normals[t * 3 + 1] * normals[u * 3 + 1] + normals[t * 3 + 2] * normals[u * 3 + 2]) / area < SMOOTH) {
      draw(s);
      continue;
    }
    const [atP, atQ] = sides[other] === p ? [other, next(other)] : [next(other), other];
    group[top(s)] = top(atP);
    group[top(next(s))] = top(atQ);
  }
  for (const s of open.values()) if (size(Math.floor(s / 3)) > 0) draw(s);

  // 넓은 면과 이어진 둥근 모서리가 넓은 면의 빛을 흐리지 않게 넓이와 각도만큼 더한다.
  const sum = new Float64Array(sides.length * 3);
  for (let s = 0; s < sides.length; s++) {
    const t = s - (s % 3), at = top(s) * 3, turn = angle(position, sides[s], sides[next(s)], sides[next(next(s))]);
    for (let k = 0; k < 3; k++) sum[at + k] += normals[t + k] * turn;
  }

  // 색이 다른 삼각형은 법선이 같아도 꼭짓점을 나눈다.
  const vertices = new Map(), shades = colors.length + 1;
  const spots = [], normal = [], color = [];
  const corners = Uint32Array.from(sides, (v, s) => {
    const from = top(s), shade = tints[Math.floor(s / 3)], key = from * shades + shade;
    let vertex = vertices.get(key);
    if (vertex === undefined) {
      vertices.set(key, vertex = vertices.size);
      const length = Math.hypot(sum[from * 3], sum[from * 3 + 1], sum[from * 3 + 2]) || 1, paint = colors[shade - 1];
      for (let k = 0; k < 3; k++) {
        spots.push(position[v * 3 + k]);
        normal.push(sum[from * 3 + k] / length);
        color.push(paint?.[k] ?? NaN);
      }
    }
    return vertex;
  });
  const placed = Float32Array.from(spots);
  return {
    position: placed, normal: Float32Array.from(normal), index: corners, color: Float32Array.from(color),
    base: null, center: balance(corners, placed), edges: Float32Array.from(lines),
  };
}

/** 점마다, 같은 자리에 있는 첫 점의 번호. 삼각형마다 점을 따로 적은 파일도 이어진 것으로 읽는다. */
function weld(position) {
  const first = new Map();
  return Array.from({ length: position.length / 3 }, (_, i) => {
    const key = `${position[i * 3]},${position[i * 3 + 1]},${position[i * 3 + 2]}`;
    if (!first.has(key)) first.set(key, i);
    return first.get(key);
  });
}

/** a에서 b와 c를 보는 각도. */
function angle(position, a, b, c) {
  let dot = 0, u = 0, v = 0;
  for (let k = 0; k < 3; k++) {
    const p = position[b * 3 + k] - position[a * 3 + k], q = position[c * 3 + k] - position[a * 3 + k];
    dot += p * q;
    u += p * p;
    v += q * q;
  }
  return Math.acos(Math.min(Math.max(dot / Math.sqrt(u * v), -1), 1));
}
