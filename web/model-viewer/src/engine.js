// 형상을 읽는 일꾼. reader.js가 엔진과 작은 파일을 하나씩 보내면 화면에 그릴 모양으로 돌려준다.
import { geometry } from './model.js';

// 엔진(LGPL)은 묶지 않고 따로 둔 파일을 그대로 읽는다.
importScripts('occt/occt-import-js.js');

// 둥근 면을 나누는 각도(라디안). 엔진 기본값 0.5는 작은 구멍이 각져 보인다.
const PRECISION = { angularDeflection: 0.3 };

let compiled = null;
let engine = null;
const start = () => occtimportjs({
  instantiateWasm(imports, done) {
    WebAssembly.instantiate(compiled, imports).then((instance) => done(instance, compiled));
    return {};
  },
});

onmessage = async ({ data: { module, bytes, whole } }) => {
  if (module) {
    compiled = module;
    engine = start();
    return;
  }
  try {
    const result = (await engine).ReadStepFile(bytes, PRECISION);
    if (whole) return postMessage({ result });
    const shape = result.success ? geometry(result.meshes) : null;
    postMessage({ shape }, shape ? [shape.position, shape.normal, shape.index, shape.color, shape.edges].filter(Boolean).map((a) => a.buffer) : []);
  } catch {
    // 메모리가 모자라 멈춘 엔진은 다시 쓸 수 없다.
    engine = start();
    postMessage({ failed: true });
  }
};
