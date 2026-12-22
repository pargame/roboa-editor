// 3D 모델 보기. 앱(WebEditorView)이 load로 파일 주소를 주면 부품을 읽어 그리고, 부품 수와 크기를 돌려준다.
import { forwardKeys, send, serve } from '../../shared/host.js';
import { sizeOf } from './model.js';
import { createStage, VIEWS } from './scene.js';
import { createTree } from './tree.js';

const $ = (id) => document.getElementById(id);
const ZOOM_STEP = 1.25;

let model = null;
// 부품 번호 → 목록의 마디, 마디 → 위 마디
let leaves = [];
let parents = new Map();
const state = { selection: null, focus: null, hidden: new Set() };

const stage = createStage($('canvas'), {
  onPick: (number) => select(number === null ? null : leaves[number], true),
  onFocus: (number) => { if (number !== null) focus(leaves[number]); },
});
const tree = createTree($('tree'), { onSelect: (node) => select(node, false), onFocus: focus, onShow: setShown });

function refresh() {
  stage.paint({ selected: state.selection?.parts ?? [], focus: state.focus?.parts ?? null, hidden: state.hidden });
  tree.paint(state);
  const node = state.selection;
  $('card').hidden = !node;
  if (node) {
    $('name').textContent = node.name;
    $('detail').textContent = describe(node);
    $('focus').textContent = state.focus ? '전체 보기' : '이것만 보기';
    $('hide').textContent = isHidden(node) ? '보이기' : '숨기기';
    $('hide').hidden = state.focus !== null;
  }
  $('show-all').hidden = state.hidden.size === 0;
}

const length = (v) => v.toLocaleString('ko-KR', { maximumFractionDigits: v < 10 ? 2 : 1 });
const sizeText = (box) => `${sizeOf(box).map(length).join(' × ')} mm`;

function describe(node) {
  if (node.children.length > 0) return `부품 ${node.parts.length}개  ·  ${sizeText(node.box)}`;
  const same = leaves.filter((leaf) => leaf.name === node.name).length;
  return same > 1 ? `${sizeText(node.box)}  ·  같은 이름 ${same}개` : sizeText(node.box);
}

function select(node, reveal) {
  // 하나만 보는 중에 다른 것을 고르면 그것으로 옮겨 간다. 빈 곳을 누르면 그대로 둔다.
  if (state.focus) {
    if (node && node !== state.focus) focus(node);
    return;
  }
  state.selection = node;
  refresh();
  if (node && reveal) tree.reveal(node, ancestorsOf(node));
}

function ancestorsOf(node) {
  const found = [];
  for (let at = parents.get(node); at; at = parents.get(at)) found.push(at);
  return found;
}

function focus(node) {
  state.selection = node;
  state.focus = node;
  if (isHidden(node)) for (const p of node.parts) state.hidden.delete(p);
  refresh();
  stage.frame(node.parts);
}

function leaveFocus() {
  state.focus = null;
  refresh();
  stage.frame(null);
}

const isHidden = (node) => node.parts.every((p) => state.hidden.has(p));

function setShown(node, show) {
  for (const p of node.parts) show ? state.hidden.delete(p) : state.hidden.add(p);
  refresh();
}

/** Esc: 하나만 보던 것, 고른 것 차례로 푼다. 풀 것이 없으면 앱이 쓴다. */
function escape() {
  if (state.focus) leaveFocus();
  else if (state.selection) select(null);
  else return false;
  return true;
}

function present(next) {
  model = next;
  leaves = [];
  parents = new Map();
  const visit = (node) => {
    if (node.children.length === 0) leaves[node.parts[0]] = node;
    for (const child of node.children) {
      parents.set(child, node);
      visit(child);
    }
  };
  visit(model.tree);
  Object.assign(state, { selection: null, focus: null, hidden: new Set() });
  stage.show(model);
  tree.show(model.tree);
  $('explode').value = 0;
  $('stand').setAttribute('aria-pressed', false);
  // 부품이 하나뿐이면 목록과 분해는 쓸 일이 없다.
  document.body.classList.toggle('single', leaves.length === 1);
  refresh();
}

$('focus').addEventListener('click', () => (state.focus ? leaveFocus() : focus(state.selection)));
$('hide').addEventListener('click', () => setShown(state.selection, isHidden(state.selection)));
$('show-all').addEventListener('click', () => {
  state.hidden.clear();
  refresh();
});
$('explode').addEventListener('input', (e) => stage.explode(Number(e.target.value) / 100));
$('explode').addEventListener('dblclick', (e) => {
  e.target.value = 0;
  stage.explode(0);
});
$('list').addEventListener('click', () => {
  const closed = document.body.classList.toggle('no-list');
  $('list').setAttribute('aria-pressed', !closed);
});
$('stand').addEventListener('click', () => {
  const up = $('stand').getAttribute('aria-pressed') !== 'true';
  $('stand').setAttribute('aria-pressed', up);
  stage.stand(up);
});
for (const button of document.querySelectorAll('[data-view]'))
  button.addEventListener('click', () => stage.frame(state.focus?.parts ?? null, VIEWS[button.dataset.view]));

window.addEventListener('keydown', (e) => {
  if (!model || !(e.ctrlKey || e.metaKey)) return;
  if (e.code === 'Equal' || e.code === 'NumpadAdd') stage.zoom(ZOOM_STEP);
  else if (e.code === 'Minus' || e.code === 'NumpadSubtract') stage.zoom(1 / ZOOM_STEP);
  else if (e.code === 'Digit0' || e.code === 'Numpad0') stage.frame(state.focus?.parts ?? null);
  else return;
  e.preventDefault();
});
forwardKeys({ plainKeys: ['PageUp', 'PageDown'], escape });

// 앱이 테마 색을 --app-* 변수로 넣어 준다. 고른 부품의 색도 그 강조색을 따른다.
const applyAccent = () => stage.setAccent(getComputedStyle(document.documentElement).getPropertyValue('--app-accent').trim());
new MutationObserver(applyAccent).observe(document.documentElement, { attributes: true, attributeFilter: ['style'] });
applyAccent();

let reading = null;
/** 파일을 읽는다. 읽는 데 오래 걸리므로 따로 돌리고, 그사이 다른 파일을 열면 앞의 것은 멈춘다. */
function read(buffer) {
  reading?.cancel();
  return new Promise((resolve, reject) => {
    const worker = new Worker('worker.js');
    const finish = (settle, value) => {
      worker.terminate();
      if (reading?.worker === worker) reading = null;
      settle(value);
    };
    reading = { worker, cancel: () => finish(reject, new Error('다른 파일을 열어서 멈췄어요')) };
    worker.onmessage = ({ data }) => (data.model ? finish(resolve, data.model) : finish(reject, new Error(data.error)));
    worker.onerror = (e) => finish(reject, new Error(e.message));
    worker.postMessage(buffer, [buffer]);
  });
}

serve({
  async load({ url }) {
    const response = await fetch(url);
    if (!response.ok) throw new Error('파일을 읽지 못했어요');
    present(await read(await response.arrayBuffer()));
    return { parts: leaves.length, size: sizeText(model.tree.box) };
  },
});
send({ kind: 'ready' });
