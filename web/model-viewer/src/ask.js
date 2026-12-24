// AI 연동이 쓰는 길. 부품을 글로 알려 주고(report), AI가 시킨 대로 화면 상태를 바꾼다(change). 사람이 보는 화면과 같은 상태를 쓴다.
import { centerOf, sizeOf, union } from './box.js';
import { headings } from './glide.js';
import { axisOf, countOf, focus, isHidden, opened, show, spread, spreadOf, visible, wayOf, ways } from './state.js';

// 한 번에 알려 주는 줄 수. 넘치면 깊은 쪽부터 접는다.
const MAX_LINES = 250;
const MAX_NAMES = 12;

const known = new WeakMap();

/** 목록에 보이는 차례대로 1부터 매긴 번호. 같은 파일은 늘 같은 번호를 받는다. */
function numbered(tree) {
  if (!known.has(tree)) {
    const list = [];
    const visit = (node, depth) => {
      list.push({ node, depth, number: list.length + 1 });
      node.children.forEach((child) => visit(child, depth + 1));
    };
    visit(tree, 0);
    known.set(tree, { list, numbers: new Map(list.map(({ node, number }) => [node, number])) });
  }
  return known.get(tree);
}

export const numberOf = (tree, node) => numbered(tree).numbers.get(node);

const round = (v) => Math.round(v * 100) / 100;
const label = (tree, node) => `#${numberOf(tree, node)} ${node.name}`;
const names = (tree, nodes, note = () => '') => nodes.slice(0, MAX_NAMES).map((n) => label(tree, n) + note(n)).join(', ') + (nodes.length > MAX_NAMES ? ` 외 ${nodes.length - MAX_NAMES}개` : '');

/** 번호(12, "#12")나 이름으로 찾은 것들. 이름이 꼭 같은 것이 없으면 그 글이 든 것을 모두 찾는다. */
export function find(tree, wanted) {
  const { list } = numbered(tree);
  const text = String(wanted).trim(), number = text.match(/^#?(\d+)$/)?.[1];
  if (number && list[number - 1]) return [list[number - 1].node];
  const word = text.toLowerCase();
  const same = list.filter(({ node }) => node.name.toLowerCase() === word);
  const found = (same.length > 0 || word === '' ? same : list.filter(({ node }) => node.name.toLowerCase().includes(word))).map(({ node }) => node);
  if (found.length === 0) throw new Error(`"${text}" 부품이 없어요. read_model로 번호와 이름을 확인해 주세요`);
  return found;
}

function one(tree, wanted) {
  const found = find(tree, wanted);
  if (found.length > 1) throw new Error(`"${wanted}"에 맞는 것이 ${found.length}개예요. 번호로 하나를 골라 주세요: ${names(tree, found)}`);
  return found[0];
}

/** 조건에 맞는 것 가운데 가장 위의 것들. */
const topmost = (node, fits) => (fits(node) ? [node] : node.children.flatMap((child) => topmost(child, fits)));

/** 통째로 같은 값인 것 가운데 가장 위의 것들. 값이 0이면 뺀다. */
const alike = (tree, values) => topmost(tree, ({ parts }) => parts.every((n) => String(values[n]) === String(values[parts[0]])))
  .filter(({ parts }) => [values[parts[0]]].flat().some((v) => v !== 0));

/** 지금 화면에 무엇이 어떻게 보이는지. 사람이 고른 부품도 여기서 안다. */
export function describe(state) {
  const { tree } = state.model, { moved } = state;
  const hidden = topmost(tree, (node) => isHidden(state, node)), shifted = alike(tree, moved);
  const apart = [...state.spreads.keys()].filter((node) => node !== tree && spreadOf(state, node).amount > 0);
  const spreadText = (node) => `${Math.round(spreadOf(state, node).amount * 100)}%${wayOf(state, node) ? `(${ways[wayOf(state, node)].label})` : ''}`;
  return [
    `보이는 부품 ${countOf(state, visible(state, tree.parts))}/${countOf(state)}개`,
    state.selection && `고른 것 ${label(tree, state.selection)}`,
    state.focus && `하나만 보는 중 ${label(tree, state.focus)}`,
    state.near && `가까이 보는 중 ${label(tree, state.near)}`,
    hidden.length > 0 && `숨긴 것 ${names(tree, hidden)}`,
    `분해 ${spreadText(tree)}`,
    apart.length > 0 && `따로 분해한 것 ${names(tree, apart, (node) => ` ${spreadText(node)}`)}`,
    shifted.length > 0 && `옮긴 것 ${names(tree, shifted, (node) => `(${moved[node.parts[0]].map(round).join(', ')})`)}`,
    state.up && '세워 봄',
  ].filter(Boolean).join(' · ');
}

/** 조립 구조와 부품의 크기·자리. boxOf(번호)는 분해하거나 옮기지 않은 자리의 테두리 상자다. */
export function report(state, { part, find: wanted, from }, boxOf) {
  const { tree } = state.model, { list, numbers } = numbered(tree);
  const line = ({ node, depth }, base) => {
    const box = union(node.parts.map(boxOf));
    const count = node.children.length > 0 ? ` (부품 ${countOf(state, node.parts)}개)` : '';
    return `${'  '.repeat(Math.max(depth - base, 0))}${label(tree, node)}${count} · ${sizeOf(box).map(round).join(' × ')} · 가운데 ${centerOf(box).map(round).join(', ')}${isHidden(state, node) ? ' · 숨김' : ''}`;
  };
  const head = [`지금 화면: ${describe(state)}`, '번호 이름 · 크기 x × y × z(mm) · 가운데 좌표(mm, 분해하거나 옮기기 전 자리)'];

  let rows, base = 0, folded = false;
  if (wanted) {
    const nodes = new Set(find(tree, wanted));
    rows = list.filter(({ node }) => nodes.has(node));
    base = Infinity;
  } else {
    const top = part === undefined || part === null ? tree : one(tree, part);
    const start = numbers.get(top) - 1;
    base = list[start].depth;
    let end = start + 1;
    while (end < list.length && list[end].depth > base) end++;
    rows = list.slice(start, end);
    // 다 적기에 많으면 한 층씩 접는다. 첫 층은 접지 않는다.
    for (let depth = Math.max(...rows.map((r) => r.depth)); rows.length > MAX_LINES && depth > base + 1; depth--) {
      rows = rows.filter((r) => r.depth < depth);
      folded = true;
    }
  }
  const rest = rows.filter(({ number }) => number >= (Number(from) || 1));
  const shown = rest.slice(0, MAX_LINES);
  return [
    ...head, ...shown.map((r) => line(r, base)),
    folded && '많아서 안쪽을 접었어요. part에 조립품 번호를 주면 그 안을 보여 줘요.',
    rest.length > shown.length && `${rest.length - shown.length}줄이 더 있어요. from: ${rest[shown.length].number}(으)로 이어서 읽어 주세요.`,
  ].filter(Boolean).join('\n');
}

const listOf = (value) => (Array.isArray(value) ? value : value === undefined || value === null ? [] : [value]);
const given = (value) => value !== undefined && value !== null;
const RADIAN = Math.PI / 180;

function directionFrom({ direction, azimuth, elevation }) {
  if (given(azimuth) || given(elevation)) {
    // 0도가 앞, 90도가 오른쪽이다. 똑바로 위아래에서는 돌아갈 기준이 없으므로 조금 비킨다.
    const around = (Number(azimuth) || 0) * RADIAN, above = Math.min(Math.max(Number(elevation) || 0, -89.9), 89.9) * RADIAN;
    return [Math.sin(around) * Math.cos(above), -Math.cos(around) * Math.cos(above), Math.sin(above)];
  }
  if (!given(direction)) return null;
  if (!Object.hasOwn(headings, direction)) throw new Error(`direction은 ${Object.keys(headings).join(', ')} 가운데 하나예요`);
  return headings[direction];
}

/** 시킨 대로 바꾼 상태의 달라진 부분. 하나라도 틀리면 예외를 내고 아무것도 바꾸지 않는다. 시킨 것이 없으면 null. */
export function change(state, args) {
  const { tree } = state.model;
  if (!['reset', 'show', 'hide', 'only', 'near', 'select', 'explode', 'explode_axis', 'upright', 'direction', 'azimuth', 'elevation'].some((key) => given(args[key]))) return null;
  const next = { ...state, ...(args.reset ? opened(state.model) : {}) };
  const direction = directionFrom(args);
  for (const [key, include] of [['show', true], ['hide', false]])
    for (const wanted of listOf(args[key])) for (const node of find(tree, wanted)) Object.assign(next, show(next, node, include));
  // 빈 글을 주면 푼다.
  const pick = (key) => (args[key] === '' ? null : one(tree, args[key]));
  if (given(args.select)) Object.assign(next, { selection: pick('select'), focus: null, near: null });
  if (given(args.only)) {
    const node = pick('only');
    Object.assign(next, node ? focus(next, node) : { focus: null, near: null });
  }
  if (given(args.near)) {
    const node = pick('near');
    Object.assign(next, node ? { ...show(next, node, true), selection: node, focus: null, near: node } : { near: null });
  }
  if (given(args.explode)) {
    if (!Number.isFinite(Number(args.explode))) throw new Error('explode는 0(조립)부터 1(끝까지 분해) 사이의 수예요');
    Object.assign(next, spread(next, tree, { amount: Math.min(Math.max(Number(args.explode), 0), 1) }));
  }
  if (given(args.upright)) next.up = Boolean(args.upright);
  if (given(args.explode_axis)) {
    if (args.explode_axis !== 'auto' && !Object.hasOwn(ways, args.explode_axis)) throw new Error(`explode_axis는 auto, ${Object.keys(ways).join(', ')} 가운데 하나예요`);
    Object.assign(next, spread(next, tree, { axis: args.explode_axis === 'auto' ? null : axisOf(next, args.explode_axis) }));
  }
  if (visible(next, tree.parts).length === 0) throw new Error('모두 숨기면 보여 줄 것이 없어요');
  if (direction || !args.reset) next.look = direction ? { direction } : {};
  return next;
}
