// 화면이 한 자리에서 다른 자리로 부드럽게 옮겨 가는 계산. 자리는 { offset, distance, azimuth, polar }이고,
// offset은 보는 부품들의 가운데에서 바라보는 점까지다. 방향은 돌려서 잇기 때문에 반대쪽으로 갈 때 모델을 뚫지 않는다.

/** 모델에서 카메라를 보는 방향의 각도(Z가 위). */
export const headingOf = ([x, y, z]) => ({ azimuth: Math.atan2(y, x), polar: Math.atan2(Math.hypot(x, y), z) });

export const directionOf = ({ azimuth, polar }) =>
  [Math.sin(polar) * Math.cos(azimuth), Math.sin(polar) * Math.sin(azimuth), Math.cos(polar)];

const mix = (a, b, k) => a + (b - a) * k;

/** 지난 정도(0~1)만큼 옮겨 간 자리. 천천히 떠나 천천히 닿고, 옆으로는 가까운 쪽으로 돈다. */
export function between(from, to, progress) {
  const u = Math.min(Math.max(progress, 0), 1);
  const k = u * u * (3 - 2 * u);
  const turn = to.azimuth - from.azimuth;
  return {
    offset: from.offset.map((v, i) => mix(v, to.offset[i], k)),
    distance: mix(from.distance, to.distance, k),
    azimuth: from.azimuth + Math.atan2(Math.sin(turn), Math.cos(turn)) * k,
    polar: mix(from.polar, to.polar, k),
  };
}

/** 목표를 뒤쫓는 값. 화면이 느려도 같은 시간에 닿고, 거의 닿으면 목표가 된다. */
export function follow(value, goal, elapsed, lag) {
  const next = goal + (value - goal) * Math.exp(-elapsed / lag);
  return Math.abs(goal - next) < 0.001 ? goal : next;
}

// 바라보는 쪽(카메라가 서는 방향). CAD는 대개 Z가 위다.
export const headings = {
  iso: [1, -1.2, 0.8],
  front: [0, -1, 0],
  back: [0, 1, 0],
  right: [1, 0, 0],
  left: [-1, 0, 0],
  top: [0, -0.0001, 1],
  bottom: [0, -0.0001, -1],
};
