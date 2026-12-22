// 왼쪽 부품 목록. 조립품은 접고 펴며, 줄을 누르면 고르고 두 번 누르면 그것만 본다. 체크를 끄면 그 부품이나 조립품을 통째로 숨긴다.

// 부품이 이보다 많으면 조립품을 접은 채로 시작한다.
const OPEN_LIMIT = 200;

export function createTree(list, { onSelect, onFocus, onShow }) {
  let rows = new Map();

  function row(node, depth, open) {
    const item = document.createElement('li');
    const line = document.createElement('div');
    line.className = 'row';
    line.style.paddingInlineStart = `${8 + depth * 14}px`;
    const caret = document.createElement('button');
    caret.className = 'caret';
    const name = document.createElement('span');
    name.className = 'name';
    name.textContent = node.name;
    name.title = node.name;
    const check = document.createElement('input');
    check.type = 'checkbox';
    check.setAttribute('aria-label', `${node.name} 보이기`);
    line.append(caret, check, name);
    item.append(line);
    line.addEventListener('click', () => onSelect(node));
    line.addEventListener('dblclick', () => onFocus(node));
    for (const type of ['click', 'dblclick']) check.addEventListener(type, (e) => e.stopPropagation());
    check.addEventListener('change', () => onShow(node, check.checked));
    if (node.children.length > 0) {
      const count = document.createElement('span');
      count.className = 'count';
      count.textContent = node.parts.length;
      name.after(count);
      const inner = document.createElement('ul');
      inner.append(...node.children.map((child) => row(child, depth + 1, open)));
      item.append(inner);
      const toggle = (show) => {
        inner.hidden = !show;
        caret.setAttribute('aria-expanded', show);
        caret.setAttribute('aria-label', show ? '접기' : '펴기');
      };
      toggle(depth === 0 || open);
      caret.addEventListener('click', (e) => {
        e.stopPropagation();
        toggle(inner.hidden);
      });
      caret.addEventListener('dblclick', (e) => e.stopPropagation());
      rows.set(node, { line, check, open: () => toggle(true) });
    } else {
      caret.disabled = true;
      rows.set(node, { line, check });
    }
    return item;
  }

  return {
    show(tree) {
      rows = new Map();
      list.replaceChildren(row(tree, 0, tree.parts.length <= OPEN_LIMIT));
    },
    paint({ selection, hidden }) {
      for (const [node, { line, check }] of rows) {
        const off = node.parts.filter((p) => hidden.has(p)).length;
        line.classList.toggle('selected', node === selection);
        line.classList.toggle('off', off === node.parts.length);
        // 일부만 숨긴 조립품은 섞인 표시로 두고, 누르면 모두 보인다.
        check.checked = off === 0;
        check.indeterminate = off > 0 && off < node.parts.length;
      }
    },
    /** 고른 줄이 보이게 위 조립품을 펴고 스크롤한다. */
    reveal(node, ancestors) {
      for (const parent of ancestors) rows.get(parent)?.open?.();
      rows.get(node)?.line.scrollIntoView({ block: 'nearest' });
    },
  };
}
