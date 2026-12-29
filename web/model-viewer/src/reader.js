// 3D 모델 파일을 읽는 일꾼. 먼저 조립 구조와 부품의 자리를 보내고, 형상은 읽는 대로 보낸다. STEP의 형상은 엔진 여럿에 나눠 맡긴다.
import { assemble, engineLayout } from './assembly.js';
import { readLayout } from './layout.js';
import { boxOf, geometry, paint, place, toUtf8 } from './model.js';
import { scan, split } from './step.js';
import { isZip, readThreeMf } from './threemf.js';

const ENGINES = Math.min(Math.max((navigator.hardwareConcurrency ?? 4) - 2, 2), 8);

// 파일을 받는 동안 엔진을 미리 켜 둔다.
const engines = Array.from({ length: ENGINES }, () => new Worker('engine.js'));
const ready = WebAssembly.compileStreaming(fetch('occt/occt-import-js.wasm'))
  .then((module) => engines.forEach((engine) => engine.postMessage({ module })));
// 엔진을 못 켜면 파일을 읽을 때 알린다.
ready.catch(() => {});

const ask = (engine, message) => new Promise((resolve, reject) => {
  engine.onmessage = ({ data }) => resolve(data);
  engine.onerror = (e) => reject(new Error(e.message));
  engine.postMessage(message, [message.bytes.buffer]);
});

/** 조립 구조를 보낸다. */
function present({ model, users }) {
  postMessage({ model, total: users.size });
}

/** 다 읽은 형상을 그 형상이 놓인 부품들(numbers)의 것으로 보낸다. */
function show(model, numbers, shape) {
  if (!shape || shape.index.length === 0) return postMessage({ skipped: numbers });
  // 같은 형상이라도 놓인 자리마다 색이 다를 수 있다.
  const colors = new Map();
  const placed = numbers.map((number) => {
    const { matrix, base } = model.parts[number];
    const key = String(base ?? shape.base);
    if (!colors.has(key)) colors.set(key, paint(shape.color, base ?? shape.base));
    return { number, box: boxOf(shape.position, matrix), center: place(shape.center, matrix), color: key };
  });
  const { position, normal, index, edges } = shape;
  postMessage({ shape: { position, normal, index, edges, colors }, placed },
    [position, normal, index, edges, ...colors.values()].filter(Boolean).map((a) => a.buffer));
}

async function read(buffer) {
  const bytes = new Uint8Array(buffer);
  if (isZip(bytes)) readZip(bytes);
  else await readStep(bytes);
  postMessage({ done: true });
}

function readZip(bytes) {
  const { layout, pieces } = readThreeMf(bytes);
  const { model, users } = assemble(layout, pieces);
  if (!model) throw new Error('3MF에 모양이 없어요(출력 명령만 든 파일일 수 있어요)');
  present({ model, users });
  for (const [unit, numbers] of users) show(model, numbers, pieces.shape(unit));
}

async function readStep(bytes) {
  const step = scan(toUtf8(bytes));
  const pieces = split(step);
  const direct = readLayout(step, pieces);
  let assembled = null;
  const arrange = (layout) => {
    assembled = { ...assemble(layout, pieces), whole: layout.whole ?? [] };
    if (!assembled.model) throw new Error('파일에 보여 줄 부품이 없어요. 부품을 다른 파일로 나눠 둔 조립 파일이면 한 파일로 합쳐 내보내 주세요');
    present(assembled);
  };
  // 글에서 자리를 다 읽었으면 엔진을 기다리지 않고 부품 목록부터 띄운다.
  if (direct) arrange(direct);
  await ready;

  // 자리를 엔진으로 읽는 동안에도 다른 엔진은 큰 형상부터 읽기 시작한다.
  const early = new Map();
  let take = (unit, shape) => early.set(unit, shape);
  const queue = pieces.units.map((_, i) => i).sort((a, b) => pieces.weight(b) - pieces.weight(a));
  const work = async (engine) => {
    while (queue.length > 0) {
      const unit = queue.shift();
      const { shape } = await ask(engine, { bytes: pieces.piece(unit) });
      take(unit, shape ?? null);
    }
  };
  const [first, ...others] = engines;
  const readSkeleton = async () => {
    const { result, failed } = await ask(first, { bytes: pieces.skeleton(), whole: true });
    if (failed) throw new Error('파일이 너무 크거나 복잡해서 읽지 못했어요');
    if (!result.success) throw new Error('3D 모델로 읽을 수 없어요. 파일이 깨졌거나 다른 형식이에요');
    arrange(engineLayout(result, step, pieces));
  };
  const working = others.map(work);
  if (!direct) await readSkeleton();
  working.push(work(first));

  const { model, users, whole } = assembled;
  take = (unit, shape) => users.has(unit) && show(model, users.get(unit), shape);
  for (const [unit, shape] of early) take(unit, shape);
  for (const [unit, mesh] of whole) take(unit, geometry([mesh]));
  await Promise.all(working);
}

onmessage = ({ data }) => read(data).catch((error) => postMessage({ error: error.message }));
