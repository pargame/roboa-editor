// 파일에 적힌 구성(options)을 고르는 단추. 적혀 있지 않은 파일에서는 보이지 않는다.
import { choose, lacking } from './state.js';

export function createOptions(panel, view) {
  view.watch((state, before) => {
    if (before && state.model === before.model && state.config === before.config) return;
    const held = document.activeElement?.dataset?.choice;
    panel.hidden = state.model.options.length === 0;
    panel.replaceChildren(...state.model.options.map((option) => {
      const field = document.createElement('fieldset'), title = document.createElement('legend'), row = document.createElement('div');
      title.textContent = option.title ?? option.key;
      row.className = 'choices';
      const picked = [state.config[option.key]].flat();
      const missing = new Set();
      row.append(...option.choices.map((choice) => {
        const button = document.createElement('button');
        const lack = lacking(choice, state.config);
        if (lack) missing.add(lack);
        button.textContent = choice.name ?? choice.id;
        button.dataset.choice = `${option.key}=${choice.id}`;
        button.disabled = lack !== null;
        button.title = lack ? `${lack} 필요` : choice.note ?? '';
        button.setAttribute('aria-pressed', !lack && picked.includes(choice.id));
        button.addEventListener('click', () => view.change(choose(view.state, option, choice.id)));
        return button;
      }));
      field.append(title, row);
      const note = [option.multi ? option.note : option.choices.find((c) => c.id === picked[0])?.note, missing.size > 0 ? `흐린 것은 먼저 골라야 해요: ${[...missing].join(', ')}` : ''];
      const text = note.filter(Boolean).join(' ');
      if (text) field.append(Object.assign(document.createElement('p'), { textContent: text }));
      return field;
    }));
    if (held) panel.querySelector(`[data-choice="${CSS.escape(held)}"]`)?.focus();
  });
}
