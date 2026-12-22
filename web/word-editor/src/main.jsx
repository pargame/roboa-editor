// 앱(WebEditorView)과 docx-editor.dev 사이를 잇는 페이지. 주고받는 길은 web/shared/host.js에 있다.
// 요청: load, export, saved, 그리고 AI 연동이 쓰는 read, edit(document.js).
import { useEffect, useRef, useState } from 'react';
import { createRoot } from 'react-dom/client';
import { DocxEditor, useFonts } from '@docx-editor.dev/react';
import { packagedFonts } from '@docx-editor.dev/fonts';
import '@docx-editor.dev/core/styles/editor.css';
import { forwardKeys, send, serve } from '../../shared/host.js';
import './chrome.css';
import { fitChromePill } from './chrome.js';
import { createDocumentAccess } from './document.js';

forwardKeys();

// Ctrl+휠로 확대·축소한다. 편집기는 Ctrl+= / Ctrl+- / Ctrl+0만 받으므로 휠은 여기서 배율로 바꾼다. 한 칸에 약 1.16배.
window.addEventListener('wheel', (e) => {
  const editor = (e.ctrlKey || e.metaKey) && bridge.editor?.current?.getEditor();
  if (!editor) return;
  e.preventDefault();
  e.stopImmediatePropagation();
  const zoom = Math.min(5, Math.max(0.25, editor.getZoom() * Math.exp(-e.deltaY * 0.0015)));
  editor.setZoom(Math.round(zoom * 100) / 100);
}, { capture: true, passive: false });

const saveKey = () => send({ kind: 'key', code: 'KeyS', ctrl: true, shift: false, alt: false });

function toBase64(bytes) {
  let text = '';
  for (let i = 0; i < bytes.length; i += 0x8000) text += String.fromCharCode.apply(null, bytes.subarray(i, i + 0x8000));
  return btoa(text);
}
const fromBase64 = (text) => Uint8Array.from(atob(text), (c) => c.charCodeAt(0));

// 앱의 요청을 React 화면 밖에서 받아 화면에 넘기는 자리.
const bridge = { open: null, editor: null, dirty: false, pendingLoad: null };
const setDirty = (value) => {
  if (bridge.dirty === value) return;
  bridge.dirty = value;
  send({ kind: 'dirty', dirty: value });
};
// AI 연동이 문서를 읽고 고치는 길.
const documents = createDocumentAccess(() => bridge.editor?.current?.getEditor() ?? null);

function App() {
  const ref = useRef(null);
  const [doc, setDoc] = useState(null);
  // Calibri·Cambria 같은 글꼴은 같은 너비의 공개 글꼴로 그리고, 맑은 고딕처럼 그 밖의 글꼴은 이 PC에 깔린 글꼴을 읽어 쓴다.
  const fonts = useFonts(packagedFonts());

  useEffect(() => {
    bridge.open = (next) => setDoc(next);
    bridge.editor = ref;
    send({ kind: 'ready' });
  }, []);

  if (!doc) return null;
  return (
    <DocxEditor
      key={doc.key}
      ref={ref}
      document={doc.bytes}
      title={doc.name}
      fonts={fonts}
      localFonts="read"
      mode="edit"
      colorMode="system"
      onSave={saveKey}
      onReady={() => {
        bridge.pendingLoad?.resolve({ pageCount: 0 });
        bridge.pendingLoad = null;
      }}
      onChange={(change) => {
        if (!change.source) setDirty(true);
      }}
    />
  );
}

const methods = {
  load({ name, data }) {
    bridge.dirty = false;
    return new Promise((resolve, reject) => {
      bridge.pendingLoad = { resolve, reject };
      bridge.open({ key: Date.now(), name, bytes: fromBase64(data) });
    });
  },
  async export() {
    const buffer = await bridge.editor.current?.save();
    if (!buffer) throw new Error('문서를 꺼내지 못했어요');
    return toBase64(new Uint8Array(buffer));
  },
  async saved() {
    setDirty(false);
    return true;
  },
  read: (params) => documents.read(params),
  edit(edits) {
    const result = documents.edit(edits);
    setDirty(true);
    return result;
  },
};

serve(methods);
createRoot(document.getElementById('root')).render(<App />);
fitChromePill();
