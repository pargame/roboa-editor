// 한글 편집기(rhwp-studio)에 열린 문서를 AI 연동이 읽고 고치는 곳. 앱의 read_document·edit_document가 여기로 온다.
//
// rhwp-studio는 플러그인에게 문서(HwpDocument)를 읽는 길(read)과, 고친 것을 실행 취소 한 번으로 묶는 길(transaction)을 내어 준다.
// 올릴 수 있는 플러그인 이름은 studio가 정해 두었지만, 이 페이지는 편집기와 같은 출처라서 플러그인을 찾는 자리(deps.resolve)에
// 우리 것을 끼워 넣어 올린다. studio 안쪽 이름에 기대는 곳은 connect 하나뿐이다.
//
// 문단을 가리키는 ref: 본문 문단은 p3(구역을 넘어 1부터 센 번호), 표 안의 문단은 p3.t1.r2c1.p1
// (p3 문단의 첫째 개체인 표, 2행 1열 칸, 그 칸의 첫 문단), 글상자 안의 문단은 p3.b1.p2. 표 안의 표처럼 겹친 것은 뒤에 더 잇는다.

const PLUGIN_ID = 'roboa-document';
const DEFAULT_COUNT = 200;
const MAX_CHARS = 40000;
const MAX_FOUND = 200;
const REF = /^p(\d+)((?:\.(?:t\d+\.r\d+c\d+|b\d+)\.p\d+)*)$/i;
const STEP = /\.(?:t(\d+)\.r(\d+)c(\d+)|b(\d+))\.p(\d+)/gi;
const MAX_CELL_CONTROLS = 8;
const ALIGN = { left: 'left', center: 'center', right: 'right', justify: 'justify' };
const TABLE_OPS = new Set(['insert_rows', 'delete_rows', 'insert_columns', 'delete_columns']);
const MAX_TABLE_COUNT = 100;

class EditError extends Error {}

export function connectDocument(frame) {
  let api = null;
  let revision = 0;
  // 문단마다 든 표·글상자와 칸 자리(행·열 → 칸 번호)는 문서가 바뀔 때까지 기억해 둔다.
  let cached = new Map();
  let cachedAt = -1;

  async function connect() {
    if (api) return api;
    const host = frame.contentWindow.rhwpStudio?.plugins;
    if (!host?.deps?.resolve) throw new Error('이 한글 편집기는 문서를 읽고 고치는 길을 내어 주지 않아요');
    const plugin = {
      id: PLUGIN_ID,
      apiVersion: 1,
      activate(facade) {
        facade.events.on('document-changed', () => { revision++; });
        facade.onDocumentSwap(() => { revision++; });
        return {};
      },
    };
    const resolve = host.deps.resolve;
    host.deps.resolve = (id) => (id === PLUGIN_ID ? Promise.resolve(plugin) : resolve(id));
    try {
      await host.load(PLUGIN_ID);
    } finally {
      host.deps.resolve = resolve;
    }
    api = host.loaded.get(PLUGIN_ID).facade;
    return api;
  }

  // ---- 문서 읽기

  const call = (json) => {
    const result = typeof json === 'string' && json.length > 0 ? JSON.parse(json) : json;
    if (result && result.ok === false) throw new Error(result.error ?? '편집기가 거절했어요');
    return result;
  };

  function sections(doc) {
    const list = [];
    let start = 0;
    for (let s = 0; s < doc.getSectionCount(); s++) {
      const count = doc.getParagraphCount(s);
      list.push({ start, count });
      start += count;
    }
    return { list, total: start };
  }

  function bodyAt(layout, number) {
    for (let s = 0; s < layout.list.length; s++) {
      const { start, count } = layout.list[s];
      if (number > start && number <= start + count) return { sec: s, para: number - start - 1, path: [] };
    }
    return null;
  }

  const pathOf = (loc) => JSON.stringify(loc.path);
  const inCell = (loc) => loc.path.length > 0;

  function length(doc, loc) {
    return inCell(loc) ? doc.getCellParagraphLengthByPath(loc.sec, loc.para, pathOf(loc)) : doc.getParagraphLength(loc.sec, loc.para);
  }

  function textOf(doc, loc) {
    const count = length(doc, loc);
    if (count === 0) return '';
    return inCell(loc) ? doc.getTextInCellByPath(loc.sec, loc.para, pathOf(loc), 0, count) : doc.getTextRange(loc.sec, loc.para, 0, count);
  }

  // 본문 문단에 매인 개체(표, 그림, 구역 정의 등)의 수.
  function controlCount(doc, loc) {
    try {
      return JSON.parse(doc.getControlTextPositions(loc.sec, loc.para)).length;
    } catch {
      return 0;
    }
  }

  // 문단에 든 표와 글상자들. 표의 칸은 행·열 순서로 준다. 글이 들어가지 않는 개체(그림, 구역 정의 등)는 건너뛴다.
  function containersIn(doc, loc) {
    if (cachedAt !== revision) {
      cached = new Map();
      cachedAt = revision;
    }
    const key = `${loc.sec}/${loc.para}/${pathOf(loc)}`;
    if (cached.has(key)) return cached.get(key);
    const found = [];
    const base = loc.path;
    // 칸 안 문단은 개체가 몇 개인지 알려 주는 길이 없어서, 없는 번호라는 답이 올 때까지 앞에서부터 물어본다.
    const controls = inCell(loc) ? MAX_CELL_CONTROLS : controlCount(doc, loc);
    for (let control = 0; control < controls; control++) {
      const at = (cell, para) => [...base, { controlIndex: control, cellIndex: cell, cellParaIndex: para }];
      const first = JSON.stringify(at(0, 0));
      let size = null;
      try {
        size = JSON.parse(doc.getTableDimensionsByPath(loc.sec, loc.para, first));
      } catch (error) {
        if (inCell(loc) && String(error).includes('범위 초과')) break;
      }
      if (size?.cellCount > 0) {
        const cells = [];
        for (let cell = 0; cell < size.cellCount; cell++) {
          try {
            const info = JSON.parse(doc.getCellInfoByPath(loc.sec, loc.para, JSON.stringify(at(cell, 0))));
            cells.push({ cell, row: info.row, col: info.col });
          } catch {
            // 읽지 못한 칸은 건너뛴다.
          }
        }
        cells.sort((x, y) => x.row - y.row || x.col - y.col);
        found.push({ kind: 'table', control, rows: size.rowCount, cols: size.colCount, cells, at });
        continue;
      }
      try {
        if (doc.getCellParagraphCountByPath(loc.sec, loc.para, first) > 0) found.push({ kind: 'box', control, cells: [{ cell: 0 }], at });
      } catch {
        // 글이 들어가지 않는 개체.
      }
    }
    cached.set(key, found);
    return found;
  }

  // 문단 하나와 그 안의 표 칸 문단들을 차례로 넘긴다.
  function* walk(doc, loc, ref) {
    const inner = containersIn(doc, loc);
    yield { ref, loc, containers: inner };
    for (const box of inner) {
      for (const { cell, row, col } of box.cells) {
        const count = doc.getCellParagraphCountByPath(loc.sec, loc.para, JSON.stringify(box.at(cell, 0)));
        const name = box.kind === 'table' ? `t${box.control + 1}.r${row + 1}c${col + 1}` : `b${box.control + 1}`;
        for (let para = 0; para < count; para++) {
          yield* walk(doc, { sec: loc.sec, para: loc.para, path: box.at(cell, para) }, `${ref}.${name}.p${para + 1}`);
        }
      }
    }
  }

  function item(doc, entry) {
    const result = { ref: entry.ref, text: textOf(doc, entry.loc) };
    if (entry.containers.length > 0) {
      result.note = entry.containers
        .map((c) => (c.kind === 'table' ? `표 t${c.control + 1} ${c.rows}행×${c.cols}열` : `글상자 b${c.control + 1}`))
        .join(', ');
    }
    return result;
  }

  function resolve(doc, layout, ref, where) {
    const match = REF.exec(String(ref ?? '').trim());
    if (!match) throw new EditError(`${where}: ref "${ref}"를 읽지 못했어요. read_document가 준 ref(p3, p3.t1.r2c1.p1 등)를 그대로 적어 주세요`);
    let loc = bodyAt(layout, Number(match[1]));
    if (!loc) throw new EditError(`${where}: p${match[1]} 문단이 없어요(p1~p${layout.total})`);
    for (const step of match[2].matchAll(STEP)) {
      const [table, row, col, box, para] = step.slice(1).map((n) => (n === undefined ? null : Number(n)));
      const inner = containersIn(doc, loc).find((c) => (table !== null ? c.kind === 'table' && c.control === table - 1 : c.kind === 'box' && c.control === box - 1));
      const cell = table !== null ? inner?.cells.find((c) => c.row === row - 1 && c.col === col - 1) : inner?.cells[0];
      if (!cell) {
        throw new EditError(table !== null
          ? `${where}: ${ref}에서 t${table} 표의 ${row}행 ${col}열 칸을 찾지 못했어요`
          : `${where}: ${ref}에서 b${box} 글상자를 찾지 못했어요`);
      }
      const count = doc.getCellParagraphCountByPath(loc.sec, loc.para, JSON.stringify(inner.at(cell.cell, 0)));
      if (para < 1 || para > count) throw new EditError(`${where}: ${ref}에서 그 안의 문단은 p1~p${count}이에요`);
      loc = { ...loc, path: inner.at(cell.cell, para - 1) };
    }
    return loc;
  }

  async function read(params = {}) {
    const facade = await connect();
    return facade.read((doc) => {
      const layout = sections(doc);
      const find = typeof params.find === 'string' && params.find.length > 0 ? params.find : null;
      const from = Math.max(1, Number(params.from) || 1);
      const count = Math.max(1, Number(params.count) || DEFAULT_COUNT);
      const items = [];
      let chars = 0;
      let to = from - 1;
      let next = null;
      for (let number = from; number <= layout.total; number++) {
        if ((find ? items.length >= MAX_FOUND : number - from >= count) || chars > MAX_CHARS) {
          next = number;
          break;
        }
        for (const entry of walk(doc, bodyAt(layout, number), `p${number}`)) {
          const one = item(doc, entry);
          if (find && !one.text.includes(find)) continue;
          items.push(one);
          chars += one.ref.length + one.text.length + 2;
        }
        to = number;
      }
      return { kind: 'hwp', total: layout.total, from, to, next, items };
    });
  }

  // ---- 문서 고치기

  // 한 문단에 할 일을 모은다. 자리는 모두 고치기 전 글 기준이다.
  function planFor(plans, doc, loc, ref) {
    const key = `${loc.sec}/${loc.para}/${pathOf(loc)}`;
    if (!plans.has(key)) {
      plans.set(key, { loc, ref, text: textOf(doc, loc), changes: [], formats: [], paragraph: null, before: [], after: [], remove: false });
    }
    return plans.get(key);
  }

  function occurrences(text, find) {
    const found = [];
    for (let at = text.indexOf(find); at >= 0; at = text.indexOf(find, at + find.length)) found.push(at);
    return found;
  }

  function charProps(doc, edit, where) {
    const props = {};
    for (const [name, key] of [['bold', 'bold'], ['italic', 'italic'], ['underline', 'underline'], ['strike', 'strikethrough']]) {
      if (typeof edit[name] === 'boolean') props[key] = edit[name];
    }
    if (edit.size !== undefined) {
      const size = Number(edit.size);
      if (!(size >= 1 && size <= 400)) throw new EditError(`${where}: size는 1~400(pt)이어야 해요`);
      props.fontSize = Math.round(size * 100);
    }
    if (edit.color !== undefined) {
      if (!/^#[0-9a-f]{6}$/i.test(String(edit.color))) throw new EditError(`${where}: color는 #RRGGBB로 적어 주세요`);
      props.textColor = String(edit.color).toLowerCase();
    }
    if (edit.font !== undefined) {
      const id = doc.findOrCreateFontId(String(edit.font));
      if (id < 0) throw new EditError(`${where}: 글꼴 "${edit.font}"을 쓸 수 없어요`);
      props.fontId = id;
    }
    return props;
  }

  function build(doc, edits) {
    const layout = sections(doc);
    const plans = new Map();
    const notes = [];
    let appended = null;
    edits.forEach((edit, index) => {
      const op = String(edit?.op ?? '');
      const where = `${index + 1}번째 고치기(${op})`;
      const target = edit.ref !== undefined && edit.ref !== null ? planFor(plans, doc, resolve(doc, layout, edit.ref, where), String(edit.ref)) : null;
      const need = (name) => {
        if (typeof edit[name] !== 'string') throw new EditError(`${where}: ${name} 값이 필요해요`);
        // 글 안의 \n은 문단 안 줄 바꿈으로 들어간다.
        return name === 'find' ? edit[name] : edit[name].replace(/\r\n?/g, '\n');
      };
      switch (op) {
        case 'replace': {
          const find = need('find');
          const replacement = need('with');
          if (find.length === 0) throw new EditError(`${where}: find가 비어 있어요`);
          let scope;
          if (target) scope = [target];
          else {
            scope = [];
            for (let number = 1; number <= layout.total; number++) {
              for (const entry of walk(doc, bodyAt(layout, number), `p${number}`)) {
                if (textOf(doc, entry.loc).includes(find)) scope.push(planFor(plans, doc, entry.loc, entry.ref));
              }
            }
          }
          const hits = scope.map((plan) => [plan, occurrences(plan.text, find)]).filter(([, found]) => found.length > 0);
          const total = hits.reduce((sum, [, found]) => sum + found.length, 0);
          if (total === 0) throw new EditError(`${where}: "${find}" 글을 찾지 못했어요`);
          if (total > 1 && edit.all !== true) {
            throw new EditError(`${where}: "${find}" 글이 ${total}군데 있어요(${hits.slice(0, 5).map(([plan]) => plan.ref).join(', ')} 등). 모두 바꾸려면 all을 true로, 하나만 바꾸려면 ref로 문단을 정하거나 find를 더 길게 적어 주세요`);
          }
          for (const [plan, found] of hits) for (const start of found) plan.changes.push({ start, length: find.length, text: replacement });
          notes.push(`"${find}" 글 ${total}군데를 바꿨어요`);
          break;
        }
        case 'set_text': {
          if (!target) throw new EditError(`${where}: ref 값이 필요해요`);
          target.changes.push({ start: 0, length: target.text.length, text: need('text') });
          notes.push(`${target.ref} 문단의 글을 바꿨어요`);
          break;
        }
        case 'insert': {
          const text = need('text');
          if (target) (edit.where === 'before' ? target.before : target.after).push(text);
          else if (edit.where === 'before') planFor(plans, doc, bodyAt(layout, 1), 'p1').before.push(text);
          else {
            appended ??= planFor(plans, doc, bodyAt(layout, layout.total), `p${layout.total}`);
            appended.after.push(text);
          }
          notes.push(target ? `${target.ref} ${edit.where === 'before' ? '앞' : '뒤'}에 문단을 넣었어요` : `문서 맨 ${edit.where === 'before' ? '앞' : '끝'}에 문단을 넣었어요`);
          break;
        }
        case 'delete': {
          if (!target) throw new EditError(`${where}: ref 값이 필요해요`);
          if (containersIn(doc, target.loc).length > 0) throw new EditError(`${where}: ${target.ref}에는 표나 글상자가 들어 있어서 지울 수 없어요`);
          target.remove = true;
          target.anchored = !inCell(target.loc) && controlCount(doc, target.loc) > 0;
          notes.push(`${target.ref} 문단을 지웠어요`);
          break;
        }
        case 'format': {
          if (!target) throw new EditError(`${where}: ref 값이 필요해요`);
          const props = charProps(doc, edit, where);
          if (edit.align !== undefined) {
            if (!ALIGN[edit.align]) throw new EditError(`${where}: align은 left, center, right, justify 가운데 하나예요`);
            target.paragraph = { ...(target.paragraph ?? {}), alignment: ALIGN[edit.align] };
          }
          if (Object.keys(props).length === 0 && edit.align === undefined) {
            throw new EditError(`${where}: 바꿀 서식(bold, italic, underline, strike, size, color, font, align)을 하나 이상 적어 주세요`);
          }
          if (Object.keys(props).length > 0) {
            if (typeof edit.find === 'string' && edit.find.length > 0) {
              const found = occurrences(target.text, edit.find);
              if (found.length === 0) throw new EditError(`${where}: ${target.ref}에서 "${edit.find}" 글을 찾지 못했어요`);
              for (const start of found) target.formats.push({ start, end: start + edit.find.length, props });
            } else if (target.text.length > 0) target.formats.push({ start: 0, end: target.text.length, props });
          }
          notes.push(`${target.ref} 문단의 서식을 바꿨어요`);
          break;
        }
        default:
          throw new EditError(`${where}: 한글 문서에서 쓸 수 있는 op는 replace, set_text, insert, delete, format과 표의 insert_rows, delete_rows, insert_columns, delete_columns예요`);
      }
    });

    for (const plan of plans.values()) {
      plan.changes.sort((a, b) => a.start - b.start);
      for (let i = 1; i < plan.changes.length; i++) {
        if (plan.changes[i - 1].start + plan.changes[i - 1].length > plan.changes[i].start) {
          throw new EditError(`${plan.ref}에서 고치기끼리 같은 글자를 건드려요. 나눠서 보내 주세요`);
        }
      }
      if (plan.remove && (plan.changes.length > 0 || plan.formats.length > 0 || plan.before.length > 0 || plan.after.length > 0)) {
        throw new EditError(`${plan.ref} 문단은 지우면서 함께 고칠 수 없어요`);
      }
      for (const text of [...plan.changes.map((c) => c.text), ...plan.before, ...plan.after]) {
        if (/[\u0000-\u0008\u000b-\u001f]/.test(text)) throw new EditError(`${plan.ref}에 넣을 글에 쓸 수 없는 제어 글자가 있어요`);
      }
    }
    return { plans: [...plans.values()], notes };
  }

  const insertText = (doc, loc, offset, text) => {
    if (text.length === 0) return;
    call(inCell(loc) ? doc.insertTextInCellByPath(loc.sec, loc.para, pathOf(loc), offset, text) : doc.insertText(loc.sec, loc.para, offset, text));
  };
  const deleteText = (doc, loc, offset, count) => {
    if (count === 0) return;
    call(inCell(loc) ? doc.deleteTextInCellByPath(loc.sec, loc.para, pathOf(loc), offset, count) : doc.deleteText(loc.sec, loc.para, offset, count));
  };
  const split = (doc, loc, offset) => {
    if (!inCell(loc)) return call(doc.splitParagraph(loc.sec, loc.para, offset));
    const last = loc.path.at(-1);
    // 경로로 나누는 길은 글상자를 받아 주지 않아서, 한 겹일 때는 개체·칸 번호로 나누는 길을 쓴다.
    return call(loc.path.length === 1
      ? doc.splitParagraphInCell(loc.sec, loc.para, last.controlIndex, last.cellIndex, last.cellParaIndex, offset)
      : doc.splitParagraphInCellByPath(loc.sec, loc.para, pathOf(loc), offset));
  };
  // 같은 칸(또는 같은 구역)에서 이 문단보다 step만큼 뒤에 있는 문단.
  const sibling = (loc, step) => (inCell(loc)
    ? { ...loc, path: [...loc.path.slice(0, -1), { ...loc.path.at(-1), cellParaIndex: loc.path.at(-1).cellParaIndex + step }] }
    : { ...loc, para: loc.para + step });

  function siblingCount(doc, loc) {
    return inCell(loc) ? doc.getCellParagraphCountByPath(loc.sec, loc.para, pathOf(loc)) : doc.getParagraphCount(loc.sec);
  }

  function apply(doc, plan) {
    const { loc } = plan;
    // 문단을 넣는 일부터 해서, 새 문단이 고치기 전 문단의 모양을 물려받게 한다.
    for (let i = plan.after.length - 1; i >= 0; i--) {
      split(doc, loc, length(doc, loc));
      insertText(doc, sibling(loc, 1), 0, plan.after[i]);
    }
    let self = loc;
    for (const text of plan.before) {
      // 맨 앞에서 나누면 원래 글이 다음 문단으로 내려가고, 이 자리에는 같은 모양의 빈 문단이 남는다.
      split(doc, self, 0);
      insertText(doc, self, 0, text);
      self = sibling(self, 1);
    }
    for (const { start, end, props } of plan.formats) {
      call(inCell(self)
        ? doc.applyCharFormatInCellByPath(self.sec, self.para, pathOf(self), start, end, JSON.stringify(props))
        : doc.applyCharFormat(self.sec, self.para, start, end, JSON.stringify(props)));
    }
    if (plan.paragraph) {
      call(inCell(self)
        ? doc.applyParaFormatInCellByPath(self.sec, self.para, pathOf(self), JSON.stringify(plan.paragraph))
        : doc.applyParaFormat(self.sec, self.para, JSON.stringify(plan.paragraph)));
    }
    // 뒤에서부터 바꿔서 앞쪽 자리가 밀리지 않게 한다.
    for (let i = plan.changes.length - 1; i >= 0; i--) {
      const { start, length: count, text } = plan.changes[i];
      // 문단 맨 앞을 바꿀 때는 새 글을 먼저 넣어야 지워질 글자의 모양을 물려받는다.
      if (start > 0 || count === 0) {
        deleteText(doc, self, start, count);
        insertText(doc, self, start, text);
      } else {
        insertText(doc, self, count, text);
        deleteText(doc, self, 0, count);
      }
    }
    if (plan.remove) {
      // 칸이나 구역에 하나뿐인 문단은 없앨 수 없어서 글만 비운다.
      if (siblingCount(doc, loc) === 1) deleteText(doc, loc, 0, length(doc, loc));
      else if (!inCell(loc) && !plan.anchored) call(doc.deleteParagraph(loc.sec, loc.para));
      else if (!inCell(loc)) {
        // 구역 정의나 그림 같은 개체가 매인 문단은 통째로 지우면 개체도 사라진다. 글만 비우고 다음 문단을 끌어올려 개체를 남긴다.
        deleteText(doc, loc, 0, length(doc, loc));
        if (loc.para + 1 < doc.getParagraphCount(loc.sec)) call(doc.mergeParagraph(loc.sec, loc.para + 1));
      } else {
        // 칸 안에서는 앞 문단의 끝부터 이 문단의 끝까지(첫 문단이면 다음 문단의 처음까지)를 지운다.
        const index = loc.path.at(-1).cellParaIndex;
        const [from, to] = index > 0 ? [sibling(loc, -1), loc] : [loc, sibling(loc, 1)];
        call(doc.deleteRangeInCellByPath(loc.sec, loc.para, pathOf(loc),
          from.path.at(-1).cellParaIndex, index > 0 ? length(doc, from) : 0, to.path.at(-1).cellParaIndex, index > 0 ? length(doc, to) : 0));
      }
    }
  }

  // 여러 고치기를 엔진의 묶음(beginBatch·endBatch) 안에서 한다. 엔진은 묶음이 끝날 때 한 번만 다시 배치한다.
  function inBatch(doc, work) {
    if (typeof doc.beginBatch !== 'function' || typeof doc.endBatch !== 'function') return work();
    doc.beginBatch();
    try {
      return work();
    } finally {
      doc.endBatch();
    }
  }

  // 문서의 뒤쪽 문단부터 고쳐야 앞쪽 문단의 번호가 밀리지 않는다.
  function order(a, b) {
    if (a.loc.sec !== b.loc.sec) return b.loc.sec - a.loc.sec;
    if (a.loc.para !== b.loc.para) return b.loc.para - a.loc.para;
    const [x, y] = [a.loc.path, b.loc.path];
    for (let i = 0; i < Math.max(x.length, y.length); i++) {
      // 표를 품은 바깥 문단은 안쪽 칸들을 다 고친 뒤에 고친다.
      if (i >= x.length) return 1;
      if (i >= y.length) return -1;
      for (const key of ['controlIndex', 'cellIndex', 'cellParaIndex']) {
        if (x[i][key] !== y[i][key]) return y[i][key] - x[i][key];
      }
    }
    return 0;
  }

  // ---- 표의 행·열 고치기
  //
  // ref는 표 칸 안의 문단이고, 그 칸이 든 행·열을 기준으로 넣거나 지운다. 모든 ref는 고치기 전 문서로 풀어 두고,
  // 뒤쪽 행·열부터 바꿔서 앞쪽 번호가 밀리지 않게 한다(tableOrder). 편집기는 본문에 놓인 표만 행·열을 바꾸게 해 준다.

  function tableCount(edit, where, values) {
    const count = edit.count === undefined ? Math.max(1, values?.length ?? 1) : Number(edit.count);
    if (!Number.isInteger(count) || count < 1 || count > MAX_TABLE_COUNT) throw new EditError(`${where}: count는 1~${MAX_TABLE_COUNT}이어야 해요`);
    return count;
  }

  function rowValues(edit, where, cols) {
    if (edit.values === undefined) return null;
    const rows = Array.isArray(edit.values) && edit.values.every((row) => !Array.isArray(row)) ? [edit.values] : edit.values;
    if (!Array.isArray(rows) || !rows.every(Array.isArray)) throw new EditError(`${where}: values는 행들의 배열이어야 해요(예: [["가", "나"]])`);
    if (rows.some((row) => row.length > cols)) throw new EditError(`${where}: 표가 ${cols}열인데 values의 한 행에 그보다 많은 값이 있어요`);
    const text = rows.map((row) => row.map((value) => String(value ?? '').replace(/\r\n?/g, '\n')));
    if (text.flat().some((value) => /[\u0000-\u0008\u000b-\u001f]/.test(value))) throw new EditError(`${where}: values에 쓸 수 없는 제어 글자가 있어요`);
    return text;
  }

  function planTable(doc, edits) {
    const layout = sections(doc);
    const plans = edits.map((edit, number) => {
      const op = String(edit?.op ?? '');
      const where = `${number + 1}번째 고치기(${op})`;
      if (edit.ref === undefined || edit.ref === null) throw new EditError(`${where}: 표 칸 안 문단의 ref(p3.t1.r2c1.p1 등)가 필요해요`);
      const loc = resolve(doc, layout, edit.ref, where);
      if (!inCell(loc)) throw new EditError(`${where}: ${edit.ref}는 표 칸 안의 문단이 아니에요. p3.t1.r2c1.p1처럼 칸 안 문단의 ref를 주세요`);
      if (loc.path.length > 1) throw new EditError(`${where}: 표 안에 든 표는 행·열을 바꿀 수 없어요`);
      const { controlIndex, cellIndex } = loc.path[0];
      const table = containersIn(doc, { sec: loc.sec, para: loc.para, path: [] }).find((c) => c.control === controlIndex);
      const cell = table?.kind === 'table' ? table.cells.find((c) => c.cell === cellIndex) : null;
      if (!cell) throw new EditError(`${where}: ${edit.ref}는 글상자 안의 문단이에요. 표 칸 안 문단의 ref를 주세요`);
      const rows = op.endsWith('_rows');
      if (edit.values !== undefined && op !== 'insert_rows') throw new EditError(`${where}: values는 insert_rows에만 쓸 수 있어요`);
      const values = op === 'insert_rows' ? rowValues(edit, where, table.cols) : null;
      const count = tableCount(edit, where, values);
      const size = rows ? table.rows : table.cols;
      const index = rows ? cell.row : cell.col;
      const remove = op.startsWith('delete');
      if (remove && index + count > size) throw new EditError(`${where}: ${index + 1}번째부터 ${count}개를 지우려는데 표는 ${size}${rows ? '행' : '열'}이에요`);
      if (remove && count >= size) throw new EditError(`${where}: 표의 ${rows ? '행' : '열'}을 모두 지울 수는 없어요`);
      if (values && values.length > count) throw new EditError(`${where}: 넣을 행이 ${count}개인데 values는 ${values.length}행이에요`);
      const after = edit.where !== 'before';
      // 바꾸는 자리: 지우기는 지울 첫 번호, 넣기는 넣은 행·열이 들어가는 번호.
      const at = remove ? index : index + (after ? 1 : 0);
      const ref = `p${layout.list[loc.sec].start + loc.para + 1}.t${controlIndex + 1}`;
      const kind = rows ? '행' : '열';
      const note = remove
        ? `${ref} 표의 ${index + 1}${kind}부터 ${count}개를 지웠어요`
        : `${ref} 표의 ${index + 1}${kind} ${after ? (rows ? '아래' : '오른쪽') : (rows ? '위' : '왼쪽')}에 ${kind} ${count}개를 넣었어요`;
      return { op, sec: loc.sec, para: loc.para, control: controlIndex, rows, remove, index, at, count, after, values, ref, note };
    });
    // 같은 표의 같은 줄(행이나 열)에서 겹치는 고치기는 어느 쪽 번호로 읽어야 할지 모호하므로 거절한다.
    for (let i = 0; i < plans.length; i++) {
      for (let j = i + 1; j < plans.length; j++) {
        const [a, b] = [plans[i], plans[j]];
        if (a.sec !== b.sec || a.para !== b.para || a.control !== b.control || a.rows !== b.rows) continue;
        const span = (p) => (p.remove ? [p.at, p.at + p.count] : [p.at, p.at]);
        const [[a0, a1], [b0, b1]] = [span(a), span(b)];
        if (a0 < b1 + (b.remove ? 0 : 1) && b0 < a1 + (a.remove ? 0 : 1)) {
          throw new EditError(`${a.ref} 표에서 ${i + 1}번째와 ${j + 1}번째 고치기가 같은 ${a.rows ? '행' : '열'} 자리를 건드려요. 나눠서 보내 주세요`);
        }
      }
    }
    return plans;
  }

  // 칸 하나의 첫 문단 글을 바꾼다.
  function setCellText(doc, sec, para, path, text) {
    const at = JSON.stringify(path);
    const count = doc.getCellParagraphLengthByPath(sec, para, at);
    if (count > 0) call(doc.deleteTextInCellByPath(sec, para, at, 0, count));
    if (text.length > 0) call(doc.insertTextInCellByPath(sec, para, at, 0, text));
  }

  function fillRows(doc, plan) {
    const first = JSON.stringify([{ controlIndex: plan.control, cellIndex: 0, cellParaIndex: 0 }]);
    const size = JSON.parse(doc.getTableDimensionsByPath(plan.sec, plan.para, first));
    for (let cell = 0; cell < size.cellCount; cell++) {
      const path = [{ controlIndex: plan.control, cellIndex: cell, cellParaIndex: 0 }];
      const info = JSON.parse(doc.getCellInfoByPath(plan.sec, plan.para, JSON.stringify(path)));
      const values = plan.values[info.row - plan.at];
      if (values && info.col < values.length) setCellText(doc, plan.sec, plan.para, path, values[info.col]);
    }
  }

  function applyTable(doc, plan) {
    const { sec, para, control } = plan;
    for (let i = 0; i < plan.count; i++) {
      if (plan.remove) call(plan.rows ? doc.deleteTableRow(sec, para, control, plan.index) : doc.deleteTableColumn(sec, para, control, plan.index));
      else call(plan.rows ? doc.insertTableRow(sec, para, control, plan.index, plan.after) : doc.insertTableColumn(sec, para, control, plan.index, plan.after));
    }
    if (plan.values) fillRows(doc, plan);
  }

  // 문서의 뒤쪽 표부터, 같은 표에서는 행을 먼저(새 행의 값이 고치기 전 열 번호대로 들어가게) 뒤쪽부터 바꾼다.
  const tableOrder = (a, b) => b.sec - a.sec || b.para - a.para || b.control - a.control || Number(b.rows) - Number(a.rows) || b.at - a.at;

  async function editTables(facade, edits) {
    const plans = facade.read((doc) => planTable(doc, edits));
    let failed = null;
    try {
      facade.transaction('edit-table', (tx) => {
        const doc = tx.doc();
        inBatch(doc, () => {
          for (const plan of [...plans].sort(tableOrder)) {
            try {
              applyTable(doc, plan);
            } catch (error) {
              failed = `${plan.ref} 표를 고치지 못해서 아무것도 바꾸지 않았어요: ${error?.message ?? error}`;
              throw error;
            }
          }
        });
      });
    } catch (error) {
      throw new EditError(failed ?? `고치지 못했어요: ${error?.message ?? error}`);
    }
    revision++;
    return { notes: plans.map((plan) => plan.note), restructured: true };
  }

  async function edit(edits) {
    if (!Array.isArray(edits) || edits.length === 0) throw new EditError('edits에 고칠 것을 하나 이상 적어 주세요');
    const facade = await connect();
    const tables = edits.filter((e) => TABLE_OPS.has(String(e?.op ?? ''))).length;
    if (tables > 0 && tables < edits.length) {
      throw new EditError('표의 행·열을 넣거나 지우는 고치기(insert_rows 등)는 칸 번호를 바꾸므로 다른 고치기와 나눠서 보내 주세요');
    }
    if (tables > 0) return editTables(facade, edits);
    const planned = facade.read((doc) => build(doc, edits));
    const restructured = planned.plans.some((plan) => plan.remove || plan.before.length > 0 || plan.after.length > 0);
    // 묶음 안에서 하나라도 실패하면 편집기가 문서를 묶음 전으로 되돌린다. 편집기는 이유를 감춰서 여기서 잡아 둔다.
    let failed = null;
    try {
      facade.transaction('edit', (tx) => {
        const doc = tx.doc();
        inBatch(doc, () => {
          for (const plan of planned.plans.sort(order)) {
            try {
              apply(doc, plan);
            } catch (error) {
              failed = `${plan.ref} 문단을 고치지 못해서 아무것도 바꾸지 않았어요: ${error?.message ?? error}`;
              throw error;
            }
          }
        });
      });
    } catch (error) {
      throw new EditError(failed ?? `고치지 못했어요: ${error?.message ?? error}`);
    }
    revision++;
    return { notes: planned.notes, restructured };
  }

  return { read, edit };
}
