// Small helpers: elements, texts, numbers and requests. Everything from outside goes into the page as text, never as HTML.

export const $ = (id) => document.getElementById(id);

export function el(tag, options = {}, ...children) {
  const node = document.createElement(tag);
  for (const [key, value] of Object.entries(options)) {
    if (value === undefined || value === null || value === false) continue;
    if (key.startsWith('on')) node.addEventListener(key.slice(2), value);
    else if (key in node && key !== 'list') node[key] = value;
    else node.setAttribute(key, value === true ? '' : value);
  }
  node.append(...children.flat(Infinity).filter((c) => c !== undefined && c !== null && c !== false));
  return node;
}

// ---- texts --------------------------------------------------------------------------------------------------

let texts = {};
let locale = 'en';
export const language = () => locale;

export async function loadLanguage(name) {
  texts = await (await fetch(`/locales/${name}.json`)).json();
  locale = name;
  document.documentElement.lang = name;
  for (const node of document.querySelectorAll('[data-t]')) node.textContent = t(node.dataset.t);
}

/** A text with its values. With `n`, the singular or plural form is taken if there is one. */
export function t(key, values = {}) {
  const text = texts[key] ?? texts[`${key}.${new Intl.PluralRules(locale).select(Number(values.n ?? 0))}`] ?? key;
  return text.replace(/\{(\w+)\}/g, (_, name) => (typeof values[name] === 'number' ? number(values[name]) : String(values[name] ?? '')));
}
export const number = (n, digits = 0) => new Intl.NumberFormat(locale, { maximumFractionDigits: digits }).format(n);
export function size(bytes) {
  const units = ['B', 'KB', 'MB', 'GB'];
  let [value, unit] = [Math.abs(bytes), 0];
  while (value >= 1024 && unit < 3) [value, unit] = [value / 1024, unit + 1];
  return `${bytes < 0 ? '−' : ''}${number(value, unit ? 1 : 0)} ${units[unit]}`;
}
export const time = (utc) => new Intl.DateTimeFormat(locale, { hour: '2-digit', minute: '2-digit', second: '2-digit', hour12: false }).format(new Date(utc));
export const dateTime = (utc) => new Intl.DateTimeFormat(locale, { dateStyle: 'medium', timeStyle: 'short', hourCycle: 'h23' }).format(new Date(utc));
export function day(utc) {
  const [date, today] = [new Date(utc), new Date()];
  const start = (d) => new Date(d.getFullYear(), d.getMonth(), d.getDate()).getTime();
  const ago = Math.round((start(today) - start(date)) / 86_400_000);
  if (ago === 0) return t('list.today');
  if (ago === 1) return t('list.yesterday');
  return new Intl.DateTimeFormat(locale, { dateStyle: 'full' }).format(date);
}

/** Values of a warning or an error; the ones that are bytes are written as sizes. */
export function warningText(warning) {
  const values = { ...warning.values };
  if (warning.key !== 'filesGone') for (const k of ['before', 'now']) if (typeof values[k] === 'number') values[k] = size(values[k]);
  return t(`warning.${warning.key}`, values);
}
export const problemText = (key, values = {}) => t(`error.${key}`, values ?? {}).trim();

// ---- requests -----------------------------------------------------------------------------------------------

export class ApiError extends Error {
  constructor(key, values) {
    super(problemText(key, values));
    this.key = key;
  }
}
// The program puts its key behind "#", which is never sent to a server. It stays in this tab, so that reloading works.
let key = '';
export function takeKey() {
  const found = /^#key=([0-9a-f]+)$/.exec(location.hash)?.[1];
  try {
    if (found) sessionStorage.setItem('key', found);
    key = found ?? sessionStorage.getItem('key') ?? key;
  } catch {
    key = found ?? key; // storage is switched off
  }
  if (found) history.replaceState(null, '', location.pathname);
}
takeKey();
export const zipLink = (id) => `/api/snapshots/${encodeURIComponent(id)}/zip?key=${key}`;

export async function api(method, path, body) {
  let response;
  try {
    response = await fetch(`/api/${path}`, method === 'GET' ? { headers: { 'X-GameSave-Key': key } } : { method, headers: { 'Content-Type': 'application/json', 'X-GameSave-Key': key }, body: JSON.stringify(body ?? {}) });
  } catch {
    throw new ApiError('offline');
  }
  if (response.status === 204) return undefined;
  const answer = await response.json().catch(() => ({ error: 'unexpected' }));
  if (!response.ok) throw new ApiError(answer.error ?? 'unexpected', answer.values);
  return answer;
}

let hide;
export function toast(text, bad = false) {
  const box = $('toast');
  // Inside an open dialog, otherwise the dialog would cover the message.
  ([...document.querySelectorAll('dialog[open]')].at(-1) ?? document.body).append(box);
  box.textContent = text;
  box.className = bad ? 'show bad' : 'show';
  clearTimeout(hide);
  hide = setTimeout(() => (box.className = ''), bad ? 8000 : 3500);
}

/** Runs something for a button: switched off meanwhile, and an error is told. */
export async function attempt(work, button) {
  if (button) button.disabled = true;
  try {
    return await work();
  } catch (e) {
    if (!(e instanceof ApiError)) console.error(e);
    toast(e instanceof ApiError ? e.message : problemText('unexpected'), true);
    return undefined;
  } finally {
    if (button) button.disabled = false;
  }
}

// ---- dialogs ------------------------------------------------------------------------------------------------

/** Opens a dialog that is removed when it closes. `submit` keeps it open by returning false or by failing. */
export function dialog({ title, wide, body, submit, go, danger, extra = [] }) {
  const id = `d${Math.random().toString(36).slice(2)}`;
  const error = el('p', { className: 'error', role: 'alert' });
  const send = submit && el('button', { className: danger ? 'btn danger' : 'btn main', type: 'submit' }, go);
  const form = el('form', { method: 'dialog', noValidate: true },
    el('h2', { id }, title), el('div', { className: 'content' }, body), error,
    el('div', { className: 'buttons' }, extra, el('button', { className: 'btn push', type: 'button', onclick: () => box.close() }, submit ? t('form.cancel') : t('form.close')), send));
  const box = el('dialog', { className: wide ? 'wide' : '', 'aria-labelledby': id }, form);
  form.addEventListener('submit', async (e) => {
    e.preventDefault();
    if (!submit || send.disabled) return;
    error.textContent = '';
    send.disabled = true;
    try {
      if ((await submit(form)) !== false) box.close();
    } catch (x) {
      if (!(x instanceof ApiError)) console.error(x);
      error.textContent = x instanceof ApiError ? x.message : problemText('unexpected');
    } finally {
      send.disabled = false;
    }
  });
  box.addEventListener('close', () => {
    document.body.append($('toast'));
    box.remove();
  });
  document.body.append(box);
  box.showModal();
  return { box, form, send };
}
export const confirm = (title, text, go, work) => dialog({ title, body: el('p', {}, text), go, danger: true, submit: work });

export const field = (label, input, note) => el('label', { className: 'field' }, el('span', {}, label), input, note && el('small', {}, note));
export const check = (label, name, checked) => el('label', { className: 'check' }, el('input', { type: 'checkbox', name, checked }), el('span', {}, label));
