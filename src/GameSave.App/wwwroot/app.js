import { $, api, attempt, check, confirm, dateTime, day, dialog, el, field, language, loadLanguage, problemText, size, t, takeKey, time, toast, warningText, zipLink } from '/ui.js';
import { openCompare, openRestore } from '/compare.js';

// ---- state --------------------------------------------------------------------------------------------------

const recall = (key, fallback) => {
  try {
    return localStorage.getItem(`gamesave.${key}`) ?? fallback;
  } catch {
    return fallback; // storage can be switched off
  }
};
const remember = (key, value) => {
  try {
    localStorage.setItem(`gamesave.${key}`, value);
  } catch { /* then it is only valid until the page closes */ }
};
let state;
let chosen = recall('game');
let filter = 'all';
let search = '';

// ---- drawing ------------------------------------------------------------------------------------------------

function draw() {
  if (!state) return;
  // Drawing again must not take the keyboard away from the control in use.
  const focus = document.activeElement?.dataset?.key;
  const caret = document.activeElement?.selectionStart;
  if (!state.games.some((g) => g.id === chosen)) chosen = state.games[0]?.id;
  drawGames();
  const game = state.games.find((g) => g.id === chosen);
  $('side').hidden = state.games.length === 0;
  $('main').classList.toggle('single', state.games.length === 0);
  $('game').replaceChildren(...(game ? drawGame(game) : [drawStart()]));
  if (focus) {
    const again = document.querySelector(`[data-key="${CSS.escape(focus)}"]`);
    again?.focus({ preventScroll: true });
    if (again?.type === 'search') again.setSelectionRange(caret, caret);
  }
}

const snapshotsOf = (id) => state.snapshots.filter((s) => s.gameId === id);
/** The state of the watcher as a colour class and a sentence. */
function watchOf(game) {
  if (!game.watch) return ['off', t('watch.off')];
  const w = state.watch[game.id];
  if (!w) return ['settling', t('watch.settling')];
  const reason = w.problemKey ? problemText(w.problemKey, w.problemValues) : '';
  return [w.state, t(`watch.${w.state}`, { file: w.file, reason })];
}

function drawGames() {
  $('games').replaceChildren(...state.games.map((g) => {
    const [kind, sentence] = watchOf(g);
    return el('li', {}, el('button', { className: 'game', 'data-key': g.id, 'aria-current': g.id === chosen ? 'true' : undefined, onclick: () => choose(g.id) },
      el('span', { className: `dot ${kind}`, title: sentence }), el('span', { className: 'name' }, g.title),
      el('small', {}, t('games.count', { n: snapshotsOf(g.id).length }), !g.watch && ` · ${t('games.off')}`)));
  }));
  const { audit, stats } = state;
  const bad = audit ? audit.damaged.length + audit.missing.length : 0;
  $('stats').replaceChildren(
    el('p', {}, t('stats.saved', { stored: size(stats.storedBytes), logical: size(stats.logicalBytes) })),
    el('p', { id: 'health', className: bad ? 'error' : '' }, !audit ? t('audit.never') : t(bad ? 'audit.bad' : 'audit.good', { n: audit.checked, bad, time: dateTime(audit.runUtc) })));
}
function choose(id) {
  chosen = id;
  [filter, search] = ['all', ''];
  remember('game', id);
  draw();
}

const drawStart = () => el('div', { className: 'start' }, el('img', { src: '/logo.svg', alt: '', width: 72, height: 72 }), el('h2', {}, t('start.title')), el('p', {}, t('start.text')),
  el('div', { className: 'row' }, el('button', { className: 'btn main', onclick: () => openGame() }, t('top.add')), el('button', { id: 'sample', className: 'btn', onclick: (e) => attempt(sample, e.target) }, t('start.sample'))),
  el('p', { className: 'quiet' }, t('start.note')));
async function sample() {
  chosen = (await api('POST', 'sample')).id;
  await refresh();
}

function drawGame(game) {
  const [kind, sentence] = watchOf(game);
  const all = snapshotsOf(game.id);
  const words = search.toLocaleLowerCase(language()).trim();
  const shown = all.filter((s) => ({ all: true, pinned: s.pinned, auto: s.trigger === 'Auto', warning: s.warning || state.damaged.includes(s.id) })[filter]
    && (!words || [s.note, ...s.tags].some((x) => x.toLocaleLowerCase(language()).includes(words))));
  // The snapshot that equals the folder, as far as the vault knows.
  const current = all.find((s) => s.manifest === game.currentManifest)?.id;
  const days = Map.groupBy(shown, (s) => day(s.createdUtc));

  return [
    el('header', { className: 'head' },
      el('div', { className: 'title' }, el('h2', {}, game.title), el('p', { className: 'path quiet', title: game.savePath }, masked(game.savePath))),
      el('div', { className: 'row' },
        el('button', { id: 'backup', className: 'btn main', 'data-key': 'backup', onclick: () => openBackup(game) }, t('game.backup')),
        el('button', { id: 'compare', className: 'btn', 'data-key': 'compare', disabled: all.length === 0, onclick: () => openCompare(all, all[0].id, 'now') }, t('game.compare')),
        el('button', { id: 'settings', className: 'btn', 'data-key': 'settings', onclick: () => openGame(game) }, t('game.settings')))),
    el('p', { id: 'watch', className: `watch ${kind}` }, el('span', { className: `dot ${kind}` }), el('span', {}, sentence)),
    el('p', { className: 'quiet rule' }, t('game.rule', { n: game.keepLast, days: game.keepDays })),
    el('div', { className: 'filters' },
      el('div', { role: 'group', 'aria-label': t('filter.label') }, ['all', 'pinned', 'auto', 'warning'].map((f) => el('button', { className: 'chip', 'data-key': `filter-${f}`, 'aria-pressed': String(f === filter), onclick: () => { filter = f; draw(); } }, t(`filter.${f}`)))),
      el('input', { type: 'search', 'data-key': 'search', placeholder: t('filter.search'), 'aria-label': t('filter.search'), value: search, oninput: (e) => { search = e.target.value; draw(); } })),
    ...(shown.length ? [...days].map(([name, list]) => el('section', { className: 'day' }, el('h3', {}, name), el('ol', {}, list.map((s) => drawSnapshot(s, all, s.id === current))))) : [el('p', { className: 'empty quiet' }, t(all.length ? 'list.nothing' : 'list.empty'))]),
  ];
}

function drawSnapshot(s, all, isCurrent) {
  const damaged = state.damaged.includes(s.id);
  const before = all[all.indexOf(s) + 1];
  const button = (name, work, options = {}) => el('button', { className: 'btn small', 'data-key': `${name}-${s.id}`, 'data-do': name, onclick: (e) => attempt(work, e.target), ...options }, options.label ?? t(`snap.${name}`));
  return el('li', { className: `snap ${s.warning || damaged ? 'warned' : ''} ${s.pinned ? 'pinned' : ''}`, 'data-id': s.id },
    el('div', { className: 'when' }, el('strong', {}, time(s.createdUtc)), el('span', { className: 'quiet' }, t(`trigger.${s.trigger}`))),
    el('div', { className: 'what' },
      el('p', { className: 'note' }, s.pinned && el('span', { className: 'star', title: t('filter.pinned') }, '★ '), s.note || el('span', { className: 'quiet' }, '—'), isCurrent && el('span', { className: 'tag now' }, t('snap.current')), s.tags.map((x) => el('span', { className: 'tag' }, x))),
      el('p', { className: 'quiet' }, `${t('snap.files', { n: s.fileCount })} · ${size(s.logicalBytes)} · ${t('snap.new', { size: size(s.storedBytes) })}`),
      s.warning && el('p', { className: 'warning' }, '⚠ ', warningText(s.warning), ' ', button('healthy', () => change(s, { confirmHealthy: true }))),
      damaged && el('p', { className: 'error' }, t('snap.damaged'))),
    el('div', { className: 'row' },
      button('restore', () => openRestore(s, refresh)),
      button('changes', () => openCompare(all, before?.id ?? s.id, before ? s.id : 'now')),
      button('edit', () => openEdit(s)),
      button('pin', () => change(s, { pinned: !s.pinned }), { label: t(s.pinned ? 'snap.unpin' : 'snap.pin'), 'aria-pressed': String(s.pinned) }),
      el('a', { className: 'btn small', href: zipLink(s.id), download: '', 'data-key': `zip-${s.id}` }, t('snap.zip')),
      button('delete', () => confirm(t('confirm.delete'), t('confirm.deleteText'), t('snap.delete'), async () => {
        await api('DELETE', `snapshots/${s.id}`);
        await finish('done.deleted');
      }), { disabled: s.pinned })));
}

/** The end of a path says the most, and the name of the user does not belong into a screenshot. The whole path is in the tooltip. */
function masked(path) {
  const parts = path.replace(/^[a-z]:\\users\\[^\\]+/i, '%USERPROFILE%').split('\\');
  return parts.length > 5 ? ['…', ...parts.slice(-3)].join('\\') : parts.join('\\');
}

async function finish(text) {
  await refresh();
  setTimeout(() => toast(t(text))); // after the dialog has closed
}
async function change(s, body) {
  await api('POST', `snapshots/${s.id}`, body);
  await refresh();
}

// ---- dialogs ------------------------------------------------------------------------------------------------

const tagsOf = (text) => text.split(',').map((x) => x.trim()).filter(Boolean);
const noteFields = (s) => [
  field(t('edit.note'), el('textarea', { name: 'note', rows: 2, maxLength: 500, value: s?.note ?? '' })),
  field(t('edit.tags'), el('input', { name: 'tags', value: s?.tags.join(', ') ?? '', autocomplete: 'off' })),
  check(t('edit.pin'), 'pinned', s?.pinned ?? false),
];
const readNote = (f) => ({ note: f.elements.note.value, tags: tagsOf(f.elements.tags.value), pinned: f.elements.pinned.checked });

function openBackup(game) {
  dialog({ title: t('edit.backup'), body: noteFields(), go: t('edit.go'), submit: async (f) => {
    await api('POST', `games/${game.id}/backup`, readNote(f));
    await finish('done.backup');
  } });
}
function openEdit(s) {
  dialog({ title: t('edit.change'), body: noteFields(s), go: t('form.save'), submit: async (f) => {
    await api('POST', `snapshots/${s.id}`, readNote(f));
    await finish('done.saved');
  } });
}

/** Adds a game, or changes one. `start` fills the fields, for example from the search for games. */
function openGame(game, start = {}) {
  const g = { title: '', savePath: '', launcher: 'Standalone', appId: '', watch: true, quietSeconds: 5, keepLast: 20, keepDays: 14, ...start, ...game };
  const count = (name, min, max) => el('input', { name, type: 'number', min, max, value: g[name], required: true });
  const template = !game && el('select', { name: 'template', onchange: (e) => {
    const x = state.templates.find((y) => y.id === e.target.value);
    if (x) Object.entries({ title: x.title, savePath: x.resolvedPath, launcher: x.launcher }).forEach(([k, v]) => (form.elements[k].value = v));
  } }, el('option', { value: '' }, t('form.none')), state.templates.map((x) => el('option', { value: x.id }, x.title)));
  const launcher = el('select', { name: 'launcher' }, ['Steam', 'Epic', 'GOG', 'Standalone'].map((x) => el('option', { value: x }, x === 'Standalone' ? t('form.standalone') : x)));
  launcher.value = g.launcher;
  const effect = el('p', { className: 'warning', role: 'status' });
  const read = () => ({
    title: form.elements.title.value, savePath: form.elements.savePath.value, launcher: launcher.value, appId: g.appId, watch: form.elements.watch.checked,
    ...Object.fromEntries(['quietSeconds', 'keepLast', 'keepDays'].map((k) => [k, form.elements[k].valueAsNumber || 0])),
  });
  const { form, box } = dialog({
    title: t(game ? 'form.change' : 'form.add'),
    body: [
      template && field(t('form.template'), template),
      el('div', { className: 'two' }, field(t('form.title'), el('input', { name: 'title', value: g.title, maxLength: 120, autocomplete: 'off' })), field(t('form.launcher'), launcher)),
      field(t('form.path'), el('input', { name: 'savePath', value: g.savePath, spellcheck: false, autocomplete: 'off' }), t('form.pathNote')),
      check(t('form.watch'), 'watch', g.watch),
      el('div', { className: 'three' }, field(t('form.quiet'), count('quietSeconds', 1, 600)), field(t('form.last'), count('keepLast', 1, 500)), field(t('form.days'), count('keepDays', 0, 365))),
      el('p', { className: 'quiet' }, t('form.keepNote')), effect,
    ],
    extra: game ? [el('button', { id: 'remove', type: 'button', className: 'btn danger', onclick: () => confirm(t('confirm.remove', { title: game.title }), t('confirm.removeText', { n: snapshotsOf(game.id).length }), t('form.remove'), async () => {
      await api('DELETE', `games/${game.id}`);
      box.close();
      await finish('done.deleted');
    }) }, t('form.remove'))] : [],
    go: t('form.save'),
    submit: async () => {
      const saved = await api('POST', game ? `games/${game.id}` : 'games', read());
      chosen = saved.id;
      await finish('done.saved');
    },
  });
  if (game) {
    form.addEventListener('input', async (e) => {
      if (!['keepLast', 'keepDays'].includes(e.target.name)) return;
      const { keepLast, keepDays } = read();
      const answer = keepLast >= 1 ? await api('GET', `games/${game.id}/retention?keepLast=${keepLast}&keepDays=${keepDays}`).catch(() => undefined) : undefined;
      effect.textContent = answer?.deletes ? t('form.wouldDelete', { n: answer.deletes }) : '';
    });
  }
}

async function openScan() {
  const { games } = await api('POST', 'discover');
  const used = new Set(state.games.map((g) => g.savePath.toLowerCase()));
  const { box } = dialog({
    title: t('scan.title'), wide: true,
    body: [el('p', { className: 'quiet' }, t('scan.note')), games.length ? el('ul', { className: 'files' }, games.map((g) => el('li', {}, el('div', { className: 'file' },
      el('span', { className: 'path' }, g.title, el('small', {}, ` ${g.launcherType}`)), el('span', { className: 'quiet' }, t(g.isKnownPath ? 'scan.known' : 'scan.unknown')),
      used.has(g.suggestedSavePath.toLowerCase()) ? el('span', { className: 'quiet' }, t('scan.added')) : el('button', { type: 'button', className: 'btn small', onclick: () => {
        box.close();
        openGame(undefined, { title: g.title, savePath: g.isKnownPath ? g.suggestedSavePath : '', launcher: g.launcherType, appId: g.launcherAppId });
      } }, t('top.add')))))) : el('p', {}, t('scan.none'))],
  });
}

// ---- top bar ------------------------------------------------------------------------------------------------

$('add').onclick = () => state && openGame();
$('scan').onclick = (e) => state && attempt(openScan, e.target);
$('audit').onclick = (e) => attempt(async () => {
  await api('POST', 'audit');
  await refresh();
  toast($('health').textContent, $('health').className === 'error');
}, e.target);
$('language').onclick = async () => {
  await loadLanguage(language() === 'en' ? 'tr' : 'en');
  remember('language', language());
  setTheme(document.documentElement.dataset.theme);
  draw();
};
function setTheme(theme) {
  document.documentElement.dataset.theme = theme;
  $('theme').textContent = t(theme === 'dark' ? 'top.light' : 'top.dark');
}
$('theme').onclick = () => {
  setTheme(document.documentElement.dataset.theme === 'dark' ? 'light' : 'dark');
  remember('theme', document.documentElement.dataset.theme);
};

// ---- keeping up to date -------------------------------------------------------------------------------------

async function refresh() {
  try {
    const next = await api('GET', `state${state ? `?since=${state.revision}` : ''}`);
    $('offline').hidden = true;
    if (!next) return;
    state = next;
    draw();
  } catch (e) {
    const known = ['offline', 'noKey'].includes(e.key);
    $('offline').hidden = !known;
    if (!known) throw e;
    $('offline').dataset.t = `error.${e.key}`; // stays right when the language changes
    $('offline').textContent = t(`error.${e.key}`);
  }
}
async function follow() {
  await refresh().catch((e) => console.error(e));
  setTimeout(follow, document.hidden ? 5000 : 1000);
}
// The link of a new start was opened in this tab: the addresses of the downloads need the new key too.
addEventListener('hashchange', () => {
  takeKey();
  state = undefined;
  refresh().catch(() => {});
});
document.addEventListener('visibilitychange', () => document.hidden || refresh().catch(() => {}));

const preferred = navigator.language.startsWith('tr') ? 'tr' : 'en';
await loadLanguage(['en', 'tr'].includes(recall('language')) ? recall('language') : preferred);
setTheme(['dark', 'light'].includes(recall('theme')) ? recall('theme') : matchMedia('(prefers-color-scheme: light)').matches ? 'light' : 'dark');
await follow();
