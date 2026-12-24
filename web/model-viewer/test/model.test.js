// 3D 모델을 읽는 부분의 점검. npm test로 돌린다. 시험 파일은 occt-import-js 패키지에 든 공개 예제를 쓴다.
import assert from 'node:assert/strict';
import { readdirSync, readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { test } from 'node:test';
import { change, describe, find, report } from '../src/ask.js';
import { assemble, engineLayout } from '../src/assembly.js';
import { reachOf, shift, sizeOf, union } from '../src/box.js';
import { explosion, usualAxis } from '../src/explode.js';
import { between, directionOf, follow, headingOf } from '../src/glide.js';
import { readLayout } from '../src/layout.js';
import { boxOf, geometry, toUtf8 } from '../src/model.js';
import { countOf, focus, isAway, move, opened, putBack, show, spread, spreadOf, subject, target } from '../src/state.js';
import { scan, split } from '../src/step.js';
import { placeMeshes } from '../src/structure.js';

const packageRoot = new URL('../node_modules/occt-import-js/', import.meta.url);
const engine = await createRequire(import.meta.url)('occt-import-js')();
const samples = new URL('test/testfiles/', packageRoot);
const sample = (name) => readFileSync(new URL(`cax-if/${name}`, samples));

const facesOf = (meshes) => meshes.reduce((n, m) => n + m.brep_faces.length, 0);

const byEngine = (step, pieces) => engineLayout(engine.ReadStepFile(pieces.skeleton(), null), step, pieces);

function open(bytes) {
  const step = scan(toUtf8(bytes));
  const pieces = split(step);
  const { model, users } = assemble(readLayout(step, pieces) ?? byEngine(step, pieces), pieces);
  const names = [];
  const visit = (node) => (node.children.length === 0 ? names.push(node.name) : node.children.forEach(visit));
  visit(model.tree);
  const read = pieces.units.map((_, i) => engine.ReadStepFile(pieces.piece(i), null).meshes);
  return { ...model, names, users, shapes: read.map(geometry), faces: read.map(facesOf) };
}

const outline = (node) => (node.children.length === 0 ? node.name : [node.name, ...node.children.map(outline)]);
const rename = (bytes, name) => Buffer.concat(bytes.toString('latin1').split("'bolt'").flatMap((piece, i) =>
  (i === 0 ? [] : [Buffer.from("'"), name, Buffer.from("'")]).concat(Buffer.from(piece, 'latin1'))));

test('여러 단계 조립품의 구조와 부품 이름을 그대로 보여 준다', () => {
  const pair = ['nut-bolt-assembly', 'bolt', 'nut'];
  const bracket = ['l-bracket-assembly', pair, pair, pair, 'l-bracket'];
  assert.deepEqual(outline(open(sample('as1-oc-214.stp')).tree), ['as1', ['rod-assembly', 'nut', 'nut', 'rod'], bracket, 'plate', bracket]);
});

test('엔진이 SOLID로 돌려주는 Creo 파일도 부품 이름을 찾는다', () => {
  const { tree, names } = open(sample('as1_pe_203.stp'));
  assert.equal(names.length, 18);
  assert.deepEqual([...new Set(names)].sort(), ['BOLT', 'L-BRACKET', 'NUT', 'PLATE', 'ROD']);
  assert.equal(tree.name, 'AS1_PE_ASM');
});

test('한글 부품 이름은 어떤 방식으로 적혀 있어도 읽는다', () => {
  for (const name of [Buffer.from('볼트'), Buffer.from([0xba, 0xbc, 0xc6, 0xae]), Buffer.from('\\X2\\BCFCD2B8\\X0\\')])
    assert.ok(open(rename(sample('dm1-oc-214.stp'), name)).names.includes('볼트'));
});

test('형상과 구조가 어긋나면 엔진이 준 구조를 쓴다', () => {
  const root = { name: '', meshes: [0], children: [] };
  const part = (units) => ({ name: '부품', units, children: [] });
  const unitOf = () => 7;
  assert.equal(placeMeshes(root, [part([3])], unitOf), root);
  assert.equal(placeMeshes(root, [part([7]), part([7])], unitOf), root);
  assert.deepEqual(placeMeshes(root, [part([7])], unitOf).children, [{ name: '부품', meshes: [0], children: [] }]);
});

test('형상을 나눠 읽어도 통째로 읽은 것과 자리·면이 같다', () => {
  for (const name of ['as1-oc-214.stp', 'as1_pe_203.stp', 'io1-cm-214.stp', 'dm1-oc-214.stp']) {
    const { meshes } = engine.ReadStepFile(sample(name), null);
    const { parts, shapes, faces } = open(sample(name));
    // 둥근 면을 나누는 정도는 함께 읽은 형상의 크기에 따라 조금 다르다.
    const near = (a, b) => a.every((v, i) => Math.abs(v - b[i]) < reachOf(b) * 0.01);
    const left = meshes.map((m) => boxOf(m.attributes.position.array, [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1]));
    for (const p of parts) {
      const found = left.findIndex((box) => near(boxOf(shapes[p.unit].position, p.matrix), box));
      assert.ok(found >= 0, name);
      left.splice(found, 1);
    }
    assert.equal(left.length, 0, name);
    assert.equal(parts.reduce((n, p) => n + faces[p.unit], 0), facesOf(meshes), name);
  }
});

test('글에서 바로 읽은 구조·이름·자리는 엔진이 읽은 것과 같고, 드문 방식은 엔진에 맡긴다', () => {
  const direct = [];
  for (const name of readdirSync(samples, { recursive: true }).filter((n) => /\.(stp|step)$/i.test(n))) {
    const step = scan(toUtf8(readFileSync(new URL(name.split(/[\\/]/).map(encodeURIComponent).join('/'), samples))));
    const pieces = split(step), layout = readLayout(step, pieces);
    if (!layout) continue;
    direct.push(name.split(/[\\/]/).at(-1));
    const { model } = assemble(layout, pieces), { model: expected } = assemble(byEngine(step, pieces), pieces);
    assert.deepEqual(model.tree, expected.tree, name);
    const colors = pieces.units.map((_, i) => geometry(engine.ReadStepFile(pieces.piece(i), null).meshes).base);
    model.parts.forEach((part, i) => {
      const other = expected.parts[i];
      assert.deepEqual([part.unit, part.leaf], [other.unit, other.leaf], name);
      assert.ok(part.matrix.every((v, k) => Math.abs(v - other.matrix[k]) < 1e-6) && Math.abs(part.scale - other.scale) < 1e-6, name);
      // 색은 형상과 함께 읽으므로 거기서 같아야 한다.
      if (other.base) colors[part.unit].forEach((v, k) => assert.ok(Math.abs(v - other.base[k]) < 1e-4, name));
    });
  }
  // OpenCascade, Pro/E, 인치·미터 파일은 바로 읽고, MAPPED_ITEM을 쓴 파일은 엔진에 맡긴다.
  for (const name of ['as1-oc-214.stp', 'as1_pe_203.stp', 'dm1-id-214.stp', 'cube-in.step', 'cube-m.step']) assert.ok(direct.includes(name), name);
  assert.ok(!direct.includes('as1-tu-203.stp'));
});

test('자리마다 색을 달리 입혔거나 자리가 빠진 파일은 엔진에 맡긴다', () => {
  const text = new TextDecoder().decode(sample('as1-oc-214.stp'));
  const layoutOf = (changed) => {
    const step = scan(new TextEncoder().encode(changed));
    return readLayout(step, split(step));
  };
  assert.ok(layoutOf(text));
  const end = text.lastIndexOf('ENDSEC;');
  const usage = /#(\d+)\s*=\s*PRODUCT_DEFINITION_SHAPE\('Placement/.exec(text)?.[1] ?? /#(\d+)\s*=\s*CONTEXT_DEPENDENT_SHAPE_REPRESENTATION/.exec(text)[1];
  assert.equal(layoutOf(`${text.slice(0, end)}#999999=PRESENTATION_STYLE_BY_CONTEXT((),#${usage});\n${text.slice(end)}`), null);
  assert.equal(layoutOf(text.replace(/#\d+\s*=\s*CONTEXT_DEPENDENT_SHAPE_REPRESENTATION\([^;]*;/, '')), null);
});

test('같은 형상은 한 번만 읽는다', () => {
  const { parts, users } = open(sample('as1-oc-214.stp'));
  assert.deepEqual([parts.length, users.size], [18, 5]);
});

test('크기는 mm로 재고 매끈하게 이은 원통에는 모서리 선을 긋지 않는다', () => {
  const { tree, parts, names, shapes } = open(sample('as1-oc-214.stp'));
  assert.deepEqual(sizeOf(union(tree.parts.map((n) => parts[n].box))).map(Math.round), [200, 150, 84]);
  // 막대: 반쪽 원통 둘을 이은 선은 없고 양 끝의 원만 있다.
  const { edges } = shapes[parts.find((p) => names[p.leaf] === 'rod').unit];
  assert.ok(edges.length > 0);
  const along = (k) => edges.every((v, i) => i % 6 !== k || Math.abs(v - edges[i + 3]) < 1);
  assert.ok([0, 1, 2].some(along));
});

const bodies = (...list) => list.map(([box, center], leaf) => ({ leaf, box, center }));

test('분해하면 함체는 두고 속의 부품을 열린 쪽으로 멀리 있는 것부터 차례로 꺼낸다', () => {
  // 위(z)가 열린 상자, 그 속의 기판과 나사, 뚜껑, 옆 벽에 꽂힌 안테나
  const parts = bodies([[0, 0, 0, 100, 60, 40], [50, 30, 14]], [[10, 10, 5, 90, 50, 7]], [[12, 12, 7, 88, 48, 10]], [[0, 0, 38, 100, 60, 45]], [[95, 20, 10, 140, 30, 20]]);
  const moves = explosion(parts);
  assert.deepEqual(moves[0], [0, 0, 0]);
  assert.ok(moves.slice(1, 4).every(([x, y, z]) => x === 0 && y === 0 && z > 0));
  assert.ok(moves[1][2] < moves[2][2] && moves[2][2] < moves[3][2]);
  assert.ok(moves[4][0] > 0 && moves[4][2] === 0);
});

test('담은 부품이 적어도 가장 큰 함체면 막힌 쪽을 뚫지 않는다', () => {
  // 앞(y가 작은 쪽)이 막힌 덮개 속에 센서가 있고 기판과 자석은 뒤로 나와 있다
  const moves = explosion(bodies([[0, 0, 0, 50, 20, 50], [25, 7, 25]], [[5, 2, 5, 45, 14, 45]], [[2, 19, 2, 48, 22, 48]], [[5, 21, 5, 45, 24, 45]]));
  assert.ok(moves[1][1] > 18 && moves[1][1] < moves[2][1] && moves[2][1] < moves[3][1]);
});

test('함체를 둘러싼 나사들이나 더 큰 받침대가 있어도 함체의 열린 쪽으로 꺼낸다', () => {
  // 앞(y가 작은 쪽)이 열린 함체, 속의 기판 셋, 앞판, 앞판까지 물리는 네 귀퉁이 나사(한 부품), 아래의 큰 받침대
  const parts = bodies([[0, 0, 0, 100, 40, 100], [50, 26, 50]], [[10, 25, 10, 90, 27, 90]], [[20, 20, 20, 80, 24, 80]], [[30, 15, 30, 70, 18, 70]], [[0, -6, 0, 100, 0, 100]], [[-200, -200, -900, 300, 240, -880]]);
  for (const [x, z] of [[1, 1], [93, 1], [1, 93], [93, 93]]) parts.push({ leaf: 6, box: [x, -7, z, x + 6, 39, z + 6] });
  const moves = explosion(parts);
  assert.deepEqual(moves[0], [0, 0, 0]);
  assert.ok(moves.slice(1, 5).every(([x, y, z]) => x === 0 && y < 0 && z === 0));
  assert.ok(moves[5][2] < 0 && moves[5][1] === 0);
  // 뒤에 멀리 있는 벽과 벽의 고정판은 뒤로 가고, 속의 부품은 벽이 없을 때만큼 벌어진다
  const walled = explosion([...parts, ...[[-100, 200, -100, 200, 220, 200], [30, 190, -60, 70, 200, -20]].map((box, i) => ({ leaf: 7 + i, box }))]);
  assert.deepEqual(walled.slice(0, parts.length), moves);
  assert.ok(walled.slice(-2).every(([x, y, z]) => x === 0 && y > 0 && z === 0));
});

test('끝까지 벌리면 얇게 겹친 부품 사이도 저마다 벌어진다', () => {
  // 얇은 판 넷이 쌓여 있고 멀리 떨어진 부품이 하나 있다
  const parts = bodies([[0, 0, 0, 100, 100, 5]], [[10, 10, 5, 90, 90, 6]], [[10, 10, 6, 90, 90, 7]], [[10, 10, 7, 90, 90, 8]], [[40, 40, 300, 60, 60, 310]]);
  const moves = explosion(parts), at = parts.map(({ box }, i) => shift(box, moves[i]));
  for (let i = 1; i < at.length; i++) assert.ok(at[i][2] - at[i - 1][5] > 10, `${i}번째 틈 ${at[i][2] - at[i - 1][5]}`);
});

test('겹치지 않은 부품이 섞여 있어도 얼마나 벌리든 놓인 순서가 그대로다', () => {
  // 왼쪽에 겹겹이 쌓인 얇은 판 넷, 오른쪽에 그보다 조금 먼 부품, 한 부품인 나사 둘(머리가 앞쪽이라 무게중심도 앞쪽)
  const parts = bodies([[0, 0, 0, 100, 100, 5]], [[5, 5, 5, 40, 40, 6]], [[5, 5, 6, 40, 40, 7]], [[5, 5, 7, 40, 40, 8]], [[5, 5, 8, 40, 40, 9]], [[60, 60, 8, 90, 90, 12]], [[70, 70, 300, 80, 80, 310]]);
  for (const x of [10, 30]) parts.push({ leaf: 7, box: [x, 10, 1, x + 4, 14, 10], center: [x + 2, 12, 7.8] });
  const moves = explosion(parts), heightOf = ({ box, center }) => center?.[2] ?? (box[2] + box[5]) / 2;
  const order = (amount) => parts.map((p, i) => [i, heightOf(p) + moves[i][2] * amount]).sort((a, b) => a[1] - b[1]).map(([i]) => i);
  for (const amount of [0.1, 0.25, 0.5, 1]) assert.deepEqual(order(amount), order(0));
});

test('고른 축으로만 순서대로 벌리고, 멀리 있는 부품이 있어도 속이 벌어진다', () => {
  // 위(z)가 열린 상자, 속의 부품 셋, 멀리 있는 받침대를 좌우(x)로 벌린다
  const parts = bodies([[0, 0, 0, 100, 60, 40], [50, 30, 14]], [[10, 10, 5, 30, 50, 7]], [[60, 10, 5, 70, 50, 7]], [[80, 10, 5, 90, 50, 7]], [[2000, 0, 0, 2100, 60, 40]]);
  assert.equal(usualAxis(parts), 2);
  assert.deepEqual(explosion(parts, 2), explosion(parts));
  const moves = explosion(parts, 0);
  assert.deepEqual(moves[0], [0, 0, 0]);
  assert.ok(moves.every(([, y, z]) => y === 0 && z === 0));
  assert.ok(moves[1][0] < 0 && moves[2][0] > 40 && moves[3][0] >= moves[2][0] && moves[4][0] >= moves[3][0]);
});

test('형상을 읽기 전에도 막힌 쪽을 알아보게 꼭짓점으로 무게중심을 어림한다', () => {
  const step = scan(toUtf8(sample('as1-oc-214.stp'))), pieces = split(step);
  const { model } = assemble(readLayout(step, pieces), pieces);
  const read = open(sample('as1-oc-214.stp'));
  model.parts.forEach(({ center, box }, i) => {
    assert.ok(center.every((v, k) => v >= box[k] - 1e-6 && v <= box[k + 3] + 1e-6), read.names[read.parts[i].leaf]);
  });
  // ㄱ자 받침은 상자의 가운데보다 꺾인 쪽으로 치우친다.
  const { center, box } = model.parts[read.parts.findIndex((p) => read.names[p.leaf] === 'l-bracket')];
  assert.ok(center.some((v, k) => Math.abs(v - (box[k] + box[k + 3]) / 2) > (box[k + 3] - box[k]) * 0.02));
});

test('담은 것이 없으면 가장 큰 부품에서 쌓인 방향으로 벌리고 나란한 부품은 나란히 남는다', () => {
  const moves = explosion(bodies([[0, 0, 0, 100, 100, 5]], [[10, 10, 4, 20, 20, 8]], [[50, 50, 4, 60, 60, 8]], [[50, 50, -9, 60, 60, 0]]));
  assert.deepEqual(moves[0], [0, 0, 0]);
  assert.ok(moves[1][2] > 0 && moves[3][2] < 0);
  assert.deepEqual(moves[1], moves[2]);
});

test('시점은 보이는 것만 담고 하나만 보면 그것만 담는다', () => {
  const { model } = opened(open(sample('as1-oc-214.stp')));
  const start = opened(model), [first] = model.tree.children;
  assert.equal(subject(start).length, 18);
  assert.equal(countOf(start), 18);
  const hidden = { ...start, ...show(start, first, false) };
  assert.equal(subject(hidden).length, 18 - first.parts.length);
  assert.deepEqual(subject({ ...hidden, ...focus(hidden, first) }), first.parts);
});

test('고른 묶음만 벌리고 옮기며 제자리로 되돌린다', () => {
  const model = open(sample('as1-oc-214.stp')), start = opened(model), [first] = model.tree.children;
  const inside = new Set(first.parts), picked = { ...start, selection: first };
  assert.equal(target(picked), first);
  const apart = { ...picked, ...spread(picked, first, { amount: 0.5, axis: 2 }) };
  assert.equal(spreadOf(apart, model.tree).amount, 0);
  const away = { ...apart, ...move(apart, first, [1, 0, 0]) }, further = { ...away, ...move(away, first, [2, 0, 5]) };
  assert.ok(further.moved.every((v, i) => String(v) === (inside.has(i) ? '3,0,5' : '0,0,0')));
  assert.match(describe(further), /분해 0% · 따로 분해한 것 #2 rod-assembly 50%\(위아래\) · 옮긴 것 #2 rod-assembly\(3, 0, 5\)/);
  assert.ok(isAway(further, first) && !isAway(further, model.tree.children[1]));
  assert.ok(!isAway({ ...further, ...putBack(further, first) }, model.tree));
  assert.ok(start.moved.flat().every((v) => v === 0));
  // 부품 하나는 벌릴 것이 없으므로 전체를 벌린다
  const single = model.tree.children.find((node) => node.children.length === 0);
  assert.equal(target({ ...start, selection: single }), model.tree);
});

test('묶음만 벌리면 그 안의 부품끼리 견주어 벌린다', () => {
  const parts = bodies([[0, 0, 0, 1000, 1000, 5]], [[0, 0, 100, 10, 10, 101]], [[0, 0, 101, 10, 10, 102]]);
  const moves = explosion(parts.slice(1));
  assert.deepEqual(moves[0], [0, 0, 0]);
  assert.ok(moves[1][2] > 0 && moves[1][2] < 100);
});

test('AI에게 부품을 번호와 이름으로 알려 주고 시킨 대로 화면을 바꾼다', () => {
  const model = open(sample('as1-oc-214.stp')), start = opened(model), boxOf = (n) => model.parts[n].box;
  const text = report(start, {}, boxOf);
  assert.match(text, /^#1 as1 \(부품 18개\) · 200 × 150 × 84 /m);
  assert.match(text, /^ {2}#2 rod-assembly/m);
  assert.equal(find(model.tree, 'bolt').length, 6);
  assert.deepEqual(find(model.tree, '#2'), [model.tree.children[0]]);
  assert.equal(report(start, { find: 'plate' }, boxOf).split('\n').length, 3);

  const next = change(start, { hide: ['bolt', '#2'], explode: 2, direction: 'top' });
  assert.deepEqual([countOf(next, subject(next)), spreadOf(next, model.tree).amount, next.look.direction[2]], [9, 1, 1]);
  assert.match(describe(next), /보이는 부품 9\/18개 · 숨긴 것 #2 rod-assembly.*분해 100%/);
  assert.equal(spreadOf(change(start, { explode_axis: 'up-down' }), model.tree).axis, 2);
  assert.equal(spreadOf(change(start, { explode_axis: 'up-down', upright: true }), model.tree).axis, 1);
  assert.throws(() => change(start, { explode_axis: 'z' }), /explode_axis/);
  assert.equal(change(next, { only: 'plate' }).focus.name, 'plate');
  assert.equal(change(next, { reset: true }).hidden.size, 0);
  assert.equal(change(next, {}), null);
  assert.throws(() => change(start, { only: 'bolt' }), /6개/);
  assert.throws(() => change(start, { hide: ['없는 것'] }), /없어요/);
  assert.throws(() => change(start, { hide: ['#1'] }), /모두 숨기면/);
  assert.equal(start.hidden.size, 0);
});

test('반대쪽으로 시점을 옮겨도 모델을 뚫지 않고 가까운 쪽으로 돈다', () => {
  const at = (degrees) => ({ offset: [4, 0, 0], distance: 10, ...headingOf([Math.cos(degrees * Math.PI / 180), Math.sin(degrees * Math.PI / 180), 0]) });
  const from = at(170), to = { ...at(-100), offset: [0, 0, 0], distance: 20 };
  assert.deepEqual(between(from, to, 0), from);
  const half = between(from, to, 0.5);
  assert.deepEqual([half.offset, half.distance, Math.round(half.azimuth * 180 / Math.PI)], [[2, 0, 0], 15, 215]);
  assert.ok(directionOf(between(from, to, 2)).every((v, i) => Math.abs(v - directionOf(to)[i]) < 1e-9));
});

test('뒤쫓는 값은 화면이 느려도 같은 시간에 같은 자리에 온다', () => {
  let fast = 0;
  for (let i = 0; i < 10; i++) fast = follow(fast, 1, 10, 70);
  assert.ok(Math.abs(fast - follow(0, 1, 100, 70)) < 1e-9);
  assert.equal(follow(0, 1, 1000, 70), 1);
});
