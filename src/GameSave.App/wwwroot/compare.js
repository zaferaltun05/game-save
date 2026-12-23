// The screen that shows what is different between two states, and the preview of a restore.
import { api, check, dateTime, dialog, el, number, problemText, size, t, toast } from '/ui.js';

const SIGNS = { added: '+', removed: '−', changed: '~', moved: '→' };
const name = (s) => [dateTime(s.createdUtc), s.pinned && '★', s.note.split('\n')[0].slice(0, 40)].filter(Boolean).join('  ');

function inside(result) {
  if (!result.isText) return el('p', { className: 'quiet' }, t('compare.binary', { n: result.differentBytes, at: result.firstDifference }));
  let last;
  const rows = result.lines.flatMap((line) => {
    // A gap in the numbers means that equal lines were left out.
    const gap = last && ((line.oldNumber && last.oldNumber && line.oldNumber > last.oldNumber + 1) || (line.newNumber && last.newNumber && line.newNumber > last.newNumber + 1));
    last = line;
    const kind = { '+': 'plus', '-': 'minus' }[line.kind];
    return [
      gap && el('tr', { className: 'gap' }, el('td', { colSpan: 4 }, '⋯')),
      el('tr', { className: kind ?? '' }, el('td', {}, line.oldNumber ?? ''), el('td', {}, line.newNumber ?? ''), el('td', {}, line.kind === '-' ? '−' : line.kind), el('td', {}, line.text)),
    ];
  });
  return el('div', {}, el('table', { className: 'lines' }, el('tbody', {}, rows)), result.shortened && el('p', { className: 'quiet' }, t('compare.shortened')));
}

function fileRow(file, from, to) {
  const sizes = [file.oldSize, file.newSize].filter((s) => s !== null).map(size).join(' → ');
  const line = [
    el('span', { className: `sign ${file.change}` }, SIGNS[file.change]),
    el('span', { className: 'path' }, file.path, file.movedFrom && el('small', {}, ` ${t('compare.was', { name: file.movedFrom })}`)),
    el('span', { className: 'quiet' }, t(`compare.${file.change}`)),
    el('span', { className: 'quiet sizes' }, file.change === 'moved' ? size(file.newSize) : sizes),
  ];
  if (file.change !== 'changed') return el('li', {}, el('div', { className: 'file' }, line));
  const box = el('div', { className: 'inside' });
  let asked = false;
  return el('li', {}, el('details', {
    ontoggle: async (e) => {
      if (!e.target.open || asked) return;
      asked = true;
      try {
        box.replaceChildren(inside(await api('GET', `compare/file?${new URLSearchParams({ from, to, path: file.path })}`)));
      } catch (x) {
        asked = false;
        box.replaceChildren(el('p', { className: 'error' }, x.message));
      }
    },
  }, el('summary', { className: 'file', title: t('compare.show') }, line), box));
}

/** Lets the user choose two states. `to` may be "now", the folder at this moment. */
export function openCompare(snapshots, from, to) {
  const result = el('div', { className: 'result', 'aria-live': 'polite' });
  const choose = (value, now) => {
    const select = el('select', { onchange: () => show() }, now && el('option', { value: 'now' }, t('compare.now')), snapshots.map((s) => el('option', { value: s.id }, name(s))));
    select.value = value;
    return select;
  };
  const [a, b] = [choose(from, false), choose(to, true)];
  let turn = 0;
  async function show() {
    const mine = (turn += 1);
    let content;
    try {
      const c = await api('GET', `compare?${new URLSearchParams({ from: a.value, to: b.value })}`);
      const different = c.files.filter((f) => f.change !== 'same');
      const counts = ['added', 'changed', 'moved', 'removed'].filter((k) => c[k]).map((k) => el('span', { className: `count ${k}` }, `${SIGNS[k]} ${number(c[k])} ${t(`compare.${k}`)}`));
      content = [
        el('p', { className: 'counts' }, different.length ? [counts, c.byteDifference !== 0 && el('span', { className: 'quiet' }, t('compare.size', { difference: `${c.byteDifference > 0 ? '+' : ''}${size(c.byteDifference)}` }))] : t('compare.equal')),
        el('ul', { className: 'files' }, different.map((f) => fileRow(f, a.value, b.value))),
        c.same > 0 && different.length > 0 && el('p', { className: 'quiet' }, t('compare.same', { n: c.same })),
      ];
    } catch (e) {
      content = [el('p', { className: 'error' }, e.message ?? problemText('unexpected'))];
    }
    if (mine === turn) result.replaceChildren(...content.filter(Boolean)); // an older answer may arrive later
  }
  dialog({
    title: t('compare.title'), wide: true,
    body: [el('div', { className: 'pair' }, el('label', { className: 'field' }, el('span', {}, t('compare.from')), a), el('label', { className: 'field' }, el('span', {}, t('compare.to')), b)), result],
  });
  return show();
}

/** Shows exactly what a restore would do before it does it. */
export async function openRestore(snapshot, done) {
  const c = await api('GET', `compare?${new URLSearchParams({ from: snapshot.id, to: 'now' })}`);
  // The comparison goes from the snapshot to the folder; the restore goes the other way.
  const steps = c.files.flatMap((f) => ({
    removed: [['write', f.path]], changed: [['replace', f.path]], added: [['remove', f.path]], moved: [['write', f.movedFrom], ['remove', f.path]], same: [],
  })[f.change]);
  const signs = { write: ['+', 'added'], replace: ['~', 'changed'], remove: ['−', 'removed'] };
  const list = el('ul', { className: 'files' });
  const keep = check(t('restore.keep'), 'keepExtra', false);
  const draw = () => {
    const kept = keep.querySelector('input').checked;
    list.replaceChildren(...steps.filter(([k]) => !(kept && k === 'remove')).map(([k, path]) => el('li', {}, el('div', { className: 'file' },
      el('span', { className: `sign ${signs[k][1]}` }, signs[k][0]), el('span', { className: 'path' }, path), el('span', { className: 'quiet' }, t(`restore.${k}`))))));
  };
  keep.addEventListener('change', draw);
  draw();
  dialog({
    title: t('restore.title'), wide: true,
    body: steps.length ? [
      el('p', {}, el('strong', {}, dateTime(snapshot.createdUtc)), snapshot.note && ` · ${snapshot.note.split('\n')[0]}`),
      el('p', { className: 'banner' }, el('strong', {}, t('restore.close')), ' ', t('restore.safe')),
      list, steps.some(([k]) => k === 'remove') && keep,
    ] : el('p', {}, t('restore.nothing')),
    go: t('restore.go'),
    submit: steps.length ? async (form) => {
      const r = await api('POST', `snapshots/${snapshot.id}/restore`, { keepExtra: form.elements.keepExtra?.checked ?? false });
      done();
      setTimeout(() => toast(r.written + r.removed ? t('done.restored', r) : t('done.same')));
    } : undefined,
  });
}
