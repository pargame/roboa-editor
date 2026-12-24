// 3D 모델 보기. 앱(WebEditorView)이 load로 파일 주소를 주면 구조를 먼저 읽어 띄우고, 형상은 읽는 대로 채운다.
import { forwardKeys, send, serve } from '../../shared/host.js';
import { change, describe as tell, numberOf, report } from './ask.js';
import { reachOf, sizeOf, union } from './box.js';
import { commands, placeCommands } from './commands.js';
import { createGizmo } from './gizmo.js';
import { headings } from './glide.js';
import { createStage } from './scene.js';
import { back, countOf, createView, focus, move, opened, select, spread, spreadOf, subject, target } from './state.js';
import { createTree } from './tree.js';

const $ = (id) => document.getElementById(id);
const ZOOM_STEP = 1.25;
// 담을 부품의 크기가 이만큼 달라지면 시점을 다시 맞춘다.
const NOTICE = 0.02;
// 막대와 화면 끝 사이
const EDGE = 16;
// 포인터와 부품 이름 사이
const TIP_GAP = 14;
// AI에게 보내는 그림의 긴 변(픽셀)
const PICTURE = 1280;
const PICTURE_MAX = 2048;

const view = createView();
// 부품(children 없는 마디)들. 순번은 parts의 leaf와 같다.
let leaves = [];
const leafOf = (number) => leaves[view.state.model.parts[number].leaf];
// 모델의 축 쪽에서 본다. 세워 보는 모델은 Y가 위로 돌아가 있다. 똑바로 위아래에서는 앞이 아래로 가게 조금 비킨다.
const gizmo = createGizmo($('gizmo'), (axis) => {
  const [x, y, z] = [0, 1, 2].map((k) => (k === axis ? 1 : 0));
  const [across, deep, high] = view.state.up ? [x, -z, y] : [x, y, z];
  view.change({ look: { direction: [across, high ? headings.top[1] : deep, high] } });
});
const stage = createStage($('canvas'), {
  onPick: (number) => view.state && view.change(select(view.state, number === null ? null : leafOf(number))),
  onHover: point,
  onTurn: gizmo,
  onMove: (step) => view.change(move(view.state, view.state.selection, step)),
  onFocus: (number) => number !== null && view.change(focus(view.state, leafOf(number))),
});

view.watch(stage.paint);
createTree($('tree'), view);
placeCommands(view);
view.watch(guide);
view.watch(describe);

/** 포인터가 올라간 부품을 알리고, 이름을 포인터 옆에 띄운다. 화면 끝에서는 반대쪽에 띄운다. */
function point(number, at) {
  if (!view.state) return;
  const node = number === null ? null : leafOf(number);
  if (node !== view.state.hover) view.change({ hover: node });
  const tip = $('tip'), canvas = $('canvas');
  canvas.style.cursor = node ? 'pointer' : '';
  tip.hidden = !node;
  if (!node) return;
  tip.textContent = node.name;
  const area = canvas.getBoundingClientRect(), x = at.clientX - area.left, y = at.clientY - area.top;
  const left = x + TIP_GAP + tip.offsetWidth > area.width ? x - TIP_GAP - tip.offsetWidth : x + TIP_GAP;
  const top = y + TIP_GAP + tip.offsetHeight > area.height ? y - TIP_GAP - tip.offsetHeight : y + TIP_GAP;
  tip.style.transform = `translate(${Math.max(left, 0)}px, ${Math.max(top, 0)}px)`;
}

const boxOf = (numbers) => union(numbers.map(stage.boxOf));

/** 시점 안내. 담을 것이 달라졌거나 다시 맞추라고 했을 때 옮겨 간다. 기능마다 시점을 따로 부르지 않는다. */
let seen = null;
function guide(state, before) {
  const numbers = subject(state);
  if (numbers.length === 0) return;
  const box = boxOf(numbers);
  const asked = state.look !== before?.look, fresh = state.model !== before?.model;
  const differs = !seen || box.some((v, i) => Math.abs(v - seen[i]) > reachOf(seen) * NOTICE);
  if (!asked && !differs) return;
  seen = box;
  stage.frame(numbers, asked ? state.look.direction : null, fresh ? 0 : undefined);
}

const length = (v) => v.toLocaleString('ko-KR', { maximumFractionDigits: v < 10 ? 2 : 1 });
const sizeText = (numbers) => `${sizeOf(boxOf(numbers)).map(length).join(' × ')} mm`;

function describe(state) {
  const node = state.selection;
  $('card').hidden = !node;
  $('hint').hidden = node !== null;
  $('amount').value = spreadOf(state, target(state)).amount * 100;
  // 부품이 하나뿐이면 목록과 분해는 쓸 일이 없다.
  document.body.classList.toggle('single', leaves.length === 1);
  if (!node) return;
  $('name').textContent = node.name;
  const same = node.children.length > 0 ? 0 : leaves.filter((leaf) => leaf.name === node.name).length;
  $('detail').textContent = [
    node.children.length > 0 && `부품 ${countOf(state, node.parts)}개`, sizeText(node.parts), same > 1 && `같은 이름 ${same}개`,
  ].filter(Boolean).join('  ·  ');
}

$('amount').addEventListener('input', (e) => view.change(spread(view.state, target(view.state), { amount: Number(e.target.value) / 100 })));
$('find').addEventListener('input', (e) => view.change({ query: e.target.value }));
$('list').addEventListener('click', () => {
  const closed = document.body.classList.toggle('no-list');
  $('list').setAttribute('aria-pressed', !closed);
});

window.addEventListener('keydown', (e) => {
  if (!view.state || !(e.ctrlKey || e.metaKey)) return;
  const command = commands.find((c) => c.keys?.includes(e.code));
  if (e.code === 'Equal' || e.code === 'NumpadAdd') stage.zoom(ZOOM_STEP);
  else if (e.code === 'Minus' || e.code === 'NumpadSubtract') stage.zoom(1 / ZOOM_STEP);
  else if (command) view.change(command.run(view.state));
  else return;
  e.preventDefault();
});
forwardKeys({
  plainKeys: ['PageUp', 'PageDown'],
  escape() {
    if (document.activeElement === $('find') && $('find').value) {
      $('find').value = '';
      view.change({ query: '' });
      return true;
    }
    const patch = view.state && back(view.state);
    if (patch) view.change(patch);
    return Boolean(patch);
  },
});

// 위아래 막대에 가리지 않는 자리에 모델을 둔다.
const fitting = new ResizeObserver(() => {
  const { clientWidth: width, clientHeight: height } = $('canvas').parentElement;
  document.documentElement.style.setProperty('--bar-height', `${$('bar').offsetHeight}px`);
  if (width > 1 && height > 1) stage.resize(width, height, $('views').offsetHeight + EDGE, $('bar').offsetHeight + EDGE);
});
for (const area of [$('canvas').parentElement, $('bar')]) fitting.observe(area);

const colorOf = (name) => getComputedStyle(document.documentElement).getPropertyValue(name).trim();
// 앱이 테마 색을 --app-* 변수로 넣어 준다. 고른 부품의 색도 그 강조색을 따른다.
const applyColors = () => stage.setColors(colorOf('--app-accent'), ['--axis-x', '--axis-y', '--axis-z'].map(colorOf));
new MutationObserver(applyColors).observe(document.documentElement, { attributes: true, attributeFilter: ['style'] });
applyColors();

const startReader = () => new Worker('reader.js');
// 엔진을 켜는 데 시간이 걸리므로 파일이 오기 전에 미리 켠다.
let spare = startReader();
let reading = null;

/** 파일을 읽는다. shown은 구조가 떴을 때, done은 형상까지 다 읽었을 때 끝난다. 그사이 다른 파일을 열면 앞의 것은 멈춘다. */
function read(buffer) {
  reading?.cancel();
  const worker = spare ?? startReader();
  spare = null;
  const shown = Promise.withResolvers(), done = Promise.withResolvers();
  // 구조에서 이미 실패를 알렸으면 형상 쪽은 따로 알리지 않는다.
  done.promise.catch(() => {});
  const stop = (error) => {
    worker.terminate();
    if (reading?.worker === worker) reading = null;
    $('progress').hidden = true;
    if (error) for (const { reject } of [shown, done]) reject(error);
    else done.resolve();
  };
  reading = { worker, cancel: () => stop(new Error('다른 파일을 열어서 멈췄어요')) };
  let total = 0, count = 0, drawn = 0;
  worker.onmessage = ({ data }) => {
    if (data.error) return stop(new Error(data.error));
    if (data.model) {
      total = data.total;
      present(data.model);
      shown.resolve();
    } else if (data.done) {
      if (drawn === 0) return stop(new Error('부품의 형상을 읽지 못했어요'));
      view.change(stage.measure());
      return stop();
    } else {
      count++;
      if (data.shape) {
        drawn++;
        stage.add(data.shape, data.placed);
        stage.paint(view.state);
      }
    }
    $('progress').hidden = false;
    $('progress').firstElementChild.style.width = `${(count / total) * 100}%`;
    $('progress').lastElementChild.textContent = `부품 읽는 중 ${count} / ${total}`;
  };
  worker.onerror = (e) => stop(new Error(e.message));
  worker.postMessage(buffer, [buffer]);
  return { shown: shown.promise, done: done.promise };
}

function present(model) {
  leaves = [];
  const visit = (node) => {
    if (node.children.length === 0) leaves[model.parts[node.parts[0]].leaf] = node;
    node.children.forEach(visit);
  };
  visit(model.tree);
  $('find').value = '';
  view.change({ ...opened(model), ...stage.open(model) });
  sent = null;
}

// AI에게 마지막으로 보낸 그림. AI가 짚은 자리를 화면의 자리로 바꾸는 데 쓴다.
let sent = null;
const sceneNow = () => ({ told: tell(view.state), spreads: view.state.spreads, moved: view.state.moved, viewpoint: stage.viewpoint() });
// 가만히 있어도 시점을 다시 셈하면 끝자리가 달라지므로 조금은 봐준다.
const sameScene = (a, b) => ['told', 'spreads', 'moved'].every((key) => a[key] === b[key]) && a.viewpoint.every((v, i) => Math.abs(v - b.viewpoint[i]) <= Math.max(Math.abs(v), 1) * 1e-3);
async function settled() {
  if (!view.state) throw new Error('아직 연 모델이 없어요');
  await finishing;
  return view.state;
}

let finishing = null;
serve({
  async load({ url }) {
    const response = await fetch(url);
    if (!response.ok) throw new Error('파일을 읽지 못했어요');
    const { shown, done } = read(await response.arrayBuffer());
    finishing = done;
    await shown;
    return { parts: countOf(view.state) };
  },
  async finish() {
    await finishing;
    return { size: sizeText(view.state.model.tree.parts) };
  },
  /** 부품을 글로. x·y를 주면 마지막으로 보낸 그림의 그 자리에 있는 부품만 알려 준다. */
  async read(args) {
    const state = await settled();
    if (typeof args.x !== 'number' || typeof args.y !== 'number') return report(state, args, stage.boxOf);
    if (!sent || !sameScene(sent.scene, sceneNow())) throw new Error('그림을 보낸 뒤로 화면이 바뀌었어요. view_model로 다시 보고 짚어 주세요');
    const number = stage.hitAt(args.x / sent.width, args.y / sent.height);
    return number === null ? '그 자리에는 부품이 없어요' : report(state, { part: numberOf(state.model.tree, leafOf(number)) }, stage.boxOf);
  },
  /** 시킨 대로 화면을 바꾸고 그 모습을 그림으로. 시킨 것이 없으면 지금 보는 그대로 뜬다. */
  async look(args) {
    const patch = change(await settled(), args);
    if (patch) view.change(patch);
    const side = Math.min(Math.max(args.max_size ?? PICTURE, 256), PICTURE_MAX);
    const { data, width, height } = stage.picture(side, colorOf('--app-stage'));
    sent = { scene: sceneNow(), width, height };
    return { text: `${tell(view.state)}\n그림 ${width}×${height}`, image: data };
  },
});
send({ kind: 'ready' });
