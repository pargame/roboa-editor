// 시점. 부품들이 화면에 꽉 차는 자리를 찾아 부드럽게 옮겨 가고, 손으로 돌리거나 확대하면 그 자리에서 넘겨준다.
import { PerspectiveCamera, Vector3 } from 'three';
import { OrbitControls } from 'three/addons/controls/OrbitControls.js';
import { between, directionOf, headingOf } from './glide.js';

const FIELD_OF_VIEW = 30;
const SLOPE = Math.tan((FIELD_OF_VIEW / 2) * (Math.PI / 180));
// 화면 가장자리에 두는 여백(화면에서 쓰는 비율)
const FILL = 0.93;
// 시점을 옮기는 시간과 키로 확대하는 시간(ms).
const GLIDE = 700;
const ZOOM = 200;
// 휠을 이만큼 쉬었다 돌리면 새로 확대하는 것으로 본다(ms).
const PAUSE = 250;
// 가장 가까이 다가가는 거리(보는 부품들의 크기에 대한 비율)
const CLOSEST = 0.001;
export const calm = matchMedia('(prefers-reduced-motion: reduce)');

/** cornersOf(numbers)는 부품들의 테두리 상자 꼭짓점(지금 놓인 자리), depthAt(x, y)는 화면의 그 자리(0~1)에 보이는 부품까지의 깊이(없으면 null)다. */
export function createCamera(canvas, { cornersOf, depthAt, redraw }) {
  const camera = new PerspectiveCamera(FIELD_OF_VIEW, 1, 0.1, 1000);
  camera.up.set(0, 0, 1);
  const controls = new OrbitControls(camera, canvas);
  controls.zoomToCursor = true;
  controls.zoomSpeed = 2;
  controls.enableDamping = !calm.matches;

  let subject = [];
  // 옮겨 가는 중: { from, to, start, time }. to에 distance가 없으면 subject가 꽉 차는 자리로 간다.
  let flight = null;
  // 아직 손대지 않은 화면은 창 크기가 바뀌면 다시 맞춘다.
  let untouched = true;
  // 위아래 막대에 가리는 높이의 비율
  let covered = 0;

  function middle(corners) {
    const low = new Vector3(Infinity, Infinity, Infinity), high = low.clone().negate();
    for (const p of corners) { low.min(p); high.max(p); }
    return { center: low.clone().add(high).multiplyScalar(0.5), reach: low.distanceTo(high) };
  }

  /** 이쪽에서 볼 때 꽉 차는 자리. 원근 때문에 가까운 꼭짓점이 더 바깥에 보이는 것까지 셈한다. */
  function fit(corners, { azimuth, polar }) {
    const toward = new Vector3(...directionOf({ azimuth, polar }));
    const right = new Vector3(-Math.sin(azimuth), Math.cos(azimuth), 0);
    const up = new Vector3().crossVectors(toward, right);
    const { center, reach } = middle(corners);
    const target = center.clone();
    for (const axis of [right, up]) {
      let low = Infinity, high = -Infinity;
      for (const p of corners) {
        const v = p.dot(axis);
        low = Math.min(low, v);
        high = Math.max(high, v);
      }
      target.addScaledVector(axis, (low + high) / 2 - center.dot(axis));
    }
    const tall = SLOPE * (1 - covered) * FILL, wide = SLOPE * camera.aspect * FILL;
    let distance = reach * 0.1;
    for (const p of corners) {
      const v = p.clone().sub(target);
      distance = Math.max(distance, v.dot(toward) + Math.max(Math.abs(v.dot(right)) / wide, Math.abs(v.dot(up)) / tall));
    }
    return { offset: target.sub(center).toArray(), distance };
  }

  function here() {
    const from = camera.position.clone().sub(controls.target);
    return { offset: controls.target.clone().sub(middle(cornersOf(subject)).center).toArray(), distance: from.length(), ...headingOf(from.toArray()) };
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

  function fly(to, time) {
    settle();
    const { reach } = middle(cornersOf(subject));
    flight = { from: here(), to, start: performance.now(), time: calm.matches ? 0 : time };
    controls.minDistance = Math.min(controls.minDistance, reach * CLOSEST);
    controls.maxDistance = Infinity;
    if (flight.time === 0) advance(flight.start);
    redraw();
  }

  /** 옮겨 가는 중이면 이 때의 자리에 둔다. 부품이 벌어지거나 서는 중이면 그 가운데를 따라간다. */
  function advance(now) {
    if (!flight) return controls.update();
    const { from, to, start, time } = flight;
    const progress = time === 0 ? 1 : (now - start) / time;
    const corners = cornersOf(subject);
    const at = between(from, to.distance === undefined ? { ...to, ...fit(corners, to) } : to, progress);
    const { center, reach } = middle(corners);
    controls.target.copy(center).add(new Vector3(...at.offset));
    camera.position.copy(controls.target).addScaledVector(new Vector3(...directionOf(at)), at.distance);
    if (progress >= 1) {
      flight = null;
      controls.minDistance = reach * CLOSEST;
      controls.maxDistance = Math.max(at.distance, reach) * 30;
    }
    controls.update();
    redraw();
  }

  /** 바라보는 점을 화면의 그 자리에 보이는 부품의 깊이로 옮긴다. 확대는 바라보는 점까지의 거리에 비례하므로, 그대로 두면 그 점보다 뒤에 있는 부품에는 다가가지 못한다. 보이는 모습은 바뀌지 않는다. */
  function aim(x, y) {
    camera.updateMatrixWorld();
    const depth = depthAt(x, y);
    if (depth !== null) controls.target.copy(camera.position).addScaledVector(camera.getWorldDirection(new Vector3()), Math.max(depth, controls.minDistance));
  }

  let turned = { time: -Infinity };
  // OrbitControls보다 먼저 받는다. 이어서 돌리는 동안에는 같은 부품으로 다가간다.
  canvas.addEventListener('wheel', ({ clientX, clientY, timeStamp: time }) => {
    if (time - turned.time > PAUSE || clientX !== turned.clientX || clientY !== turned.clientY) {
      const area = canvas.getBoundingClientRect();
      aim((clientX - area.left) / area.width, (clientY - area.top) / area.height);
    }
    turned = { clientX, clientY, time };
  }, { capture: true, passive: true });

  // 옮겨 가는 중에 끌거나 휠을 돌리면 그 자리에서 손에 넘긴다.
  controls.addEventListener('start', () => {
    untouched = false;
    flight = null;
  });
  controls.addEventListener('change', redraw);

  return {
    camera, controls, advance,
    /** 이 부품들이 꽉 차게 옮겨 간다. direction이 없으면 보던 쪽에서 맞춘다. */
    frame(numbers, direction, time = GLIDE) {
      const { azimuth, polar } = direction ? headingOf(direction) : flight?.to ?? here();
      subject = numbers;
      untouched = true;
      fly({ azimuth, polar }, time);
    },
    /** 옮겨 가던 것을 바로 끝낸다. */
    finish() {
      settle();
      if (flight) flight.time = 0;
      advance(performance.now());
    },
    zoom(factor) {
      if (!flight) aim(0.5, 0.5);
      const now = flight?.to ?? here();
      const to = now.distance === undefined ? { ...now, ...fit(cornersOf(subject), now) } : now;
      untouched = false;
      fly({ ...to, distance: to.distance / factor }, flight?.time ?? ZOOM);
    },
    /** 부품이 움직이는 동안(move) 보던 것이 화면을 같은 만큼 채우게 따라간다. 꽉 차 있었으면 끝까지 벌려도 밖으로 나가지 않는다. */
    follow(move) {
      if (flight || subject.length === 0) return move();
      const offset = camera.position.clone().sub(controls.target);
      const heading = headingOf(offset.toArray());
      const filled = () => {
        const corners = cornersOf(subject), { offset: aside, distance } = fit(corners, heading);
        return { target: middle(corners).center.add(new Vector3(...aside)), distance };
      };
      const before = filled();
      move();
      const after = filled();
      controls.target.add(after.target.sub(before.target));
      camera.position.copy(controls.target).addScaledVector(offset, before.distance > 0 ? after.distance / before.distance : 1);
    },
    resize(width, height, head, foot) {
      covered = Math.min((head + foot) / height, 0.5);
      camera.aspect = width / height;
      camera.setViewOffset(width, height, 0, (foot - head) / 2, width, height);
      if (untouched && !flight && subject.length > 0) this.frame(subject, null, 0);
    },
  };
}
