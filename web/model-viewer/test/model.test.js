// 3D 모델을 읽는 부분의 점검. npm test로 돌린다. 시험 파일은 occt-import-js 패키지에 든 공개 예제를 쓴다.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { test } from 'node:test';
import { between, directionOf, follow, headingOf } from '../src/glide.js';
import { buildModel, explosion, sizeOf, toUtf8 } from '../src/model.js';
import { placeMeshes, readStructure } from '../src/structure.js';

const packageRoot = new URL('../node_modules/occt-import-js/', import.meta.url);
const engine = await createRequire(import.meta.url)('occt-import-js')();
const sample = (name) => readFileSync(new URL(`test/testfiles/cax-if/${name}`, packageRoot));

function open(bytes) {
  const utf8 = toUtf8(bytes);
  const result = engine.ReadStepFile(utf8, null);
  return buildModel(result, placeMeshes(result, readStructure(new TextDecoder().decode(utf8))));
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
  const { tree, parts } = open(sample('as1_pe_203.stp'));
  assert.equal(parts.length, 18);
  assert.deepEqual([...new Set(parts.map((p) => p.name))].sort(), ['BOLT', 'L-BRACKET', 'NUT', 'PLATE', 'ROD']);
  assert.equal(tree.name, 'AS1_PE_ASM');
});

test('한글 부품 이름은 어떤 방식으로 적혀 있어도 읽는다', () => {
  for (const name of [Buffer.from('볼트'), Buffer.from([0xba, 0xbc, 0xc6, 0xae]), Buffer.from('\\X2\\BCFCD2B8\\X0\\')])
    assert.ok(open(rename(sample('dm1-oc-214.stp'), name)).parts.some((p) => p.name === '볼트'));
});

test('형상과 구조가 어긋나면 엔진이 준 구조를 쓴다', () => {
  const result = { root: { name: '', meshes: [0], children: [] }, meshes: [{ brep_faces: [{}, {}] }] };
  assert.equal(placeMeshes(result, [{ name: '틀림', faces: [3], children: [] }]), result.root);
  assert.equal(placeMeshes(result, [{ name: '모자람', faces: [2, 2], children: [] }]), result.root);
  assert.deepEqual(placeMeshes(result, [{ name: '맞음', faces: [2], children: [] }]).children, [{ name: '맞음', meshes: [0], children: [] }]);
});

test('속 빈 형상은 안쪽 껍데기의 면까지 센다', () => {
  const [root] = readStructure(`
    #1=PRODUCT('cover','cover','',(#90)); #2=PRODUCT_DEFINITION_FORMATION('','',#1); #3=PRODUCT_DEFINITION('design','',#2,#91);
    #4=PRODUCT_DEFINITION_SHAPE('','',#3); #5=SHAPE_DEFINITION_REPRESENTATION(#4,#6); #6=ADVANCED_BREP_SHAPE_REPRESENTATION('',(#7),#92);
    #7=BREP_WITH_VOIDS('',#8,(#9)); #8=CLOSED_SHELL('',(#20,#21,#22)); #9=ORIENTED_CLOSED_SHELL('',*,#10,.F.); #10=CLOSED_SHELL('',(#23,#24));`);
  assert.deepEqual(root, { name: 'cover', faces: [5], children: [] });
});

test('크기는 mm로 재고 매끈하게 이은 원통에는 모서리 선을 긋지 않는다', () => {
  const { tree, parts } = open(sample('as1-oc-214.stp'));
  assert.deepEqual(sizeOf(tree.box).map(Math.round), [200, 150, 84]);
  // 막대: 반쪽 원통 둘을 이은 선은 없고 양 끝의 원만 있다.
  const { edges } = parts.find((p) => p.name === 'rod');
  assert.ok(edges.length > 0);
  for (let i = 0; i < edges.length; i += 6) assert.ok(Math.abs(edges[i] - edges[i + 3]) < 1);
});

test('분해하면 가운데가 겹친 부품도 서로 떨어진다', () => {
  const box = [0, 0, 0, 10, 2, 2];
  const leaf = (n) => ({ parts: [n], children: [], box });
  const moves = explosion({ parts: [0, 1, 2], children: [leaf(0), leaf(1), leaf(2)], box }, 3);
  assert.equal(new Set(moves.map((m) => Math.round(m[0]))).size, 3);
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
