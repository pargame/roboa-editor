// 앱(WebEditorView)과 메시지를 주고받는 길. 앱이 보낸 요청({ id, method, params })을 methods에서 찾아 부르고
// 결과를 { kind: 'reply', id, ok, result | error }로 돌려준다. 그 밖에 알리는 것: ready, failed, dirty, key.
const host = window.chrome.webview;

export const send = (message) => host.postMessage(message);

// 앱이 맡는 단축키. 페이지 안에 포커스가 있으면 앱 창이 키를 받지 못하므로 여기서 가로채 넘긴다.
// e.code로 견주어 한글 입력 상태(예: Ctrl+ㄴ)에서도 같은 키로 본다.
const appKeys = new Set(['KeyS', 'KeyO', 'KeyP', 'KeyW', 'KeyT', 'KeyN', 'Tab', 'F4']);

/** plainKeys: Ctrl 없이도 앱에 넘길 키. escape: Esc를 페이지가 썼으면 true를 돌려주는 함수(쓰지 않았을 때만 앱에 알린다). */
export function forwardKeys({ plainKeys = [], escape = () => false } = {}) {
  const plain = new Set(['F11', ...plainKeys]);
  window.addEventListener('keydown', (e) => {
    const control = e.ctrlKey || e.metaKey;
    const take = (control && appKeys.has(e.code)) || plain.has(e.code);
    // Esc는 페이지의 대화상자도 닫아야 하므로 막지 않고 알리기만 한다(앱은 전체 화면일 때만 쓴다).
    if (!take && (e.code !== 'Escape' || escape())) return;
    if (take) {
      e.preventDefault();
      e.stopImmediatePropagation();
    }
    send({ kind: 'key', code: e.code, ctrl: control, shift: e.shiftKey, alt: e.altKey });
  }, true);
}

export function serve(methods) {
  host.addEventListener('message', async (event) => {
    const { id, method, params } = event.data ?? {};
    if (!methods[method]) return;
    try {
      send({ kind: 'reply', id, ok: true, result: await methods[method](params ?? {}) });
    } catch (error) {
      send({ kind: 'reply', id, ok: false, error: String(error?.message ?? error) });
    }
  });
  window.addEventListener('error', (e) => send({ kind: 'failed', message: String(e.message) }));
}
