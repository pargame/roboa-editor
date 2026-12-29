// 3MF를 읽는 부분의 점검. 시험 파일은 여기서 만든다.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { strToU8, zipSync } from 'three/addons/libs/fflate.module.js';
import { assemble } from '../src/assembly.js';
import { sizeOf, union } from '../src/box.js';
import { boxOf } from '../src/model.js';
import { isZip, readThreeMf } from '../src/threemf.js';

const NAMESPACES = 'xmlns="http://schemas.microsoft.com/3dmanufacturing/core/2015/02" xmlns:p="http://schemas.microsoft.com/3dmanufacturing/production/2015/06" xmlns:m="http://schemas.microsoft.com/3dmanufacturing/material/2015/02"';
const modelOf = (resources, build = '', unit = 'millimeter') => `<?xml version="1.0"?>\n<!-- <object id="9"> -->\n<model unit="${unit}" ${NAMESPACES}><resources>${resources}</resources><build>${build}</build></model>`;
const zip = (files) => zipSync(Object.fromEntries(Object.entries(files).map(([name, text]) => [name, strToU8(text)])));

const FACES = [[0, 2, 1], [1, 2, 3], [4, 5, 6], [5, 7, 6], [0, 1, 4], [1, 5, 4], [2, 6, 3], [3, 6, 7], [0, 4, 2], [2, 4, 6], [1, 3, 5], [3, 7, 5]];
const meshOf = (points, triangles) => `<mesh><vertices>${points.map(([x, y, z]) => `<vertex x="${x}" y="${y}" z="${z}"/>`).join('')}</vertices><triangles>${triangles.join('')}</triangles></mesh>`;
const triangle = ([a, b, c], more = '') => `<triangle v1="${a}" v2="${b}" v3="${c}"${more}/>`;
const box = (x, y, z, paint = () => '') => meshOf([0, 1, 2, 3, 4, 5, 6, 7].map((c) => [c & 1 ? x : 0, c & 2 ? y : 0, c & 4 ? z : 0]), FACES.map((f, i) => triangle(f, paint(i))));

function open(files) {
  const { layout, pieces } = readThreeMf(zip(files));
  const { model, users } = assemble(layout, pieces);
  const shapes = new Map([...users.keys()].map((unit) => [unit, pieces.shape(unit)]));
  const outline = (node) => (node.children.length === 0 ? node.name : [node.name, ...node.children.map(outline)]);
  const boxes = model?.parts.map((p) => boxOf(shapes.get(p.unit).position, p.matrix));
  return { model, users, shapes, boxes, outline: model && outline(model.tree) };
}
const near = (a, b) => assert.ok(a.length === b.length && a.every((v, i) => Math.abs(v - b[i]) < 1e-3), `${a} ≠ ${b}`);

const BAMBU = {
  '_rels/.rels': '<Relationships><Relationship Target="/3D/3dmodel.model" Id="rel-1" Type="http://schemas.microsoft.com/3dmanufacturing/2013/01/3dmodel"/></Relationships>',
  '3D/3dmodel.model': modelOf(
    `<object id="2" type="model"><components><component p:path="/3D/Objects/object_1.model" objectid="1" transform="1 0 0 0 1 0 0 0 1 0 0 0"/></components></object>
     <object id="3" type="model"><components><component p:path="/3D/Objects/object_1.model" objectid="1"/></components></object>
     <object id="5" type="model"><components><component p:path="/3D/Objects/object_2.model" objectid="1"/><component p:path="/3D/Objects/object_2.model" objectid="4" transform="1 0 0 0 1 0 0 0 1 0 0 7"/><component p:path="/3D/Objects/object_2.model" objectid="6"/></components></object>`,
    '<item objectid="2" transform="1 0 0 0 1 0 0 0 1 10 20 0"/><item objectid="3" transform="0 1 0 -1 0 0 0 0 1 50 0 0"/><item objectid="5"/>'),
  '3D/Objects/object_1.model': modelOf(`<object id="1" type="model">${box(4, 2, 1)}</object>`),
  '3D/Objects/object_2.model': modelOf(`<object id="1" type="model">${box(3, 3, 3)}</object><object id="4" type="model">${box(1, 1, 1)}</object><object id="6" type="other">${box(90, 90, 90)}</object>`),
  'Metadata/model_settings.config': `<config>
    <object id="2"><metadata key="name" value="받침_발"/><metadata key="extruder" value="2"/><part id="1" subtype="normal_part"><metadata key="name" value="원래 이름"/></part></object>
    <object id="3"><metadata key="name" value="받침_발"/><metadata key="extruder" value="1"/><part id="1" subtype="normal_part"><metadata key="name" value="원래 이름"/></part></object>
    <object id="5"><metadata key="name" value="머리 &amp; 목"/><metadata key="extruder" value="1"/>
      <part id="1" subtype="normal_part"><metadata key="name" value="머리"/><metadata key="extruder" value="0"/></part>
      <part id="4" subtype="normal_part"><metadata key="name" value="목"/><metadata key="extruder" value="2"/></part>
      <part id="6" subtype="modifier_part"><metadata key="name" value="채움 바꾸기"/></part></object>
    <plate><metadata key="plater_name" value="판"/></plate></config>`,
  'Metadata/project_settings.config': JSON.stringify({ filament_colour: ['#FF0000', '#0000FFFF'] }),
};

test('다른 .model에 든 모양을 따라가 이름·자리·재료 색과 함께 읽는다', () => {
  const { outline, model, users, boxes } = open(BAMBU);
  assert.deepEqual(outline, ['조립품', '받침_발', '받침_발', ['머리 & 목', '머리', '목']]);
  // 두 번 놓은 모양은 한 번만 읽고, 모양이 아닌 조각은 보이지 않는다.
  assert.deepEqual([model.parts.length, users.size], [4, 3]);
  near(boxes[0], [10, 20, 0, 14, 22, 1]);
  near(boxes[1], [48, 0, 0, 50, 4, 1]);
  near(boxes[3], [0, 0, 7, 1, 1, 8]);
  assert.deepEqual(model.parts.map(({ base }) => base), [[0, 0, 1], [1, 0, 0], [1, 0, 0], [0, 0, 1]]);
});

test('모양이 바로 들어 있는 파일은 단위를 mm로 바꾸고 묶음의 자리를 이어서 읽는다', () => {
  const { outline, model, boxes } = open({
    '3D/3dmodel.model': modelOf(
      `<object id="1" name="판">${box(1, 1, 1)}</object>
       <object id="2" name="묶음"><components><component objectid="1" transform="1 0 0 0 1 0 0 0 1 2 0 0"/><component objectid="1" transform="2 0 0 0 1 0 0 0 1 0 0 0"/></components></object>`,
      '<item objectid="2" transform="0 1 0 -1 0 0 0 0 1 0 0 3"/>', 'inch'),
  });
  assert.deepEqual(outline, ['묶음', '판', '판']);
  near(boxes[0], [-25.4, 50.8, 76.2, 0, 76.2, 101.6]);
  near(boxes[1], [-25.4, 0, 76.2, 0, 50.8, 101.6]);
  near(model.parts[0].box, boxes[0]);
});

test('이름이 없으면 모양마다 번호를 붙이고 놓을 자리가 없으면 든 것을 모두 보여 준다', () => {
  const objects = `<object id="1">${box(1, 1, 1)}</object><object id="2">${box(2, 2, 2)}</object>`;
  assert.deepEqual(open({ '3D/3dmodel.model': modelOf(objects, '<item objectid="2"/><item objectid="1"/><item objectid="2"/>') }).outline, ['조립품', '부품 1', '부품 2', '부품 1']);
  assert.deepEqual(open({ '3D/3dmodel.model': modelOf(objects) }).outline, ['조립품', '부품 1', '부품 2']);
  assert.equal(open({ '3D/3dmodel.model': modelOf(objects, '<item objectid="1"/>') }).outline, '부품');
});

test('물체와 삼각형에 입힌 색을 읽는다', () => {
  const { model, shapes } = open({
    '3D/3dmodel.model': modelOf(
      `<basematerials id="1"><base name="빨강" displaycolor="#FF0000"/><base name="초록" displaycolor="#00FF00FF"/></basematerials><m:colorgroup id="2"><m:color color="#0000FF"/></m:colorgroup>
       <object id="3" pid="1" pindex="1">${box(1, 1, 1, (i) => (i < 2 ? ' pid="2" p1="0"' : i < 4 ? ' p1="0"' : ''))}</object>`,
      '<item objectid="3"/>'),
  });
  assert.deepEqual(model.parts[0].base, [0, 1, 0]);
  const { color, index } = shapes.get(0);
  assert.deepEqual([0, 2, 4].map((t) => String([...color.subarray(index[t * 3] * 3, index[t * 3] * 3 + 3)])), ['0,0,1', '1,0,0', 'NaN,NaN,NaN']);
});

test('각진 자리에만 모서리 선을 긋고 둥근 자리는 매끈하게 잇는다', () => {
  const edgesOf = (mesh) => {
    const { shapes } = open({ '3D/3dmodel.model': modelOf(`<object id="1">${mesh}</object>`, '<item objectid="1"/>') });
    return shapes.get(0);
  };
  const cube = edgesOf(box(2, 2, 2));
  assert.deepEqual([cube.edges.length / 6, cube.position.length / 3], [12, 24]);
  near(cube.center, [1, 1, 1]);
  // 삼각형마다 점을 따로 적은 파일도 이어진 것으로 본다.
  const points = FACES.flat().map((c) => [c & 1 ? 2 : 0, c & 2 ? 2 : 0, c & 4 ? 2 : 0]);
  assert.equal(edgesOf(meshOf(points, FACES.map((_, i) => triangle([i * 3, i * 3 + 1, i * 3 + 2])))).edges.length / 6, 12);
  // 24각 원통: 옆면의 세로 선은 없고 위아래 원만 남는다.
  const n = 24, ring = Array.from({ length: n * 2 }, (_, i) => [10 * Math.cos((i % n) * 2 * Math.PI / n), 10 * Math.sin((i % n) * 2 * Math.PI / n), i < n ? 0 : 5]);
  const sides = Array.from({ length: n }, (_, i) => [[i, (i + 1) % n, i + n], [(i + 1) % n, (i + 1) % n + n, i + n]]).flat();
  const caps = Array.from({ length: n - 2 }, (_, i) => [[0, i + 2, i + 1], [n, n + i + 1, n + i + 2]]).flat();
  const cylinder = edgesOf(meshOf(ring, [...sides, ...caps].map((f) => triangle(f))));
  assert.equal(cylinder.edges.length / 6, n * 2);
  assert.ok(cylinder.edges.every((v, i) => i % 6 !== 2 || v === cylinder.edges[i + 3]));
  // 옆면의 법선은 가운데에서 곧게 바깥을 본다.
  for (let i = 0; i < cylinder.normal.length; i += 3) if (Math.abs(cylinder.normal[i + 2]) < 0.5)
    near([cylinder.normal[i] * 10, cylinder.normal[i + 1] * 10], [cylinder.position[i], cylinder.position[i + 1]]);
});

test('읽지 못하는 파일은 까닭을 알려 준다', () => {
  assert.ok(isZip(zip(BAMBU)) && !isZip(strToU8('ISO-10303-21;')));
  assert.throws(() => readThreeMf(zip(BAMBU).slice(0, 400)), /깨졌거나/);
  assert.throws(() => open({ 'word/document.xml': '<w/>' }), /다른 형식/);
  assert.throws(() => open({ ...BAMBU, '3D/3dmodel.model': BAMBU['3D/3dmodel.model'].replaceAll('object_2', 'object_7') }), /빠져/);
  const loop = '<object id="1"><components><component objectid="1"/></components></object>';
  assert.throws(() => open({ '3D/3dmodel.model': modelOf(loop, '<item objectid="1"/>') }), /깨졌거나/);
  assert.equal(open({ '3D/3dmodel.model': modelOf('') }).model, null);
});
