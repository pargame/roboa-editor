// 부품을 three.js로 그린다. 바뀐 것이 있을 때만 그린다.
import {
  BufferAttribute, BufferGeometry, Color, DirectionalLight, DoubleSide, Group, LineBasicMaterial, LineSegments, Mesh,
  MeshStandardMaterial, NeutralToneMapping, Object3D, PMREMGenerator, Raycaster, Scene, Vector2, Vector3, WebGLRenderer,
} from 'three';
import { TransformControls } from 'three/addons/controls/TransformControls.js';
import { RoomEnvironment } from 'three/addons/environments/RoomEnvironment.js';
import { centerOf, reachOf, shift, union } from './box.js';
import { calm, createCamera } from './camera.js';
import { explosion, usualAxis } from './explode.js';
import { follow } from './glide.js';

// 이만큼 안에서 눌렀다 떼면 돌린 것이 아니라 고른 것으로 본다.
const CLICK_SLOP = 5;
// 부품이 옮겨 갈 자리를, 모델이 세우기를, 나머지가 흐려지는 정도가 뒤따르는 늦음(ms).
const LAG = { place: 110, tilt: 150, ghost: 90 };
// 옮겨 갈 자리까지 이만큼 남으면 닿은 것으로 본다(모델 크기에 대한 비율).
const CLOSE = 1e-4;
// 화살표가 앞뒤로 차지하는 깊이(카메라와의 거리에 대한 비율)
const ARROW_DEPTH = 0.1;
// 하나만 볼 때 나머지 부품의 진하기
const GHOST = 0.05;

export function createStage(canvas, { onPick, onFocus, onHover, onTurn, onMove }) {
  const renderer = new WebGLRenderer({ canvas, antialias: true, alpha: true });
  renderer.setPixelRatio(Math.min(window.devicePixelRatio, 2));
  renderer.toneMapping = NeutralToneMapping;
  const scene = new Scene();
  scene.environment = new PMREMGenerator(renderer).fromScene(new RoomEnvironment(), 0.04).texture;
  scene.environmentIntensity = 0.95;
  const lamp = new DirectionalLight(0xffffff, 2.1);
  scene.add(lamp, lamp.target);

  const surface = (options) => new MeshStandardMaterial({
    vertexColors: true, metalness: 0.08, roughness: 0.55, side: DoubleSide,
    polygonOffset: true, polygonOffsetFactor: 1, polygonOffsetUnits: 1, ...options,
  });
  const line = (color, opacity, options) => new LineBasicMaterial({ color, transparent: true, opacity, ...options });
  // 부품의 모습마다 면과 모서리 선. 고른 부품은 강조색으로 빛나고, 포인터가 올라간 부품은 옅게 빛난다.
  const looks = {
    plain: { face: surface(), edge: line(0x101216, 0.45) },
    hovered: { face: surface({ emissiveIntensity: 0.2 }), edge: line(0x101216, 0.6) },
    picked: { face: surface({ emissiveIntensity: 0.55 }), edge: line(0x101216, 0.6) },
    ghost: { face: surface({ transparent: true, depthWrite: false, vertexColors: false, color: 0x8a8f98 }), edge: line(0x8a8f98, 0.1, { depthWrite: false }) },
  };
  const solid = new Set([looks.plain, looks.hovered, looks.picked].map((look) => look.face));

  let root = null;
  let parts = [];
  // 묶음마다 축에 따라 끝까지 벌렸을 때 부품이 옮겨 갈 거리와, 맞는 축. 부품의 크기가 바뀌면 비운다.
  let layouts = new Map();
  // 제자리에서 지금 떨어진 거리(offsets)가 떨어질 거리(places)를 뒤따른다. moving은 아직 닿지 않았는지다.
  let offsets = [];
  let places = [];
  let moving = false;
  let shown = [];
  // 지금 값과 뒤따르는 목표
  const now = { tilt: 0, ghost: GHOST };
  const goal = { ...now };

  let queued = false;
  function redraw() {
    if (queued) return;
    queued = true;
    requestAnimationFrame((time) => {
      queued = false;
      advance(time);
      draw();
    });
  }

  const boxAt = (i) => shift(parts[i].box, offsets[i]);
  const cornersOf = (numbers) => numbers.flatMap((i) => {
    const box = boxAt(i);
    return [0, 1, 2, 3, 4, 5, 6, 7].map((c) => new Vector3(box[c & 1 ? 3 : 0], box[c & 2 ? 4 : 1], box[c & 4 ? 5 : 2]).applyQuaternion(root.quaternion));
  });
  const eye = createCamera(canvas, { cornersOf, pointAt, redraw });

  // 고른 것(grip)의 가운데에 뜨는 화살표. 모델의 축 하나를 따라 당기면 움직인 만큼 onMove로 알린다.
  const arrows = new TransformControls(eye.camera, canvas);
  Object.assign(arrows, { space: 'local', showXY: false, showYZ: false, showXZ: false });
  scene.add(arrows.getHelper());
  const handle = new Object3D(), held = new Vector3();
  let grip = [];
  arrows.addEventListener('change', redraw);
  arrows.addEventListener('dragging-changed', ({ value }) => {
    eye.controls.enabled = !value;
    held.copy(handle.position);
  });
  arrows.addEventListener('objectChange', () => {
    const step = handle.position.clone().sub(held).toArray();
    held.copy(handle.position);
    onMove(step);
  });

  let last = null;
  function advance(time) {
    const late = Object.keys(goal).filter((key) => now[key] !== goal[key]);
    if (late.length > 0 || moving) {
      const elapsed = last === null ? 0 : time - last;
      eye.follow(() => {
        for (const key of late) now[key] = calm.matches ? goal[key] : follow(now[key], goal[key], elapsed, LAG[key]);
        if (moving) approach(calm.matches ? 0 : Math.exp(-elapsed / LAG.place));
        arrange();
      });
      last = time;
      redraw();
    } else last = null;
    eye.advance(time);
  }

  /** 옮겨 갈 자리까지 남은 거리를 rest배로 줄인다. 모든 부품이 같은 비율로 가므로 놓인 순서가 바뀌지 않는다. */
  function approach(rest) {
    let farthest = 0;
    offsets = offsets.map((offset, i) => offset.map((v, k) => {
      const left = (v - places[i][k]) * rest;
      farthest = Math.max(farthest, Math.abs(left));
      return places[i][k] + left;
    }));
    if (farthest > reachOf(union(parts.map(({ box }) => box))) * CLOSE) return;
    offsets = places;
    moving = false;
  }

  /** 지금 값대로 부품을 옮기고 모델을 세우고 나머지를 흐린다. */
  function arrange() {
    if (!root) return;
    root.rotation.x = now.tilt;
    root.updateMatrixWorld();
    parts.forEach(({ holder }, i) => holder.position.set(...offsets[i]));
    if (grip.length > 0 && !arrows.dragging) handle.position.set(...centerOf(union(grip.map(boxAt))));
    looks.ghost.face.opacity = now.ghost;
  }

  function draw() {
    const { camera, controls } = eye;
    if (shown.length > 0) {
      // 앞뒤로 모델만 담아야 겹친 면이 얼룩지지 않는다.
      const forward = camera.getWorldDirection(new Vector3());
      let near = Infinity, far = 0;
      for (const p of cornersOf(shown)) {
        const depth = p.sub(camera.position).dot(forward);
        near = Math.min(near, depth);
        far = Math.max(far, depth);
      }
      if (grip.length > 0) {
        const depth = handle.getWorldPosition(new Vector3()).sub(camera.position).dot(forward);
        near = Math.min(near, depth * (1 - ARROW_DEPTH));
        far = Math.max(far, depth * (1 + ARROW_DEPTH));
      }
      camera.far = Math.max(far * 1.02, 0.01);
      camera.near = Math.max(near * 0.98, camera.far / 5000);
      camera.updateProjectionMatrix();
    }
    const distance = camera.position.distanceTo(controls.target);
    lamp.position.copy(camera.position).add(new Vector3(-0.35, 0.35, 0).applyQuaternion(camera.quaternion).multiplyScalar(distance));
    lamp.target.position.copy(controls.target);
    renderer.render(scene, camera);
    if (!root) return;
    const seen = camera.quaternion.clone().invert().multiply(root.quaternion);
    onTurn([[1, 0, 0], [0, 1, 0], [0, 0, 1]].map((v) => new Vector3(...v).applyQuaternion(seen).toArray()));
  }

  /** 새 모델. 부품의 자리만 있고 형상은 add로 하나씩 들어온다. measure와 같은 것을 돌려준다. */
  function open(model) {
    grip = [];
    arrows.detach();
    if (root) {
      scene.remove(root);
      root.traverse((o) => o.geometry?.dispose());
    }
    root = new Group();
    root.add(handle);
    parts = model.parts.map((part) => {
      // 벌리는 거리는 모델의 좌표로 재므로 자리보다 바깥에 둔다.
      const holder = new Group();
      root.add(holder);
      return { ...part, holder, mesh: null };
    });
    Object.assign(now, { tilt: 0, ghost: GHOST });
    Object.assign(goal, now);
    scene.add(root);
    offsets = places = parts.map(() => [0, 0, 0]);
    moving = false;
    return measure();
  }

  /** 부품의 크기가 바뀌었을 때 벌릴 거리를 다시 재게 하고, 묶음에 맞는 벌리는 축을 알려 주는 함수(usual)를 돌려준다. 옮겨 갈 자리는 다음 paint에서 바뀐다. */
  function measure() {
    layouts = new Map();
    return { usual: (node) => layoutOf(node).usual ??= usualAxis(partsOf(node)) };
  }

  const partsOf = (node) => node.parts.map((n) => parts[n]);
  function layoutOf(node) {
    if (!layouts.has(node)) layouts.set(node, { usual: null, along: new Map() });
    return layouts.get(node);
  }
  function movesOf(node, axis) {
    const { along } = layoutOf(node);
    if (!along.has(axis)) along.set(axis, explosion(partsOf(node), axis));
    return along.get(axis);
  }

  function add({ position, normal, index, edges, colors }, placed) {
    const edge = new BufferGeometry().setAttribute('position', new BufferAttribute(edges, 3));
    const base = new BufferGeometry().setAttribute('position', new BufferAttribute(position, 3)).setIndex(new BufferAttribute(index, 1));
    if (normal) base.setAttribute('normal', new BufferAttribute(normal, 3));
    else base.computeVertexNormals();
    const painted = new Map([...colors].map(([key, color]) => {
      const geometry = new BufferGeometry().setIndex(base.index).setAttribute('color', new BufferAttribute(color, 3));
      for (const name of ['position', 'normal']) geometry.setAttribute(name, base.getAttribute(name));
      return [key, geometry];
    }));
    for (const { number, box, center, color } of placed) {
      const part = parts[number];
      Object.assign(part, { box, center });
      part.mesh = new Mesh(painted.get(color), looks.plain.face);
      part.outline = new LineSegments(edge, looks.plain.edge);
      part.mesh.userData.number = number;
      part.mesh.add(part.outline);
      // 3MF의 자리는 기울이기(shear)도 담을 수 있어 옮기기·돌리기·키우기로 나누지 않고 그대로 쓴다.
      part.mesh.matrixAutoUpdate = false;
      part.mesh.matrix.fromArray(part.matrix);
      part.holder.add(part.mesh);
    }
  }

  let wasGhost = false;
  function paint(state) {
    const chosen = new Set(state.selection?.parts), hovered = new Set(state.hover?.parts), kept = state.focus && new Set(state.focus.parts);
    let ghost = false;
    shown = [];
    parts.forEach(({ holder, mesh, outline }, i) => {
      holder.visible = !state.hidden.has(i);
      if (!holder.visible) return;
      shown.push(i);
      const look = kept && !kept.has(i) ? 'ghost' : !kept && chosen.has(i) ? 'picked' : hovered.has(i) ? 'hovered' : 'plain';
      ghost ||= look === 'ghost';
      if (!mesh) return;
      mesh.material = looks[look].face;
      outline.material = looks[look].edge;
    });
    // 서서히 흐려진다.
    if (ghost && !wasGhost) now.ghost = 1;
    wasGhost = ghost;
    place(state);
    // 전체를 골랐으면 옮길 까닭이 없다.
    grip = chosen.size < parts.length ? shown.filter((i) => chosen.has(i)) : [];
    if (grip.length === 0) arrows.detach();
    else if (!arrows.object) arrows.attach(handle);
    arrange();
    goal.tilt = state.up ? Math.PI / 2 : 0;
    redraw();
  }

  /** 부품마다 옮겨 갈 자리를 정한다. 전체와 묶음을 함께 벌리면 거리를 더한다. 화살표로 당기는 것은 포인터에 바로 붙어 간다. */
  let placed = {};
  function place({ spreads, moved }) {
    if (placed.layouts === layouts && placed.spreads === spreads && placed.moved === moved) return;
    placed = { layouts, spreads, moved };
    places = moved.map((move) => [...move]);
    for (const [node, { amount, axis }] of spreads) {
      if (amount > 0) movesOf(node, axis).forEach((move, at) => move.forEach((v, k) => { places[node.parts[at]][k] += v * amount; }));
    }
    if (arrows.dragging) {
      offsets = [...offsets];
      for (const i of grip) offsets[i] = places[i];
    }
    moving = true;
  }

  const raycaster = new Raycaster();
  function hit(e) {
    const area = canvas.getBoundingClientRect();
    return hitAt((e.clientX - area.left) / area.width, (e.clientY - area.top) / area.height);
  }

  /** 화면의 이 자리(왼쪽 위 0,0부터 오른쪽 아래 1,1까지)에 보이는 부품. */
  const hitAt = (x, y) => strike(x, y)?.object.userData.number ?? null;

  function strike(x, y) {
    raycaster.setFromCamera(new Vector2(x * 2 - 1, 1 - y * 2), eye.camera);
    // 흐린 부품은 지나쳐 안쪽 부품을 고른다.
    const targets = shown.map((i) => parts[i].mesh).filter((mesh) => mesh && solid.has(mesh.material));
    return raycaster.intersectObjects(targets, false)[0] ?? null;
  }

  /** 화면의 이 자리에 보이는 부품의 점. 빈 곳이면 화면에서 가장 가까운 부품의 가운데이고, 앞에 부품이 없으면 null이다. */
  function pointAt(x, y) {
    const struck = strike(x, y);
    if (struck) return struck.point;
    const { camera } = eye, forward = camera.getWorldDirection(new Vector3());
    let nearest = { away: Infinity, middle: null };
    for (const i of shown) {
      if (parts[i].mesh && !solid.has(parts[i].mesh.material)) continue;
      const middle = new Vector3(...centerOf(boxAt(i))).applyQuaternion(root.quaternion);
      if (middle.clone().sub(camera.position).dot(forward) <= 0) continue;
      const seen = middle.clone().project(camera);
      const away = Math.hypot((seen.x - (x * 2 - 1)) * camera.aspect, seen.y - (1 - y * 2));
      if (away < nearest.away) nearest = { away, middle };
    }
    return nearest.middle;
  }

  // 포인터 아래의 부품은 화면을 그릴 때마다 한 번만 찾는다. 돌리거나 옮기는 중에는 찾지 않는다.
  let over = null;
  function hover(e) {
    if (over === null) requestAnimationFrame(() => {
      const at = over;
      over = null;
      if (at) onHover(at.buttons === 0 && !arrows.axis ? hit(at) : null, at);
    });
    over = e;
  }
  canvas.addEventListener('pointermove', (e) => { if (e.pointerType !== 'touch') hover(e); });
  canvas.addEventListener('pointerleave', () => {
    if (over) over = false;
    onHover(null);
  });

  let down = null;
  canvas.addEventListener('pointerdown', (e) => { down = e.button === 0 && !arrows.axis ? [e.clientX, e.clientY] : null; });
  canvas.addEventListener('pointerup', (e) => {
    if (down && Math.hypot(e.clientX - down[0], e.clientY - down[1]) < CLICK_SLOP) onPick(hit(e));
    down = null;
  });
  canvas.addEventListener('dblclick', (e) => { if (!arrows.axis) onFocus(hit(e)); });

  /** 움직이던 것을 바로 끝내고, 지금 화면을 긴 변이 side픽셀인 JPEG로 뜬다. */
  function picture(side, background) {
    const { clientWidth, clientHeight } = canvas;
    if (clientWidth < 2 || clientHeight < 2) throw new Error('창이 접혀 있어서 그림을 뜰 수 없어요');
    Object.assign(now, goal);
    approach(0);
    arrange();
    eye.finish();
    // 화살표는 사람이 당기는 것이라 그림에는 넣지 않는다.
    arrows.getHelper().visible = false;
    const usual = renderer.getPixelRatio();
    renderer.setPixelRatio(side / Math.max(clientWidth, clientHeight));
    draw();
    const paper = Object.assign(document.createElement('canvas'), { width: canvas.width, height: canvas.height });
    const pen = paper.getContext('2d');
    pen.fillStyle = background;
    pen.fillRect(0, 0, paper.width, paper.height);
    pen.drawImage(canvas, 0, 0);
    renderer.setPixelRatio(usual);
    arrows.getHelper().visible = arrows.object !== undefined;
    draw();
    return { data: paper.toDataURL('image/jpeg', 0.9).split(',')[1], width: paper.width, height: paper.height };
  }

  return {
    open, add, measure, paint, picture, hitAt,
    /** 보는 자리가 달라졌는지 견줄 때 쓴다. */
    viewpoint: () => [canvas.clientWidth, canvas.clientHeight, ...eye.camera.matrixWorld.elements],
    boxOf: (number) => parts[number].box,
    frame: eye.frame,
    zoom: eye.zoom,
    resize(width, height, head, foot) {
      renderer.setSize(width, height);
      eye.resize(width, height, head, foot);
      if (root) draw();
    },
    /** 고른 부품의 강조색과 화살표에 쓸 축마다의 색. */
    setColors(accent, axes) {
      for (const { face } of [looks.hovered, looks.picked]) face.emissive = new Color(accent);
      arrows.setColors(...axes, accent);
      redraw();
    },
  };
}
