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

/** onPick(축)은 축 끝을 눌렀을 때 부른다. 돌려준 함수에 축마다 화면에서의 방향 [오른쪽, 위, 보는 사람 쪽]을 주면 다시 그린다. */
export function createGizmo(svg, onPick) {
  const tips = NAMES.map((name, axis) => {
    const group = make('g', { class: `axis-${name.toLowerCase()}` }, svg);
    const line = make('line', { x1: 0, y1: 0 }, group);
    const ball = make('g', { class: 'ball' }, group);
    make('title', {}, ball).textContent = `${name}쪽에서 보기`;
    make('circle', { r: 8 }, ball);
    make('text', { 'text-anchor': 'middle', dy: '.35em' }, ball).textContent = name;
    ball.addEventListener('click', () => onPick(axis));
    return { axis, group, line, ball };
  });
  let last = '';
  return (axes) => {
    const key = axes.flat().map((v) => v.toFixed(3)).join();
    if (key === last) return;
    last = key;
    // 보는 사람에게 가까운 축을 위에 그린다.
    for (const { axis, group, line, ball } of [...tips].sort((a, b) => axes[a.axis][2] - axes[b.axis][2])) {
      const x = axes[axis][0] * REACH, y = -axes[axis][1] * REACH;
      line.setAttribute('x2', x);
      line.setAttribute('y2', y);
      ball.setAttribute('transform', `translate(${x} ${y})`);
      svg.append(group);
    }
  };
}
