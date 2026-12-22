// 테두리 상자 [작은 x, y, z, 큰 x, y, z] 계산.
export const union = (boxes) => boxes.reduce((all, box) => all.map((v, i) => (i < 3 ? Math.min(v, box[i]) : Math.max(v, box[i]))));
export const centerOf = (box) => [0, 1, 2].map((i) => (box[i] + box[i + 3]) / 2);
export const sizeOf = (box) => [0, 1, 2].map((i) => box[i + 3] - box[i]);
export const reachOf = (box) => Math.hypot(...sizeOf(box));
export const shift = (box, move) => box.map((v, i) => v + move[i % 3]);
