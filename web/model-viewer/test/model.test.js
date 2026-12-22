// 3D 모델을 읽는 부분의 점검. npm test로 돌린다. 시험 파일은 occt-import-js 패키지에 든 공개 예제를 쓴다.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { test } from 'node:test';
import { assemble } from '../src/assembly.js';
import { reachOf, sizeOf, union } from '../src/box.js';
import { exploded, explosion } from '../src/explode.js';
import { between, directionOf, follow, headingOf } from '../src/glide.js';
import { boxOf, geometry, toUtf8 } from '../src/model.js';
import { choose, countOf, focus, hasCase, isFaded, lacking, offered, opened, show, subject } from '../src/state.js';
import { scan, split } from '../src/step.js';
import { placeMeshes } from '../src/structure.js';

const packageRoot = new URL('../node_modules/occt-import-js/', import.meta.url);
const engine = await createRequire(import.meta.url)('occt-import-js')();
const sample = (name) => readFileSync(new URL(`test/testfiles/cax-if/${name}`, packageRoot));

const facesOf = (meshes) => meshes.reduce((n, m) => n + m.brep_faces.length, 0);

function open(bytes) {
  const step = scan(toUtf8(bytes));
  const pieces = split(step);
  const { model, users } = assemble(engine.ReadStepFile(pieces.skeleton(), null), step, pieces);
  const names = [];
  const visit = (node) => (node.children.length === 0 ? names.push(node.name) : node.children.forEach(visit));
  visit(model.tree);
  const read = pieces.units.map((_, i) => engine.ReadStepFile(pieces.piece(i), null).meshes);
  return { ...model, names, users, shapes: read.map(geometry), faces: read.map(facesOf) };
}

/** 이름이 name인 제품마다 속성을 적어 넣은 파일. */
function describe(bytes, traits) {
  const step = scan(bytes);
  let next = Math.max(...step.ids) + 1;
  const context = step.ids[step.refs(step.refs(step.of('SHAPE_DEFINITION_REPRESENTATION')[0])[1]).at(-1)];
  const lines = [];
  for (const [name, key, value] of traits)
    for (const n of step.of('PRODUCT_DEFINITION')) {
      const product = step.refs(step.refs(n)[0]).find((r) => step.kinds[r] === 'PRODUCT');
      if (!step.body(product).includes(`'${name}'`)) continue;
      const [a, b, c, d] = [next++, next++, next++, next++];
      lines.push(`#${a}=PROPERTY_DEFINITION('roboa:${key}','',#${step.ids[n]});`, `#${b}=DESCRIPTIVE_REPRESENTATION_ITEM('roboa:${key}','${value}');`,
        `#${c}=REPRESENTATION('roboa:${key}',(#${b}),#${context});`, `#${d}=PROPERTY_DEFINITION_REPRESENTATION(#${a},#${c});`);
    }
  const text = bytes.toString('latin1'), end = text.lastIndexOf('ENDSEC;');
  return Buffer.from(`${text.slice(0, end)}${lines.join('\n')}\n${text.slice(end)}`);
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
  const part = (units) => ({ name: '부품', units, traits: {}, children: [] });
  const unitOf = () => 7;
  assert.equal(placeMeshes(root, [part([3])], unitOf), root);
  assert.equal(placeMeshes(root, [part([7]), part([7])], unitOf), root);
  assert.deepEqual(placeMeshes(root, [part([7])], unitOf).children, [{ name: '부품', traits: {}, meshes: [0], children: [] }]);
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

test('분해하면 쌓인 부품은 떨어지고 나란한 부품은 나란히 남는다', () => {
  const leaf = (n) => ({ parts: [n], children: [] });
  const parts = [[0, 0, 0, 100, 100, 5], [10, 10, 4, 20, 20, 8], [50, 50, 4, 60, 60, 8]].map((box) => ({ box }));
  const moves = explosion({ parts: [0, 1, 2], children: [0, 1, 2].map(leaf) }, parts);
  const boxes = parts.map((p, i) => exploded(p.box, moves[i], 1));
  assert.deepEqual(boxes[0], parts[0].box);
  assert.ok(boxes[1][2] > boxes[0][5]);
  assert.equal(boxes[1][2], boxes[2][2]);
});

test('파일에 적힌 속성이 있을 때만 케이스·구성·분해 거리를 쓴다', () => {
  const plain = opened(open(sample('as1-oc-214.stp')));
  assert.ok(!hasCase(plain));
  assert.deepEqual(plain.model.options, []);

  const options = [
    { key: 'base', title: '받침', default: 'on', choices: [{ id: 'on', name: '있음' }, { id: 'off', name: '없음' }] },
    { key: 'extra', multi: true, default: ['nut'], choices: [{ id: 'nut', name: '너트', needs: ['base', 'on', '받침'] }] },
  ];
  const model = open(describe(sample('as1-oc-214.stp'), [
    ['plate', 'case', 'true'], ['plate', 'option', 'base=on'], ['nut', 'option', 'extra=nut'], ['l-bracket', 'option', '모르는 것=1'],
    ['nut-bolt-assembly', 'explode', '0 0 30'], ['as1', 'options', JSON.stringify(options)], ['rod', 'explode', '잘못된 값'],
  ]));
  let state = opened(model);
  const names = () => offered(state).map((n) => model.names[model.parts[n].leaf]);
  assert.equal(countOf(state, offered(state)), 18);
  assert.ok(hasCase(state));
  state = { ...state, seeCase: true };
  assert.deepEqual(model.tree.parts.filter((n) => isFaded(state, n)).map((n) => model.names[model.parts[n].leaf]), ['plate']);

  // 받침을 빼면 그것이 있어야 켤 수 있는 것도 함께 빠진다.
  state = { ...state, ...choose(state, model.options[0], 'off') };
  assert.equal(lacking(model.options[1].choices[0], state.config), '받침');
  assert.ok(!hasCase(state) && !names().includes('nut') && !names().includes('plate') && names().includes('l-bracket'));

  const moves = explosion(model.tree, model.parts);
  model.parts.forEach((p, i) => assert.equal(exploded(p.box, moves[i], 1)[2] - p.box[2] > 29, p.move !== null));
  assert.equal(model.parts.filter((p) => p.move).length, 12);
});

test('시점은 보이는 것만 담고 하나만 보면 그것만 담는다', () => {
  const { model } = opened(open(sample('as1-oc-214.stp')));
  const start = opened(model), [first] = model.tree.children;
  assert.equal(subject(start).length, 18);
  const hidden = { ...start, ...show(start, first, false) };
  assert.equal(subject(hidden).length, 18 - first.parts.length);
  assert.deepEqual(subject({ ...hidden, ...focus(hidden, first) }), first.parts);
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
