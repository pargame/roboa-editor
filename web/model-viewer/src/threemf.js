// 3MF(3D 인쇄용 ZIP)에서 부품의 모양·자리·이름·색을 읽는다. 모양은 삼각형으로 적혀 있어 엔진이 필요 없다.
// 모양은 3dmodel.model에 바로 들어 있기도 하고, 다른 .model을 가리키기도 한다(production 확장. Bambu Studio 등).
import { unzipSync } from 'three/addons/libs/fflate.module.js';
import { solidify } from './mesh.js';
import { IDENTITY, multiply } from './model.js';

const MAIN = '3D/3dmodel.model';
const LINKS = '_rels/.rels';
// 인쇄 프로그램이 따로 적어 두는 부품 이름과 재료 색
const SETTINGS = ['Metadata/model_settings.config', 'Metadata/Slic3r_PE_model.config'];
const PROJECT = 'Metadata/project_settings.config';
const UNITS = { micron: 0.001, millimeter: 1, centimeter: 10, inch: 25.4, foot: 304.8, meter: 1000 };
const MAX_DEPTH = 100;

const BROKEN = '3MF 파일로 읽을 수 없어요. 파일이 깨졌거나 다른 형식이에요';

export const isZip = (bytes) => bytes[0] === 0x50 && bytes[1] === 0x4b;

/** ZIP 안의 파일 이름을 견줄 수 있게 고른 것. 이름은 대소문자를 가리지 않고, 가리킬 때는 %로 풀어 적기도 한다. */
function keyOf(path) {
  let name = path;
  try { name = decodeURIComponent(path); } catch { /* %가 이름의 일부인 파일 */ }
  return name.replace(/^\/+/, '').toLowerCase();
}

function unpack(bytes) {
  const wanted = new Set([LINKS, PROJECT, ...SETTINGS].map(keyOf));
  let entries;
  try {
    entries = unzipSync(bytes, { filter: ({ name }) => wanted.has(keyOf(name)) || /\.model$/i.test(name) });
  } catch {
    throw new Error(BROKEN);
  }
  const files = new Map(Object.entries(entries).map(([name, content]) => [keyOf(name), content]));
  return (path) => {
    const content = files.get(keyOf(path));
    if (!content) return null;
    try {
      return new TextDecoder().decode(content);
    } catch {
      throw new Error('파일이 너무 크거나 복잡해서 읽지 못했어요');
    }
  };
}

const ENTITIES = { lt: '<', gt: '>', amp: '&', quot: '"', apos: "'" };
const plain = (text) => text.replace(/&(?:#x([\da-f]+)|#(\d+)|(\w+));/gi, (all, hex, code, name) =>
  (name ? ENTITIES[name] ?? all : String.fromCodePoint(hex ? parseInt(hex, 16) : Number(code))));

/** XML의 여는 태그와 닫는 태그를 차례로 알린다. 일꾼에는 DOMParser가 없다. 이름의 앞붙이(p:, m:)는 뗀다. */
function walk(xml, open, close = () => {}) {
  const tag = /<(?:!--[^]*?-->|!\[CDATA\[[^]*?\]\]>|\?[^]*?\?>|(\/?)(?:[\w.-]+:)?([\w.-]+)([^>"']*(?:"[^"]*"[^>"']*|'[^']*'[^>"']*)*)>)/g;
  for (let found; (found = tag.exec(xml));) {
    const [, ending, name, rest] = found;
    if (!name) continue;
    if (!ending) open(name, rest);
    if (ending || rest.endsWith('/')) close(name);
  }
}

function attributes(text) {
  const all = {};
  for (const [, name, double, single] of text.matchAll(/(?:[\w.-]+:)?([\w.-]+)\s*=\s*(?:"([^"]*)"|'([^']*)')/g)) all[name] = plain(double ?? single);
  return all;
}

/** 옮기는 행렬 열두 수를 열 우선 4×4로. */
function matrixOf(transform) {
  const m = transform?.trim().split(/\s+/).map(Number);
  if (m?.length !== 12 || !m.every(Number.isFinite)) return IDENTITY;
  return [m[0], m[1], m[2], 0, m[3], m[4], m[5], 0, m[6], m[7], m[8], 0, m[9], m[10], m[11], 1];
}

/** #RRGGBB를 화면이 셈에 쓰는 선형 RGB로. */
function colorOf(text) {
  const hex = /^#([\da-f]{6})/i.exec(text ?? '')?.[1];
  return hex ? [0, 2, 4].map((at) => parseInt(hex.slice(at, at + 2), 16) / 255).map((v) => (v <= 0.04045 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4)) : null;
}

/** .model 하나. objects의 항목은 모양(position, index)이나 다른 것을 모은 것(components)이다. tint는 삼각형마다 입힌 색의 번호(없으면 0)이다. */
function parseModel(xml) {
  const model = { scale: 1, objects: new Map(), colors: new Map(), build: [] };
  let object = null, group = null, tints = null;
  const placed = ({ objectid, path, transform }) => ({ id: objectid, path, matrix: matrixOf(transform) });
  walk(xml, (name, rest) => {
    switch (name) {
      case 'vertex': {
        const { x, y, z } = attributes(rest);
        object?.position.push(Number(x), Number(y), Number(z));
        break;
      }
      case 'triangle': {
        if (!object) break;
        const { v1, v2, v3, pid = object.pid, p1 } = attributes(rest);
        object.index.push(Number(v1), Number(v2), Number(v3));
        const color = p1 === undefined ? null : `${pid}/${p1}`;
        if (color && !tints.has(color)) tints.set(color, tints.size + 1);
        object.tint.push(color ? tints.get(color) : 0);
        break;
      }
      case 'object': {
        const { id, name: title = '', pid, pindex = '0' } = attributes(rest);
        tints = new Map();
        object = { title, pid, color: `${pid}/${pindex}`, tints, position: [], index: [], tint: [], components: [] };
        model.objects.set(id, object);
        break;
      }
      case 'component': object?.components.push(placed(attributes(rest))); break;
      case 'item': model.build.push(placed(attributes(rest))); break;
      case 'basematerials':
      case 'colorgroup': group = { id: attributes(rest).id, count: 0 }; break;
      case 'base':
      case 'color': {
        if (!group) break;
        const { displaycolor, color } = attributes(rest);
        model.colors.set(`${group.id}/${group.count++}`, colorOf(displaycolor ?? color));
        break;
      }
      case 'model': model.scale = UNITS[attributes(rest).unit ?? 'millimeter'] ?? 1; break;
    }
  }, (name) => {
    if (name === 'object') object = null;
    else if (name === 'basematerials' || name === 'colorgroup') group = null;
  });
  return model;
}

/** 인쇄 프로그램이 적어 둔 물체마다의 { name, extruder, parts }. parts는 그 안의 조각마다의 것이고, 깎거나 설정만 바꾸는 조각은 solid가 거짓이다. */
function parseSettings(xml) {
  const objects = new Map();
  let object = null, part = null;
  walk(xml, (tag, rest) => {
    const { id, subtype = 'normal_part', key, value } = attributes(rest);
    if (tag === 'object') objects.set(id, object = { parts: new Map() });
    else if (tag === 'part' || tag === 'volume') {
      part = { solid: subtype === 'normal_part' };
      if (id) object?.parts.set(id, part);
    } else if (tag === 'metadata' && object) {
      if (key === 'name') (part ?? object).name = value;
      // 0은 따로 정하지 않았다는 뜻이다.
      else if (key === 'extruder') (part ?? object).extruder = Number(value) || undefined;
    }
  }, (tag) => {
    if (tag === 'object') object = null;
    else if (tag === 'part' || tag === 'volume') part = null;
  });
  return objects;
}

function filaments(text) {
  try {
    return JSON.parse(text)?.filament_colour?.map(colorOf) ?? [];
  } catch {
    return [];
  }
}

function mainPath(links) {
  let path = null;
  walk(links ?? '', (tag, rest) => {
    const { Type, Target } = attributes(rest);
    if (tag === 'Relationship' && Type?.endsWith('/3dmodel')) path ??= Target;
  });
  return path ?? MAIN;
}

/** assemble에 넣을 { layout, pieces }. pieces.shape(n)은 n번째 모양을 화면에 그릴 모양으로 만든 것이다. */
export function readThreeMf(bytes) {
  const textOf = unpack(bytes);
  const main = mainPath(textOf(LINKS));
  const models = new Map();
  const modelAt = (path) => {
    const key = keyOf(path);
    if (!models.has(key)) {
      const text = textOf(path);
      if (text === null) throw new Error(key === keyOf(main) ? BROKEN : '파일 안에 있어야 할 부품이 빠져 있어요. 다시 내보내 주세요');
      models.set(key, parseModel(text));
    }
    return models.get(key);
  };
  const { scale, build, objects } = modelAt(main);
  const settings = new Map(SETTINGS.flatMap((path) => [...parseSettings(textOf(path) ?? '')]));
  const spools = filaments(textOf(PROJECT));

  const units = [], numbers = new Map();
  const places = [], names = [], nameless = [];
  function visit({ id, path = main, matrix }, above, given, owner, depth) {
    const model = modelAt(path), object = model.objects.get(id);
    if (!object || depth > MAX_DEPTH) throw new Error(BROKEN);
    const own = keyOf(path) === keyOf(main) ? settings.get(id) : undefined;
    const name = given.name || own?.name || object.title;
    const extruder = given.extruder ?? own?.extruder ?? 1;
    const at = multiply(above, matrix);
    if (object.components.length === 0) {
      const key = `${keyOf(path)}#${id}`;
      if (!numbers.has(key)) numbers.set(key, units.push({ model, object }) - 1);
      const place = [...at];
      for (const k of [12, 13, 14]) place[k] *= scale;
      const node = { name, meshes: [places.push({ unit: numbers.get(key), matrix: place, scale: 1, base: model.colors.get(object.color) ?? spools[extruder - 1] ?? null }) - 1], children: [] };
      names.push(name);
      if (!name && !owner) nameless.push(node);
      return node;
    }
    const inside = object.components.map((component) => ({ component, part: own?.parts.get(component.id) })).filter(({ part }) => part?.solid !== false);
    // 하나만 든 물체는 사용자가 물체에 붙인 이름으로 부른다.
    const alone = inside.length === 1 && name;
    return {
      name, meshes: [],
      children: inside.map(({ component, part }) => visit(component, at, { name: alone || part?.name, extruder: part?.extruder ?? extruder }, name || owner, depth + 1)),
    };
  }

  const tops = build.length > 0 ? build : unused(objects);
  const root = { name: '', meshes: [], children: tops.map((item) => visit(item, IDENTITY, {}, '', 0)) };
  // 이름 없는 모양이 여럿이면 모양마다 번호를 붙인다. 같은 모양은 이름도 같다.
  const kinds = [...new Set(nameless.map(({ meshes: [i] }) => places[i].unit))];
  if (kinds.length > 1) for (const node of nameless) node.name = names[node.meshes[0]] = `부품 ${kinds.indexOf(places[node.meshes[0]].unit) + 1}`;

  const scaled = units.map(({ object }) => Float32Array.from(object.position, (v) => v * scale));
  return {
    layout: { root, places, names },
    pieces: {
      outline: (n) => corners(scaled[n]),
      shape(n) {
        const { model, object } = units[n];
        return solidify({ position: scaled[n], index: object.index, tint: object.tint, colors: [...object.tints.keys()].map((key) => model.colors.get(key)) });
      },
    },
  };
}

/** 놓을 자리를 적지 않은 파일에서 보여 줄 것. 다른 물체에 든 것은 뺀다. */
function unused(objects) {
  const used = new Set([...objects.values()].flatMap(({ components }) => components.map(({ id }) => id)));
  return [...objects.keys()].filter((id) => !used.has(id)).map((id) => ({ id, matrix: IDENTITY }));
}

/** 점들을 담은 상자의 꼭짓점. */
function corners(position) {
  if (position.length === 0) return [];
  const low = [Infinity, Infinity, Infinity], high = [-Infinity, -Infinity, -Infinity];
  position.forEach((v, i) => {
    low[i % 3] = Math.min(low[i % 3], v);
    high[i % 3] = Math.max(high[i % 3], v);
  });
  return [0, 1, 2, 3, 4, 5, 6, 7].flatMap((c) => [0, 1, 2].map((k) => (c & (1 << k) ? high : low)[k]));
}
