// Word 편집기 페이지를 묶는다. 결과는 vendor/editors/word/(앱의 editors\word\로 복사됨)에 놓인다.
// 글꼴 패키지는 글꼴 파일을 import.meta.url 기준 ../assets/로 찾으므로, 묶은 스크립트를 편집기 폴더 맨 위에 두고
// 글꼴 파일을 assets/에 복사한다(맨 위에서 ../는 다시 맨 위를 가리킨다).
import { build } from 'esbuild';
import { cpSync, mkdirSync, rmSync, writeFileSync, readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const out = process.argv[2] ?? join(here, '..', '..', 'vendor', 'editors', 'word');
rmSync(out, { recursive: true, force: true });
mkdirSync(out, { recursive: true });

await build({
  entryPoints: [join(here, 'src', 'main.jsx')],
  bundle: true,
  minify: true,
  format: 'esm',
  target: 'chrome120',
  jsx: 'automatic',
  outfile: join(out, 'editor.js'),
  define: { 'process.env.NODE_ENV': '"production"' },
  loader: { '.woff2': 'file', '.woff': 'file', '.ttf': 'file', '.svg': 'file', '.png': 'file' },
  logLevel: 'warning',
});

const fontsPackage = join(here, 'node_modules', '@docx-editor.dev', 'fonts');
cpSync(join(fontsPackage, 'assets'), join(out, 'assets'), { recursive: true });

// 라이선스 고지
const notices = join(out, 'licenses');
mkdirSync(notices, { recursive: true });
for (const name of ['react', 'core', 'fonts']) {
  const dir = join(here, 'node_modules', '@docx-editor.dev', name);
  cpSync(join(dir, 'LICENSE'), join(notices, `docx-editor-${name}-LICENSE.txt`));
}
cpSync(join(fontsPackage, 'THIRD_PARTY_NOTICES.md'), join(notices, 'docx-editor-fonts-THIRD_PARTY_NOTICES.md'));
cpSync(join(fontsPackage, 'licenses'), join(notices, 'fonts'), { recursive: true });
cpSync(join(here, 'node_modules', 'react', 'LICENSE'), join(notices, 'react-LICENSE.txt'));
const version = JSON.parse(readFileSync(join(here, 'node_modules', '@docx-editor.dev', 'react', 'package.json'), 'utf8')).version;
writeFileSync(join(out, 'VERSION.txt'), `docx-editor.dev ${version}, React ${JSON.parse(readFileSync(join(here, 'node_modules', 'react', 'package.json'), 'utf8')).version}\n`);
console.log(`word editor -> ${out}`);
