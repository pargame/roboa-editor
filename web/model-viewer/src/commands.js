// 화면의 단추. 한 줄이 기능 하나이고, run이 돌려준 상태로 바꾸면 나머지는 저절로 따라온다.
// label·title·pressed·offered는 상태에서 읽는다. offered가 거짓이면 단추를 숨긴다. keys는 Ctrl과 함께 누르는 키다.
import { headings } from './glide.js';
import { axisOf, focus, isAway, isHidden, opened, putBack, show, spread, spreadOf, target, wayOf, ways } from './state.js';

const look = (id, label) => ({ place: 'views', id, label, run: () => ({ look: { direction: headings[id] } }) });

const partly = (state) => target(state) !== state.model.tree;
const amountOf = (state) => spreadOf(state, target(state)).amount;

export const commands = [
  look('iso', '입체'),
  look('front', '앞'),
  look('back', '뒤'),
  look('right', '오른쪽'),
  look('left', '왼쪽'),
  look('top', '위'),
  look('bottom', '아래'),
  {
    place: 'views', id: 'stand', label: '세우기', title: '누워 보이는 모델을 세워요',
    pressed: (s) => s.up, run: (s) => ({ up: !s.up, look: { direction: headings.iso } }),
  },
  {
    place: 'explode', id: 'explode', label: (s) => `${partly(s) ? '이것만 ' : ''}${amountOf(s) > 0.5 ? '조립' : '분해'}${partly(s) ? '' : '하기'}`,
    title: (s) => (partly(s) ? '고른 묶음만 벌려요. 빈 곳을 눌러 풀면 전체를 벌려요' : '전체를 벌려요'),
    run: (s) => ({ ...spread(s, target(s), { amount: amountOf(s) > 0.5 ? 0 : 1 }), look: {} }),
  },
  ...Object.entries(ways).map(([way, { label }]) => ({
    place: 'axis', id: way, label, title: (s) => `${label}(${'XYZ'[axisOf(s, way)]}축)로 벌려요`,
    pressed: (s) => wayOf(s, target(s)) === way, run: (s) => ({ ...spread(s, target(s), { axis: axisOf(s, way), amount: amountOf(s) || 1 }), look: {} }),
  })),
  {
    place: 'bar', id: 'fit', label: '화면에 맞추기', title: '보던 쪽에서 꽉 차게 맞춰요 (Ctrl+0)', keys: ['Digit0', 'Numpad0'],
    run: () => ({ near: null, look: {} }),
  },
  { place: 'bar', id: 'reset', label: '처음으로', title: '숨긴 것, 분해, 옮긴 것, 시점을 모두 되돌려요', run: (s) => opened(s.model) },
  {
    place: 'card', id: 'focus', label: (s) => (s.focus ? '전체 보기' : '이것만 보기'),
    run: (s) => (s.focus ? { focus: null, near: null } : focus(s, s.selection)),
  },
  {
    place: 'card', id: 'near', label: '가까이', offered: (s) => !s.focus && !isHidden(s, s.selection),
    run: (s) => ({ near: s.selection, look: {} }),
  },
  {
    place: 'card', id: 'hide', label: (s) => (isHidden(s, s.selection) ? '보이기' : '숨기기'), offered: (s) => !s.focus,
    run: (s) => show(s, s.selection, isHidden(s, s.selection)),
  },
  {
    place: 'card', id: 'put-back', label: '제자리로', title: '벌리거나 옮긴 것을 제자리에 돌려놓아요', offered: (s) => isAway(s, s.selection),
    run: (s) => putBack(s, s.selection),
  },
  {
    place: 'foot', id: 'show-all', label: '모두 보이기', offered: (s) => s.hidden.size > 0,
    run: () => ({ hidden: new Set() }),
  },
];

/** 단추를 자리([data-place])마다 만들어 넣고 상태에 맞춘다. */
export function placeCommands(view) {
  const buttons = commands.map((command) => {
    const button = document.createElement('button');
    button.id = command.id;
    button.addEventListener('click', () => view.change(command.run(view.state)));
    document.querySelector(`[data-place="${command.place}"]`).append(button);
    return { command, button };
  });
  view.watch((state) => {
    const read = (value) => (typeof value === 'function' ? value(state) : value);
    for (const { command: { place, label, title, offered, pressed }, button } of buttons) {
      if (place === 'card' && !state.selection) continue;
      button.hidden = offered ? !offered(state) : false;
      button.textContent = read(label);
      if (title) button.title = read(title);
      if (pressed) button.setAttribute('aria-pressed', pressed(state));
    }
  });
}
