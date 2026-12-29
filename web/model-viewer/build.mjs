// 3D 모델 보기 페이지를 묶는다. 결과는 vendor/editors/model/(앱의 editors\model\로 복사됨)에 놓인다.
// STEP을 읽는 엔진(occt-import-js, LGPL)은 바꿔 끼울 수 있게 묶지 않고 받은 파일 그대로 occt/에 둔다.
import { build } from 'esbuild';
import { copyFileSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const out = process.argv[2] ?? join(here, '..', '..', 'vendor', 'editors', 'model');
const packages = join(here, 'node_modules');
rmSync(out, { recursive: true, force: true });
for (const folder of ['occt', 'licenses']) mkdirSync(join(out, folder), { recursive: true });

const shared = { bundle: true, minify: true, target: 'chrome120', logLevel: 'warning' };
await build({ ...shared, entryPoints: { viewer: join(here, 'src', 'main.js') }, format: 'esm', outdir: out });
await build({ ...shared, entryPoints: { reader: join(here, 'src', 'reader.js'), engine: join(here, 'src', 'engine.js') }, format: 'iife', outdir: out });
await build({ ...shared, entryPoints: { viewer: join(here, 'src', 'viewer.css') }, outdir: out });

const engine = join(packages, 'occt-import-js', 'dist');
for (const file of ['occt-import-js.js', 'occt-import-js.wasm']) copyFileSync(join(engine, file), join(out, 'occt', file));

// 라이선스 고지
copyFileSync(join(engine, 'license.occt-import-js.txt'), join(out, 'licenses', 'occt-import-js-LICENSE.txt'));
copyFileSync(join(engine, 'license.occt.txt'), join(out, 'licenses', 'opencascade-LICENSE.txt'));
copyFileSync(join(packages, 'three', 'LICENSE'), join(out, 'licenses', 'three-LICENSE.txt'));
// three.js에 들어 있는 fflate(3MF의 압축을 푼다)는 고지 파일이 따로 없다. 같은 MIT라 저작권자만 바꿔 적는다.
const mit = readFileSync(join(packages, 'three', 'LICENSE'), 'utf8');
writeFileSync(join(out, 'licenses', 'fflate-LICENSE.txt'), mit.replace(/^Copyright .*$/m, 'Copyright (c) 2023 Arjun Barrett'));
const version = (name) => JSON.parse(readFileSync(join(packages, name, 'package.json'), 'utf8')).version;
writeFileSync(join(out, 'VERSION.txt'), `occt-import-js ${version('occt-import-js')} (github.com/kovacsv/occt-import-js), three.js ${version('three')}\n`);
console.log(`model viewer -> ${out}`);
