// 부품을 three.js로 그리고 돌려 본다. 바뀐 것이 있을 때만 그린다.
import {
  AmbientLight, Box3, BufferAttribute, BufferGeometry, Color, DirectionalLight, Group, LineBasicMaterial, LineSegments,
  Mesh, MeshStandardMaterial, PerspectiveCamera, Raycaster, Scene, Sphere, Vector2, Vector3, WebGLRenderer, DoubleSide,
} from 'three';
import { OrbitControls } from 'three/addons/controls/OrbitControls.js';
import { between, directionOf, follow, headingOf } from './glide.js';
import { explosion, union } from './model.js';

const FIELD_OF_VIEW = 30;
// 이만큼 안에서 눌렀다 떼면 돌린 것이 아니라 고른 것으로 본다.
const CLICK_SLOP = 5;
// 화면 위아래에 떠 있는 막대에 가리지 않게 두는 여유.
const MARGIN = 1.25;
// 시점을 옮기는 시간과 키로 확대하는 시간(ms).
const GLIDE = 700;
const ZOOM = 200;
// 부품이 막대를, 모델이 세우기를 뒤따르는 늦음(ms).
const SPREAD_LAG = 70;
const STAND_LAG = 150;
const calm = matchMedia('(prefers-reduced-motion: reduce)');

// 바라보는 쪽(카메라가 서는 방향)과 화면 위쪽. CAD는 대개 Z가 위다.
export const VIEWS = {
  iso: [1, -1.2, 0.8],
  front: [0, -1, 0],
  right: [1, 0, 0],
  top: [0, -0.0001, 1],
};

export function createStage(canvas, { onPick, onFocus }) {
  const renderer = new WebGLRenderer({ canvas, antialias: true, alpha: true });
  renderer.setPixelRatio(window.devicePixelRatio);
  const scene = new Scene();
  const camera = new PerspectiveCamera(FIELD_OF_VIEW, 1, 0.1, 1000);
  camera.up.set(0, 0, 1);
  const lamp = new DirectionalLight(0xffffff, 2.4);
  scene.add(new AmbientLight(0xffffff, 1.3), lamp, lamp.target);

  const controls = new OrbitControls(camera, canvas);
  controls.zoomToCursor = true;
  controls.zoomSpeed = 1.4;
  controls.enableDamping = !calm.matches;

  const surface = (options) => new MeshStandardMaterial({
    metalness: 0.05, roughness: 0.65, side: DoubleSide, polygonOffset: true, polygonOffsetFactor: 1, polygonOffsetUnits: 1, ...options,
  });
  const materials = {
    plain: surface({ vertexColors: true }),
    selected: surface({}),
    ghost: surface({ color: 0x8a8f98, transparent: true, opacity: 0.07, depthWrite: false }),
  };
  const lines = {
    plain: new LineBasicMaterial({ color: 0x101216, transparent: true, opacity: 0.6 }),
    ghost: new LineBasicMaterial({ color: 0x8a8f98, transparent: true, opacity: 0.12, depthWrite: false }),
  };

  let root = null;
  let parts = [];
  let moves = [];
  let whole = null;
  // 지금 분해한 정도와 세운 각도, 그리고 뒤따르는 목표
  let amount = 0;
  let tilt = 0;
  let goal = { amount, tilt };
  let focused = null;
  // 옮겨 가는 중인 시점: { numbers, from, to, start, time }. to에 distance가 없으면 numbers가 꽉 차는 거리로 간다.
  let flight = null;
  // 아직 손대지 않은 화면은 창 크기가 바뀌면 다시 맞춘다.
  let untouched = true;

  let queued = false;
  function redraw() {
    if (queued) return;
    queued = true;
    requestAnimationFrame((now) => {
      queued = false;
      advance(now);
      draw();
    });
  }

  let last = null;
  function advance(now) {
    if (amount !== goal.amount || tilt !== goal.tilt) {
      const elapsed = last === null ? 0 : now - last;
      reshape(follow(amount, goal.amount, elapsed, SPREAD_LAG), follow(tilt, goal.tilt, elapsed, STAND_LAG));
      last = now;
      redraw();
    } else last = null;
    if (flight) {
      arriveAt(now);
      redraw();
    } else controls.update();
  }

  function draw() {
    if (whole) {
      // 앞뒤로 모델만 담아야 겹친 면이 얼룩지지 않는다.
      const sphere = sphereOf(null);
      const distance = camera.position.distanceTo(sphere.center);
      camera.far = distance + sphere.radius * 1.1;
      camera.near = Math.max(distance - sphere.radius * 1.1, camera.far / 5000);
      camera.updateProjectionMatrix();
    }
    lamp.position.copy(camera.position).add(new Vector3(0.35, 0.5, 0).applyQuaternion(camera.quaternion).multiplyScalar(camera.position.distanceTo(controls.target)));
    lamp.target.position.copy(controls.target);
    renderer.render(scene, camera);
  }

  /** 지금 분해한 만큼 옮긴 부품들(없으면 전체)의 테두리 상자. */
  function boxOf(numbers) {
    const list = numbers ?? parts.map((_, i) => i);
    const box = union(list.map((i) => parts[i].box.map((v, k) => v + moves[i][k % 3] * amount)));
    return new Box3(new Vector3(...box.slice(0, 3)), new Vector3(...box.slice(3)));
  }
  function sphereOf(numbers) {
    const sphere = boxOf(numbers).getBoundingSphere(new Sphere());
    sphere.center.applyQuaternion(root.quaternion);
    return sphere;
  }

  /** 이 부품들이 화면에 꽉 차는 거리. */
  function distanceTo(numbers) {
    const half = (FIELD_OF_VIEW / 2) * (Math.PI / 180);
    const narrow = Math.min(half, Math.atan(Math.tan(half) * camera.aspect));
    return (sphereOf(numbers).radius / Math.sin(narrow)) * MARGIN;
  }

  /** 지금 자리. */
  function here(numbers) {
    const from = camera.position.clone().sub(controls.target);
    return {
      offset: controls.target.clone().sub(sphereOf(numbers).center).toArray(),
      distance: from.length(), ...headingOf(from.toArray()),
    };
  }

  /** 끌다 놓아 남은 움직임을 없앤다. 그냥 두면 옮겨 간 뒤에 이어서 돈다. */
  function settle() {
    const position = camera.position.clone(), target = controls.target.clone(), damping = controls.enableDamping;
    controls.enableDamping = false;
    controls.update();
    controls.enableDamping = damping;
    camera.position.copy(position);
    controls.target.copy(target);
  }

  function glide(numbers, to, time) {
    settle();
    flight = { numbers, from: here(numbers), to, start: performance.now(), time: calm.matches ? 0 : time };
    controls.minDistance = Math.min(controls.minDistance, sphereOf(numbers).radius * 0.02);
    controls.maxDistance = sphereOf(null).radius * 40;
    if (flight.time === 0) arriveAt(flight.start);
    redraw();
  }

  /** 옮겨 가는 중인 시점을 이 때의 자리에 둔다. 분해나 세우기로 부품이 움직이는 중이면 그 가운데를 따라간다. */
  function arriveAt(now) {
    const { numbers, from, to, start, time } = flight;
    const progress = time === 0 ? 1 : (now - start) / time;
    const at = between(from, { distance: distanceTo(numbers), ...to }, progress);
    const { center, radius } = sphereOf(numbers);
    controls.target.copy(center).add(new Vector3(...at.offset));
    camera.position.copy(controls.target).addScaledVector(new Vector3(...directionOf(at)), at.distance);
    if (progress >= 1) {
      flight = null;
      controls.minDistance = radius * 0.02;
    }
    controls.update();
  }

  function frame(numbers, direction, time = GLIDE) {
    const { azimuth, polar } = direction ? headingOf(direction) : flight?.to ?? here(numbers);
    glide(numbers, { offset: [0, 0, 0], azimuth, polar }, time);
  }

  function zoom(factor) {
    untouched = false;
    const numbers = flight ? flight.numbers : focused;
    const to = { distance: distanceTo(numbers), ...(flight?.to ?? here(numbers)) };
    const distance = Math.min(Math.max(to.distance / factor, controls.minDistance), controls.maxDistance);
    glide(numbers, { ...to, distance }, flight?.time ?? ZOOM);
  }

  /** Y축이 위인 모델(Creo·SolidWorks 등)을 세운다. */
  function stand(up) {
    aim({ tilt: up ? Math.PI / 2 : 0 });
    frame(focused, VIEWS.iso);
  }

  function clear() {
    if (!root) return;
    scene.remove(root);
    root.traverse((o) => o.geometry?.dispose());
  }

  function show(model) {
    clear();
    root = new Group();
    parts = model.parts.map((data, number) => {
      const geometry = new BufferGeometry();
      geometry.setAttribute('position', new BufferAttribute(data.position, 3));
      geometry.setAttribute('color', new BufferAttribute(data.color, 3));
      geometry.setIndex(new BufferAttribute(data.index, 1));
      if (data.normal) geometry.setAttribute('normal', new BufferAttribute(data.normal, 3));
      else geometry.computeVertexNormals();
      const mesh = new Mesh(geometry, materials.plain);
      const outline = new LineSegments(new BufferGeometry().setAttribute('position', new BufferAttribute(data.edges, 3)), lines.plain);
      mesh.userData.number = number;
      mesh.add(outline);
      root.add(mesh);
      return { mesh, outline, box: data.box };
    });
    scene.add(root);
    moves = explosion(model.tree, parts.length);
    whole = model.tree.box;
    amount = tilt = 0;
    goal = { amount, tilt };
    focused = null;
    flight = null;
    untouched = true;
    frame(null, VIEWS.iso, 0);
  }

  const explode = (value) => aim({ amount: value });

  function aim(next) {
    goal = { ...goal, ...next };
    if (calm.matches) reshape(goal.amount, goal.tilt);
    redraw();
  }

  /** 부품을 벌리고 모델을 세운다. 벌어지는 만큼 물러나고, 한 부품을 보는 중이면 그 부품을 따라간다. */
  function reshape(nextAmount, nextTilt) {
    const before = sphereOf(focused);
    amount = nextAmount;
    tilt = nextTilt;
    root.rotation.x = tilt;
    parts.forEach(({ mesh }, i) => mesh.position.set(...moves[i]).multiplyScalar(amount));
    // 시점을 옮기는 중이면 거기서 따라간다.
    if (flight) return;
    const after = sphereOf(focused);
    const offset = camera.position.clone().sub(controls.target);
    controls.target.add(after.center.clone().sub(before.center));
    controls.maxDistance = sphereOf(null).radius * 40;
    camera.position.copy(controls.target).addScaledVector(offset, after.radius / before.radius);
  }

  /** 고른 것, 따로 보는 것, 숨긴 것을 칠한다. */
  function paint({ selected, focus, hidden }) {
    focused = focus;
    const chosen = new Set(selected), kept = focus && new Set(focus);
    parts.forEach(({ mesh, outline }, i) => {
      const ghost = kept !== null && !kept.has(i);
      mesh.visible = !hidden.has(i);
      // 따로 보는 부품은 원래 색으로 보인다.
      mesh.material = ghost ? materials.ghost : chosen.has(i) && kept === null ? materials.selected : materials.plain;
      outline.material = ghost ? lines.ghost : lines.plain;
    });
    redraw();
  }

  const raycaster = new Raycaster();
  function hit(e) {
    const area = canvas.getBoundingClientRect();
    raycaster.setFromCamera(new Vector2(((e.clientX - area.left) / area.width) * 2 - 1, 1 - ((e.clientY - area.top) / area.height) * 2), camera);
    const targets = parts.filter(({ mesh }) => mesh.visible && mesh.material !== materials.ghost).map(({ mesh }) => mesh);
    return raycaster.intersectObjects(targets, false)[0]?.object.userData.number ?? null;
  }

  let down = null;
  canvas.addEventListener('pointerdown', (e) => { down = e.button === 0 ? [e.clientX, e.clientY] : null; });
  canvas.addEventListener('pointerup', (e) => {
    if (down && Math.hypot(e.clientX - down[0], e.clientY - down[1]) < CLICK_SLOP) onPick(hit(e));
    down = null;
  });
  canvas.addEventListener('dblclick', (e) => onFocus(hit(e)));
  // 옮겨 가는 중에 끌거나 휠을 돌리면 그 자리에서 손에 넘긴다.
  controls.addEventListener('start', () => {
    untouched = false;
    flight = null;
  });
  controls.addEventListener('change', redraw);

  new ResizeObserver(() => {
    const { clientWidth: width, clientHeight: height } = canvas.parentElement;
    if (width < 2 || height < 2) return;
    renderer.setSize(width, height);
    camera.aspect = width / height;
    camera.updateProjectionMatrix();
    if (whole && untouched && !flight) frame(focused, null, 0);
    draw();
  }).observe(canvas.parentElement);

  return {
    show,
    explode,
    paint,
    stand,
    frame,
    zoom,
    setAccent(color) {
      materials.selected.color = new Color(color);
      redraw();
    },
  };
}
