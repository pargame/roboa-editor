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

/** 모델을 처음 열었을 때의 상태. */
export const opened = (model) => ({
  model,
  // 고른 구성: { 열쇠: 고른 것, 여러 개를 켜는 것은 배열 }
  config: Object.fromEntries(model.options.map((o) => [o.key, o.multi ? [o.default ?? []].flat() : o.default ?? o.choices[0]?.id])),
  selection: null,
  focus: null,
  near: null,
  hidden: new Set(),
  faded: new Set(),
  seeCase: false,
  amount: 0,
  up: false,
  query: '',
  // 새로 바꿀 때마다 시점을 다시 맞춘다. direction이 없으면 보던 쪽에서 맞춘다.
  look: { direction: headings.iso },
});

/** 고를 수 없는 이유(먼저 골라야 하는 것의 이름). 고를 수 있으면 null. */
export const lacking = ({ needs }, config) => (Array.isArray(needs) && ![config[needs[0]]].flat().includes(needs[1]) ? needs[2] ?? needs[1] : null);

const isOn = (options, config, key, id) => {
  const option = options.find((o) => o.key === key);
  // 파일에 없는 구성을 조건으로 적은 부품은 고를 길이 없으므로 늘 보인다.
  if (!option) return true;
  const choice = option.choices.find((c) => c.id === id);
  return [config[key]].flat().includes(id) && !(choice && lacking(choice, config));
};

/** 지금 구성에 들어가는 부품인지. */
export const isOffered = ({ model, config }, number) => model.parts[number].when.every(([key, id]) => isOn(model.options, config, key, id));
export const offered = (state, numbers = state.model.tree.parts) => numbers.filter((n) => isOffered(state, n));
/** 부품들의 수. 덩어리 여럿으로 된 부품도 하나로 센다. */
export const countOf = ({ model }, numbers) => new Set(numbers.map((n) => model.parts[n].leaf)).size;
export const visible = (state, numbers) => offered(state, numbers).filter((n) => !state.hidden.has(n));
export const isHidden = (state, node) => visible(state, node.parts).length === 0;
export const isFaded = (state, number) => state.faded.has(number) || (state.seeCase && state.model.parts[number].isCase);
export const hasCase = (state) => offered(state).some((n) => state.model.parts[n].isCase);

/** 시점이 담을 부품들. */
export const subject = (state) => visible(state, (state.near ?? state.focus ?? state.model.tree).parts);

export const withParts = (set, numbers, include) => {
  const next = new Set(set);
  for (const n of numbers) include ? next.add(n) : next.delete(n);
  return next;
};

// 상태를 바꾸는 일. 저마다 바꿀 것만 돌려준다.
export const show = (state, node, include) => ({ hidden: withParts(state.hidden, node.parts, !include) });
export const select = (state, node) => {
  // 하나만 보는 중에 다른 것을 고르면 그것으로 옮겨 간다. 빈 곳을 누르면 그대로 둔다.
  if (state.focus) return node && node !== state.focus ? focus(state, node) : {};
  return { selection: node, near: null };
};
export const focus = (state, node) => ({ selection: node, focus: node, near: null, ...(isHidden(state, node) ? show(state, node, true) : {}) });
export function choose(state, option, id) {
  const now = state.config[option.key];
  const config = { ...state.config, [option.key]: option.multi ? (now.includes(id) ? now.filter((c) => c !== id) : [...now, id]) : id };
  const next = { config, ...(option.reframe ? { look: {} } : {}) };
  // 빠진 부품을 고른 채로 두지 않는다.
  const gone = state.selection && offered({ ...state, config }, state.selection.parts).length === 0;
  return gone ? { ...next, selection: null, focus: null, near: null } : next;
}
/** Esc: 가까이 보던 것, 하나만 보던 것, 고른 것 차례로 푼다. 풀 것이 없으면 null. */
export const back = ({ near, focus: only, selection }) => (near ? { near: null } : only ? { focus: null } : selection ? { selection: null } : null);
