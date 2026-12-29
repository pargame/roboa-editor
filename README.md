# 로보아 에디터 (roboa-editor)

동영상·사진·문서·표를 한 창에서 보고 고치고, 3D 모델(STEP·3MF)도 여는 Windows 편집기다. 로보아 직원이 한글·Office·뷰어 대신 쓰는 사내 표준 편집기이자, 사람과 AI가 같은 파일을 함께 고치는 편집기를 목표로 한다. 지금 되는 범위는 트리의 첫 화면에 있다.

## 받기

[GitHub 릴리스](https://github.com/pargame/roboa-editor/releases/latest)의 `RoboaEditor.exe` 하나만 받아 두 번 누른다. 고를 것 없이 설치되고 바로 열리며, 그 뒤로는 바탕화면이나 시작 메뉴의 바로 가기로 연다. 지울 때는 Windows 설정의 앱 목록에서 제거한다. 서명하지 않은 파일이라 처음 실행할 때 "Windows의 PC 보호" 창이 나오면 [추가 정보] → [실행]을 누른다.

## 설명은 드릴다운 트리에 있다

사용법, 구조, 플러그인, 업데이트, 개발과 릴리스는 모두 `docs/`의 트리 하나(`roboa-editor.json`)에 있다. 사람과 AI가 같은 트리를 본다. 이 저장소에 설명용 마크다운을 따로 두지 않는다.

| 1층 블록 | 내용 |
|---|---|
| `shell`, `view`, `edit`, `out` | 창과 탭, 열고 보기, 고치기, 변환과 인쇄 |
| `ai` | 앱 안 AI 채팅과 MCP 연동 |
| `plugin` | 플러그인 구조와 동영상·문서·엑셀 엔진 |
| `dist` | 받기와 설치·제거, 기본 앱 등록, 자동 업데이트, 앱이 남기는 파일 |
| `dev` | 저장소 지도, 빌드, 자동 점검, 고칠 때 지킬 것, 알파와 릴리스 |

- 사람: `docs/roboa-editor.html`을 내려받아 브라우저로 연다. 블록을 눌러 안으로 들어간다.
- AI: 독뷰(docview) 스킬의 `drilldown/tree.mjs`로 필요한 가지만 읽는다. 스킬이 없으면 `docs/roboa-editor.json`에서 블록 id로 찾는다.

```bash
node <독뷰 스킬>/drilldown/tree.mjs docs --depth 2    # 위 두 층 목차
node <독뷰 스킬>/drilldown/tree.mjs docs edit-table   # 블록 하나의 본문과 근거
node <독뷰 스킬>/drilldown/build.mjs docs .           # JSON을 고친 뒤 HTML 다시 만들기
```

코드를 바꾸면 해당 블록의 JSON을 고치고 다시 빌드해 JSON과 HTML을 함께 커밋한다.

## 빌드와 실행

.NET 10 SDK, Node.js(npm), git이 필요하다. libmpv, 한글·Word 웹 편집기, 3D 모델 보기 화면은 처음 빌드할 때 자동으로 준비한다.

```powershell
dotnet build
dotnet run --project src/RoboaEditor.App
dotnet run --project tests/RoboaEditor.Tests    # 자동 점검
```

## 라이선스

[GPL-3.0](LICENSE). 함께 배포하는 구성 요소의 라이선스와 고지 위치는 트리의 `dev-asset` 블록에 있다.
