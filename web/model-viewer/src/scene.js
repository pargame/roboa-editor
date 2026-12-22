// 부품을 three.js로 그린다. 바뀐 것이 있을 때만 그린다.
import {
  BufferAttribute, BufferGeometry, Color, DirectionalLight, DoubleSide, Group, LineBasicMaterial, LineSegments, Matrix4, Mesh,
  MeshStandardMaterial, NeutralToneMapping, PMREMGenerator, Raycaster, Scene, Vector2, Vector3, WebGLRenderer,
} from 'three';
import { RoomEnvironment } from 'three/addons/environments/RoomEnvironment.js';
import { calm, createCamera } from './camera.js';
import { exploded, explosion, moveAt } from './explode.js';
import { follow } from './glide.js';
import { isFaded, isOffered } from './state.js';

// 이만큼 안에서 눌렀다 떼면 돌린 것이 아니라 고른 것으로 본다.
const CLICK_SLOP = 5;
// 부품이 분해 막대를, 모델이 세우기를, 투명한 정도가 단추를 뒤따르는 늦음(ms).
const LAG = { amount: 110, tilt: 150, faded: 90, ghost: 90 };
const CLEAR = { faded: 0.16, ghost: 0.05 };

export function createStage(canvas, { onPick, onFocus }) {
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
  const see = { transparent: true, depthWrite: false };
  // 부품의 모습마다 면과 모서리 선. 고른 부품은 강조색으로 빛난다.
  const looks = {
    plain: { face: surface(), edge: line(0x101216, 0.45) },
    picked: { face: surface({ emissiveIntensity: 0.55 }), edge: line(0x101216, 0.6) },
    faded: { face: surface(see), edge: line(0x8a8f98, 0.35, { depthWrite: false }) },
    pickedFaded: { face: surface({ ...see, opacity: 0.3, emissiveIntensity: 0.55 }), edge: line(0x8a8f98, 0.6, { depthWrite: false }) },
    ghost: { face: surface({ ...see, vertexColors: false, color: 0x8a8f98 }), edge: line(0x8a8f98, 0.1, { depthWrite: false }) },
  };
  const solid = new Set([looks.plain.face, looks.picked.face]);

  let root = null;
  let tree = null;
  let parts = [];
  let moves = [];
  let shown = [];
  // 지금 값과 뒤따르는 목표
  const now = { amount: 0, tilt: 0, faded: CLEAR.faded, ghost: CLEAR.ghost };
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

  const cornersOf = (numbers) => numbers.flatMap((i) => {
    const box = exploded(parts[i].box, moves[i], now.amount);
    return [0, 1, 2, 3, 4, 5, 6, 7].map((c) => new Vector3(box[c & 1 ? 3 : 0], box[c & 2 ? 4 : 1], box[c & 4 ? 5 : 2]).applyQuaternion(root.quaternion));
  });
  const eye = createCamera(canvas, { cornersOf, redraw });

  let last = null;
  function advance(time) {
    const late = Object.keys(goal).filter((key) => now[key] !== goal[key]);
    if (late.length > 0) {
      const elapsed = last === null ? 0 : time - last;
      eye.follow(() => {
        for (const key of late) now[key] = calm.matches ? goal[key] : follow(now[key], goal[key], elapsed, LAG[key]);
        arrange();
      });
      last = time;
      redraw();
    } else last = null;
    eye.advance(time);
  }

  /** 지금 값대로 부품을 벌리고 모델을 세우고 투명하게 한다. */
  function arrange() {
    if (!root) return;
    root.rotation.x = now.tilt;
    root.updateMatrixWorld();
    parts.forEach(({ holder }, i) => holder.position.set(...moveAt(moves[i], now.amount)));
    looks.faded.face.opacity = now.faded;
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
      camera.far = Math.max(far * 1.02, 0.01);
      camera.near = Math.max(near * 0.98, camera.far / 5000);
      camera.updateProjectionMatrix();
    }
    const distance = camera.position.distanceTo(controls.target);
    lamp.position.copy(camera.position).add(new Vector3(-0.35, 0.35, 0).applyQuaternion(camera.quaternion).multiplyScalar(distance));
    lamp.target.position.copy(controls.target);
    renderer.render(scene, camera);
  }

  /** 새 모델. 부품의 자리만 있고 형상은 add로 하나씩 들어온다. */
  function open(model) {
    if (root) {
      scene.remove(root);
      root.traverse((o) => o.geometry?.dispose());
    }
    root = new Group();
    tree = model.tree;
    parts = model.parts.map((part) => {
      // 벌리는 거리는 모델의 좌표로 재므로 자리보다 바깥에 둔다.
      const holder = new Group();
      root.add(holder);
      return { ...part, holder, mesh: null };
    });
    Object.assign(now, { amount: 0, tilt: 0, faded: CLEAR.faded, ghost: CLEAR.ghost });
    Object.assign(goal, now);
    scene.add(root);
    measure();
  }

  /** 부품의 크기가 바뀌었을 때 벌릴 거리를 다시 잰다. */
  function measure() {
    moves = explosion(tree, parts);
    arrange();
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
    for (const { number, box, color } of placed) {
      const part = parts[number];
      part.box = box;
      part.mesh = new Mesh(painted.get(color), looks.plain.face);
      part.outline = new LineSegments(edge, looks.plain.edge);
      part.mesh.userData.number = number;
      part.mesh.add(part.outline);
      new Matrix4().fromArray(part.matrix).decompose(part.mesh.position, part.mesh.quaternion, part.mesh.scale);
      part.holder.add(part.mesh);
    }
  }

  function lookOf(state, number, chosen, kept) {
    if (kept && !kept.has(number)) return 'ghost';
    const picked = !kept && chosen.has(number);
    if (isFaded(state, number)) return picked ? 'pickedFaded' : 'faded';
    return picked ? 'picked' : 'plain';
  }

  let used = new Set();
  function paint(state) {
    const chosen = new Set(state.selection?.parts), kept = state.focus && new Set(state.focus.parts);
    const using = new Set();
    shown = [];
    parts.forEach(({ holder, mesh, outline }, i) => {
      holder.visible = isOffered(state, i) && !state.hidden.has(i);
      if (!holder.visible) return;
      shown.push(i);
      const look = lookOf(state, i, chosen, kept);
      using.add(look);
      if (!mesh) return;
      mesh.material = looks[look].face;
      outline.material = looks[look].edge;
    });
    // 투명해질 때는 서서히 옅어진다.
    for (const look of ['faded', 'ghost']) if (using.has(look) && !used.has(look)) now[look] = 1;
    used = using;
    goal.amount = state.amount;
    goal.tilt = state.up ? Math.PI / 2 : 0;
    redraw();
  }

  const raycaster = new Raycaster();
  function hit(e) {
    const area = canvas.getBoundingClientRect();
    raycaster.setFromCamera(new Vector2(((e.clientX - area.left) / area.width) * 2 - 1, 1 - ((e.clientY - area.top) / area.height) * 2), eye.camera);
    // 투명한 부품은 지나쳐 안쪽 부품을 고른다.
    const targets = shown.map((i) => parts[i].mesh).filter((mesh) => mesh && solid.has(mesh.material));
    return raycaster.intersectObjects(targets, false)[0]?.object.userData.number ?? null;
  }

  let down = null;
  canvas.addEventListener('pointerdown', (e) => { down = e.button === 0 ? [e.clientX, e.clientY] : null; });
  canvas.addEventListener('pointerup', (e) => {
    if (down && Math.hypot(e.clientX - down[0], e.clientY - down[1]) < CLICK_SLOP) onPick(hit(e));
    down = null;
  });
  canvas.addEventListener('dblclick', (e) => onFocus(hit(e)));

  return {
    open, add, measure, paint,
    boxOf: (number) => parts[number].box,
    frame: eye.frame,
    zoom: eye.zoom,
    resize(width, height, head, foot) {
      renderer.setSize(width, height);
      eye.resize(width, height, head, foot);
      if (root) draw();
    },
    setAccent(color) {
      for (const { face } of [looks.picked, looks.pickedFaded]) face.emissive = new Color(color);
      redraw();
    },
  };
}
