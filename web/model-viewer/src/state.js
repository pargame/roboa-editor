// 화면의 상태와, 상태에서 읽어 내는 것들. 단추는 상태만 바꾸고 그림·목록·단추·시점은 저마다 상태를 보고 스스로 맞춘다.
import { headings } from './glide.js';

export function createView() {
  let state = null;
  const watchers = [];
  return {
    get state() { return state; },
    watch: (watcher) => watchers.push(watcher),
    change(patch) {
      const before = state;
      state = { ...state, ...patch };
      for (const watcher of watchers) watcher(state, before);
    },
  };
}

const STILL = [0, 0, 0];

/** 모델을 처음 열었을 때의 상태. */
export const opened = (model) => ({
  model,
  // 포인터가 올라간 것. 화면에서는 부품, 목록에서는 줄이다.
  hover: null,
  selection: null,
  focus: null,
  near: null,
  hidden: new Set(),
  // 벌린 묶음마다 { amount, axis }. amount는 벌린 정도(0~1), axis는 벌리는 축(모델의 0·1·2)이고 null이면 묶음에 맞는 축(usual)이다.
  spreads: new Map(),
  // 부품마다 화살표로 옮긴 거리(모델의 x·y·z)
  moved: model.parts.map(() => STILL),
  up: false,
  query: '',
  // 새로 바꿀 때마다 시점을 다시 맞춘다. direction이 없으면 보던 쪽에서 맞춘다.
  look: { direction: headings.iso },
});

/** 화면에서 부르는 벌리는 방향과 모델의 축. 세워 보는 모델은 Y가 위다. */
export const ways = { 'front-back': { label: '앞뒤', axis: 1 }, 'up-down': { label: '위아래', axis: 2 }, 'left-right': { label: '좌우', axis: 0 } };
export const axisOf = ({ up }, way) => (up && ways[way].axis > 0 ? 3 - ways[way].axis : ways[way].axis);

/** 부품들의 수. 덩어리 여럿으로 된 부품도 하나로 센다. */
export const countOf = ({ model }, numbers = model.tree.parts) => new Set(numbers.map((n) => model.parts[n].leaf)).size;
export const visible = (state, numbers) => numbers.filter((n) => !state.hidden.has(n));
export const isHidden = (state, node) => visible(state, node.parts).length === 0;

/** 시점이 담을 부품들. */
export const subject = (state) => visible(state, (state.near ?? state.focus ?? state.model.tree).parts);

/** 분해 막대가 벌릴 것. 묶음을 골랐으면 그 안만, 아니면 전체다. */
export const target = (state) => (state.selection && countOf(state, state.selection.parts) > 1 ? state.selection : state.model.tree);
export const spreadOf = ({ spreads }, node) => spreads.get(node) ?? { amount: 0, axis: null };
export const wayOf = (state, node) => Object.keys(ways).find((way) => axisOf(state, way) === (spreadOf(state, node).axis ?? state.usual?.(node)));
/** 이것과 그 안에서 벌린 묶음들. */
const spreadIn = ({ spreads }, { parts }) => {
  const inside = new Set(parts);
  return [...spreads].filter(([node, { amount }]) => amount > 0 && node.parts.every((n) => inside.has(n))).map(([node]) => node);
};
export const isAway = (state, node) => node.parts.some((n) => state.moved[n].some((v) => v !== 0)) || spreadIn(state, node).length > 0;

// 상태를 바꾸는 일. 저마다 바꿀 것만 돌려준다.
export const show = (state, node, include) => {
  const hidden = new Set(state.hidden);
  for (const n of node.parts) include ? hidden.delete(n) : hidden.add(n);
  return { hidden };
};
const replace = (list, { parts }, change) => {
  const next = [...list];
  for (const n of parts) next[n] = change(list[n]);
  return next;
};
export const spread = (state, node, patch) => ({ spreads: new Map(state.spreads).set(node, { ...spreadOf(state, node), ...patch }) });
export const move = (state, node, step) => ({ moved: replace(state.moved, node, (at) => at.map((v, k) => v + step[k])) });
export const putBack = (state, node) => {
  const spreads = new Map(state.spreads);
  for (const inner of spreadIn(state, node)) spreads.delete(inner);
  return { spreads, moved: replace(state.moved, node, () => STILL) };
};
export const select = (state, node) => {
  // 하나만 보는 중에 다른 것을 고르면 그것으로 옮겨 간다. 빈 곳을 누르면 그대로 둔다.
  if (state.focus) return node && node !== state.focus ? focus(state, node) : {};
  return { selection: node, near: null };
};
export const focus = (state, node) => ({ selection: node, focus: node, near: null, ...(isHidden(state, node) ? show(state, node, true) : {}) });
/** Esc: 가까이 보던 것, 하나만 보던 것, 고른 것 차례로 푼다. 풀 것이 없으면 null. */
export const back = ({ near, focus: only, selection }) => (near ? { near: null } : only ? { focus: null } : selection ? { selection: null } : null);
