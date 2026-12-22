// 화면의 단추. 한 줄이 기능 하나이고, run이 돌려준 상태로 바꾸면 나머지는 저절로 따라온다.
// label·pressed·offered는 상태에서 읽는다. offered가 거짓이면 단추를 숨긴다. keys는 Ctrl과 함께 누르는 키다.
import { headings } from './glide.js';
import { focus, hasCase, isFaded, isHidden, opened, show, withParts } from './state.js';

const look = (id, label) => ({ place: 'views', id, label, run: () => ({ look: { direction: headings[id] } }) });

export const commands = [
  look('iso', '입체'),
  look('front', '앞'),
  look('back', '뒤'),
  look('right', '옆'),
  look('top', '위'),
  look('bottom', '아래'),
  {
    place: 'views', id: 'stand', label: '세우기', title: '누워 보이는 모델을 세워요',
    pressed: (s) => s.up, run: (s) => ({ up: !s.up, look: { direction: headings.iso } }),
  },
  {
    place: 'explode', id: 'explode', label: (s) => (s.amount > 0.5 ? '조립하기' : '분해하기'),
    run: (s) => ({ amount: s.amount > 0.5 ? 0 : 1, look: {} }),
  },
  { place: 'bar', id: 'case', label: '케이스 투명', offered: hasCase, pressed: (s) => s.seeCase, run: (s) => ({ seeCase: !s.seeCase }) },
  {
    place: 'bar', id: 'fit', label: '화면에 맞추기', title: '보던 쪽에서 꽉 차게 맞춰요 (Ctrl+0)', keys: ['Digit0', 'Numpad0'],
    run: () => ({ near: null, look: {} }),
  },
  { place: 'bar', id: 'reset', label: '처음으로', title: '숨기거나 투명하게 한 것, 분해, 시점을 모두 되돌려요', run: (s) => ({ ...opened(s.model), config: s.config }) },
  {
    place: 'card', id: 'focus', label: (s) => (s.focus ? '전체 보기' : '이것만 보기'),
    run: (s) => (s.focus ? { focus: null, near: null } : focus(s, s.selection)),
  },
  {
    place: 'card', id: 'near', label: '가까이', offered: (s) => !s.focus && !isHidden(s, s.selection),
    // 안쪽 부품이면 케이스에 가리므로 케이스를 함께 투명하게 한다.
    run: (s) => ({ near: s.selection, look: {}, seeCase: s.seeCase || !s.selection.parts.some((n) => s.model.parts[n].isCase) }),
  },
  {
    place: 'card', id: 'fade', label: '투명하게', offered: (s) => !s.focus,
    pressed: (s) => s.selection.parts.every((n) => isFaded(s, n)),
    run: (s) => ({ faded: withParts(s.faded, s.selection.parts, !s.selection.parts.every((n) => s.faded.has(n))) }),
  },
  {
    place: 'card', id: 'hide', label: (s) => (isHidden(s, s.selection) ? '보이기' : '숨기기'), offered: (s) => !s.focus,
    run: (s) => show(s, s.selection, isHidden(s, s.selection)),
  },
  {
    place: 'foot', id: 'show-all', label: '모두 보이기', offered: (s) => s.hidden.size + s.faded.size > 0,
    run: () => ({ hidden: new Set(), faded: new Set() }),
  },
];

/** 단추를 자리([data-place])마다 만들어 넣고 상태에 맞춘다. */
export function placeCommands(view) {
  const buttons = commands.map((command) => {
    const button = document.createElement('button');
    button.id = command.id;
    if (command.title) button.title = command.title;
    button.addEventListener('click', () => view.change(command.run(view.state)));
    document.querySelector(`[data-place="${command.place}"]`).append(button);
    return { command, button };
  });
  view.watch((state) => {
    for (const { command: { place, label, offered, pressed }, button } of buttons) {
      if (place === 'card' && !state.selection) continue;
      button.hidden = offered ? !offered(state) : false;
      button.textContent = typeof label === 'function' ? label(state) : label;
      if (pressed) button.setAttribute('aria-pressed', pressed(state));
    }
  });
}
