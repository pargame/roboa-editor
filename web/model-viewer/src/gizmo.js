// 모델의 X·Y·Z가 지금 어디를 보는지 알려 주는 그림. 축 끝을 누르면 그쪽에서 본다.
const SVG = 'http://www.w3.org/2000/svg';
const REACH = 30;
const NAMES = ['X', 'Y', 'Z'];

const make = (name, attributes, parent) => {
  const element = document.createElementNS(SVG, name);
  for (const [key, value] of Object.entries(attributes)) element.setAttribute(key, value);
  parent.append(element);
  return element;
};

/** onPick(축, 부호)는 축 끝을 눌렀을 때 부른다. 돌려준 함수에 축마다 화면에서의 방향 [오른쪽, 위, 보는 사람 쪽]을 주면 다시 그린다. */
export function createGizmo(svg, onPick) {
  const tips = NAMES.flatMap((name, axis) => [1, -1].map((sign) => {
    const group = make('g', { class: `axis-${name.toLowerCase()}${sign < 0 ? ' minus' : ''}` }, svg);
    const line = sign > 0 ? make('line', { x1: 0, y1: 0 }, group) : null;
    const ball = make('g', { class: 'ball' }, group);
    make('title', {}, ball).textContent = `${sign < 0 ? '-' : ''}${name}쪽에서 보기`;
    make('circle', { r: sign > 0 ? 8 : 5 }, ball);
    if (sign > 0) make('text', { 'text-anchor': 'middle', dy: '.35em' }, ball).textContent = name;
    ball.addEventListener('click', () => onPick(axis, sign));
    return { axis, sign, group, line, ball };
  }));
  let last = '';
  return (axes) => {
    const key = axes.flat().map((v) => v.toFixed(3)).join();
    if (key === last) return;
    last = key;
    const depth = ({ axis, sign }) => axes[axis][2] * sign;
    for (const { axis, sign, group, line, ball } of [...tips].sort((a, b) => depth(a) - depth(b))) {
      const x = axes[axis][0] * sign * REACH, y = -axes[axis][1] * sign * REACH;
      line?.setAttribute('x2', x);
      line?.setAttribute('y2', y);
      ball.setAttribute('transform', `translate(${x} ${y})`);
      svg.append(group);
    }
  };
}
