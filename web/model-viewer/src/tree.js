// 왼쪽 부품 목록. 조립품은 접고 펴며, 줄을 누르면 고르고 두 번 누르면 그것만 본다. 체크를 끄면 그 부품이나 조립품을 통째로 숨긴다.
import { countOf, focus, offered, select, show, visible } from './state.js';

// 부품이 이보다 많으면 조립품을 접은 채로 시작한다.
const OPEN_LIMIT = 60;

export function createTree(list, view) {
  let rows = new Map();
  let parents = new Map();
  let shownFor = null;

  function row(node, depth, open) {
    const item = document.createElement('li');
    const line = document.createElement('div');
    line.className = 'row';
    line.style.paddingInlineStart = `${4 + depth * 14}px`;
    const caret = document.createElement('button');
    caret.className = 'caret';
    const check = document.createElement('input');
    check.type = 'checkbox';
    check.setAttribute('aria-label', `${node.name} 보이기`);
    const name = document.createElement('span');
    name.className = 'name';
    name.textContent = node.name;
    name.title = node.name;
    line.append(caret, check, name);
    item.append(line);
    line.addEventListener('click', () => view.change(select(view.state, node)));
    line.addEventListener('dblclick', () => view.change(focus(view.state, node)));
    for (const part of [caret, check]) for (const type of ['click', 'dblclick']) part.addEventListener(type, (e) => e.stopPropagation());
    check.addEventListener('change', () => view.change(show(view.state, node, check.checked)));
    const entry = { item, line, check };
    rows.set(node, entry);
    if (node.children.length === 0) {
      caret.disabled = true;
      return item;
    }
    entry.count = document.createElement('span');
    entry.count.className = 'count';
    line.append(entry.count);
    const inner = document.createElement('ul');
    inner.append(...node.children.map((child) => {
      parents.set(child, node);
      return row(child, depth + 1, open);
    }));
    item.append(inner);
    entry.toggle = (expand) => {
      inner.hidden = !expand;
      caret.setAttribute('aria-expanded', expand);
      caret.setAttribute('aria-label', expand ? '접기' : '펴기');
    };
    entry.toggle(depth === 0 || open);
    caret.addEventListener('click', () => entry.toggle(inner.hidden));
    return item;
  }

  /** 찾는 말이 이름에 든 것과 그 위아래만 남긴다. */
  function filter(tree, query) {
    const word = query.trim().toLowerCase();
    const visit = (node, inside) => {
      const here = inside || node.name.toLowerCase().includes(word);
      const below = node.children.map((child) => visit(child, here)).some(Boolean);
      const keep = here || below;
      const { item, toggle } = rows.get(node);
      item.dataset.match = keep;
      if (word && below && !here) toggle?.(true);
      return keep;
    };
    visit(tree, word === '');
  }

  view.watch((state, before) => {
    const { tree } = state.model;
    const fresh = shownFor !== tree;
    if (fresh) {
      shownFor = tree;
      rows = new Map();
      parents = new Map();
      list.replaceChildren(row(tree, 0, tree.parts.length <= OPEN_LIMIT));
    }
    if (fresh || state.query !== before.query) filter(tree, state.query);
    for (const [node, { item, line, check, count }] of rows) {
      const all = offered(state, node.parts).length, on = visible(state, node.parts).length;
      item.hidden = all === 0 || item.dataset.match === 'false';
      line.classList.toggle('selected', node === state.selection);
      line.classList.toggle('off', on === 0);
      if (count) count.textContent = countOf(state, offered(state, node.parts));
      // 일부만 숨긴 조립품은 섞인 표시로 두고, 누르면 모두 보인다.
      check.checked = on === all;
      check.indeterminate = on > 0 && on < all;
    }
    // 그림에서 고른 것도 목록에서 보이게 위 조립품을 펴고 그 자리로 간다.
    if (state.selection && state.selection !== before?.selection) {
      for (let at = parents.get(state.selection); at; at = parents.get(at)) rows.get(at).toggle(true);
      rows.get(state.selection).line.scrollIntoView({ block: 'nearest', behavior: 'smooth' });
    }
  });
}
