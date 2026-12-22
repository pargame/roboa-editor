import { buildModel, toUtf8 } from './model.js';
import { placeMeshes, readStructure } from './structure.js';

// 엔진(LGPL)은 묶지 않고 따로 둔 파일을 그대로 읽는다.
importScripts('occt/occt-import-js.js');

// 둥근 면을 나누는 각도(라디안). 엔진 기본값 0.5는 작은 구멍이 각져 보인다.
const PRECISION = { angularDeflection: 0.3 };

// 이름과 구조를 못 읽어도 모양은 보여 준다.
function structureOf(bytes, result) {
  try {
    return placeMeshes(result, readStructure(new TextDecoder().decode(bytes)));
  } catch {
    return result.root;
  }
}

onmessage = async ({ data }) => {
  try {
    const engine = await occtimportjs({ locateFile: (name) => `occt/${name}` });
    const bytes = toUtf8(new Uint8Array(data));
    const result = engine.ReadStepFile(bytes, PRECISION);
    if (!result.success) throw new Error('STEP 파일로 읽을 수 없어요. 파일이 깨졌거나 다른 형식이에요');
    const model = buildModel(result, structureOf(bytes, result));
    if (!model) throw new Error('파일에 보여 줄 부품이 없어요. 부품을 다른 파일로 나눠 둔 조립 파일이면 한 파일로 합쳐 내보내 주세요');
    const buffers = model.parts.flatMap((p) => [p.position, p.normal, p.index, p.color, p.edges]).filter(Boolean).map((a) => a.buffer);
    postMessage({ model }, buffers);
  } catch (error) {
    // 엔진이 메모리가 모자라 멈추면 글이 아닌 것을 던진다.
    postMessage({ error: error instanceof Error && !(error instanceof WebAssembly.RuntimeError) ? error.message : '파일이 너무 크거나 복잡해서 읽지 못했어요' });
  }
};
