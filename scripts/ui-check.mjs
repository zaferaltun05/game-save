// Uses GameSave like a player in a real browser, with real files and the real watcher. Then checks layout, contrast and language.
// Usage: dotnet build -c Release, npm install, node scripts/ui-check.mjs [--screenshots]
// BROWSER_CHANNEL chooses the installed browser: chrome (default) or msedge. GAMESAVE_EXE may point to an unpacked package.
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { chromium } from 'playwright-core';

const root = path.join(import.meta.dirname, '..');
const exe = process.env.GAMESAVE_EXE ?? path.join(root, 'src/GameSave.App/bin/Release/net10.0/GameSave.exe');
const channel = process.env.BROWSER_CHANNEL ?? 'chrome';
const shots = process.argv.includes('--screenshots') ? path.join(root, 'docs/screenshots') : null;
fs.mkdirSync(path.join(root, 'releases'), { recursive: true });
const work = fs.mkdtempSync(path.join(root, 'releases', 'ui-'));
const vault = path.join(work, 'vault');
const saves = path.join(work, 'Kayıtlar', 'Şövalye');
fs.mkdirSync(saves, { recursive: true });
const write = (name, text) => {
  fs.mkdirSync(path.dirname(path.join(saves, name)), { recursive: true });
  fs.writeFileSync(path.join(saves, name), text);
};
const read = (name) => fs.readFileSync(path.join(saves, name), 'utf8');

const start = (port) => new Promise((resolve, reject) => {
  const child = spawn(exe, ['--port', String(port), '--vault', vault, '--no-browser']);
  child.stderr.pipe(process.stderr);
  child.stdout.on('data', (chunk) => {
    const match = /(http:\/\/127\.0\.0\.1:(\d+))\/#key=([0-9a-f]+)/.exec(String(chunk));
    if (match) resolve({ child, url: match[1], port: Number(match[2]), page: match[0], headers: { 'X-GameSave-Key': match[3] } });
  });
  child.once('exit', () => reject(new Error('The program stopped.')));
});
const stop = ({ child }) => new Promise((resolve) => {
  child.once('exit', resolve);
  child.kill();
});

let server;
let browser;
const problems = [];
let steps = 0;
const step = async (name, action) => {
  await action();
  steps += 1;
  console.log(`ok   ${name}`);
};

/** Finds text that is hard to read, cut off, outside the window or in the wrong language, and controls without a name. */
const inspect = (page, foreign) => page.evaluate((foreignTexts) => {
  const found = [];
  const wrong = new Set(foreignTexts);
  const canvas = document.createElement('canvas').getContext('2d', { willReadFrequently: true });
  const rgba = (color) => {
    canvas.clearRect(0, 0, 1, 1);
    canvas.fillStyle = color;
    canvas.fillRect(0, 0, 1, 1);
    const [r, g, b, a] = canvas.getImageData(0, 0, 1, 1).data;
    return [r, g, b, a / 255];
  };
  const over = (top, below) => [0, 1, 2].map((i) => top[i] * top[3] + below[i] * (1 - top[3]));
  const background = (element) => {
    const layers = [];
    for (let e = element; e; e = e.parentElement) {
      layers.push(rgba(getComputedStyle(e).backgroundColor));
      if (layers.at(-1)[3] === 1) break;
    }
    return layers.reverse().reduce((below, top) => over(top, below), [255, 255, 255]);
  };
  const luminance = (rgb) => {
    const [r, g, b] = rgb.map((v) => (v / 255 <= 0.04045 ? v / 255 / 12.92 : ((v / 255 + 0.055) / 1.055) ** 2.4));
    return 0.2126 * r + 0.7152 * g + 0.0722 * b;
  };
  const scope = [...document.querySelectorAll('dialog[open]')].at(-1) ?? document.body;
  for (const element of scope.querySelectorAll('*')) {
    const box = element.getBoundingClientRect();
    if (!box.width || element.tagName === 'OPTION' || getComputedStyle(element).visibility === 'hidden') continue;
    if (/^(BUTTON|INPUT|SELECT|TEXTAREA|A)$/.test(element.tagName) && !(element.getAttribute('aria-label') || element.labels?.[0]?.textContent || element.textContent).trim()) found.push(`no name: ${element.outerHTML.slice(0, 80)}`);
    const text = [...element.childNodes].filter((n) => n.nodeType === 3).map((n) => n.data).join('').trim() || (/^(INPUT|TEXTAREA)$/.test(element.tagName) ? element.value : '');
    if (!text) continue;
    if (wrong.has(text)) found.push(`not translated: ${text}`);
    if (/\{\w+\}|undefined|NaN|\[object/.test(text) || /^[a-z]+\.[a-zA-Z.]+$/.test(text)) found.push(`not a sentence: ${text.slice(0, 60)}`);
    const style = getComputedStyle(element);
    if (box.right > innerWidth + 1 || box.left < -1) found.push(`outside: ${text.slice(0, 40)}`);
    if (!element.disabled) {
      const below = background(element);
      const [a, b] = [luminance(over(rgba(style.color), below)), luminance(below)].sort((x, y) => y - x);
      const ratio = (a + 0.05) / (b + 0.05);
      if (ratio < 4.5) found.push(`contrast ${ratio.toFixed(2)}: ${text.slice(0, 40)}`);
    }
    const hides = element.tagName === 'BUTTON' || style.overflowX === 'hidden';
    if (hides && element.scrollWidth > element.clientWidth + 1) found.push(`cut off: ${text.slice(0, 40)}`);
  }
  if (document.documentElement.scrollWidth > innerWidth) found.push('page scrolls sideways');
  return found;
}, foreign);

try {
  server = await start(0);
  browser = await chromium.launch({ channel });
  const context = await browser.newContext({ viewport: { width: 1366, height: 900 }, acceptDownloads: true, locale: 'en-US', colorScheme: 'dark' });
  const page = await context.newPage();
  page.setDefaultTimeout(15_000);
  let expectErrors = false;
  const watch = (p) => {
    p.on('pageerror', (error) => problems.push(`page error: ${error.message}`));
    p.on('console', (message) => message.type() === 'error' && !expectErrors && !/status of 4\d\d/.test(message.text()) && problems.push(message.text()));
    p.on('request', (request) => !request.url().startsWith(server.url) && !/^(blob|data):/.test(request.url()) && problems.push(`foreign address: ${request.url()}`));
  };
  watch(page);

  const button = (name) => page.getByRole('button', { name, exact: true });
  const box = page.locator('dialog[open]').last();
  const inBox = (name) => box.getByRole('button', { name, exact: true });
  const closed = () => page.locator('dialog').waitFor({ state: 'detached' });
  const rows = page.locator('.snap');
  const count = async (n) => {
    await page.waitForFunction((m) => document.querySelectorAll('.snap').length === m, n);
  };
  const quiet = () => page.locator('#watch.watching').waitFor();
  const snapshots = async () => (await (await page.request.get(`${server.url}/api/state`, { headers: server.headers })).json()).snapshots;

  await step('the empty page explains the start', async () => {
    await page.goto(server.url);
    await page.getByText('opened without its link').waitFor();
    await page.goto(server.page); // the same tab: only the part behind # changes
    await page.getByText('No game yet').waitFor();
    assert.equal(page.url(), `${server.url}/`, 'the key does not stay in the address');
    await page.reload();
    await page.getByText('No game yet').waitFor();
    assert.equal(await page.locator('#offline').isVisible(), false);
    assert.equal(await page.locator('#side').isVisible(), false);
  });

  await step('a wrong folder is explained and the form stays open', async () => {
    await button('Add game').first().click();
    await box.getByLabel('Name', { exact: true }).fill('Şövalye <b>2</b>');
    const folder = box.getByLabel(/^Save folder/);
    for (const [value, answer] of [['', 'enter the save folder'], ['saves', 'full path'], ['C:\\', 'much more than saves'], [vault, 'belongs to the backups'], [path.join(saves, 'nothing'), 'does not exist']]) {
      await folder.fill(value);
      await inBox('Save').click();
      await box.locator('.error', { hasText: answer }).waitFor();
    }
    await folder.fill(saves);
    await box.getByLabel('Seconds of quiet before a backup').fill('1');
    write('slot1.sav', 'hero=Işıl\nlevel=1\nzone=Harbour\n');
    write('config.ini', 'volume=5\n');
    await inBox('Save').click();
    await closed();
    assert.equal(await page.locator('.head h2').textContent(), 'Şövalye <b>2</b>');
  });

  await step('the watcher saves by itself, once for many writes', async () => {
    await count(1);
    await quiet();
    for (let level = 2; level <= 12; level += 1) {
      write('slot1.sav', `hero=Işıl\nlevel=${level}\nzone=Harbour\n`);
      await page.waitForTimeout(60);
    }
    await count(2);
    await quiet();
    await page.waitForTimeout(1500);
    assert.equal(await rows.count(), 2);
    assert.match(await rows.first().textContent(), /Automatic.*Folder now/s);
  });

  await step('a file that the game still writes is named and never saved half', async () => {
    const handle = fs.openSync(path.join(saves, 'slot1.sav'), 'r+');
    try {
      fs.writeSync(handle, 'hero=Işıl\nlevel=13', 0);
      fs.fsyncSync(handle);
      await page.locator('#watch.blocked', { hasText: 'slot1.sav is still open in the game' }).waitFor();
      await page.waitForTimeout(1500);
      assert.equal(await rows.count(), 2);
      fs.ftruncateSync(handle, 0);
      fs.writeSync(handle, 'hero=Işıl\nlevel=13\nzone=Castle\n', 0);
    } finally {
      fs.closeSync(handle);
    }
    await count(3);
    await quiet();
  });

  await step('a milestone gets a note, tags and a pin, and cannot be deleted', async () => {
    await button('Back up now').click();
    await box.getByLabel('Note').fill('Before the dragon <img src=x onerror=alert(1)>');
    await box.getByLabel('Tags, separated by commas').fill('boss, Zindan');
    await box.getByLabel('Pin: never delete automatically').check();
    await inBox('Back up').click();
    await closed();
    await count(4);
    const row = rows.first();
    assert.match(await row.textContent(), /★ Before the dragon <img src=x onerror=alert\(1\)>/);
    assert.deepEqual(await row.locator('.tag:not(.now)').allTextContents(), ['boss', 'Zindan']);
    assert.equal(await row.getByRole('button', { name: 'Delete' }).isDisabled(), true);
    assert.equal(await page.locator('#game img').count(), 0);
  });

  await step('filter and search work while the list changes', async () => {
    await button('Pinned').click();
    assert.equal(await rows.count(), 1);
    await button('All').click();
    const search = page.getByRole('searchbox');
    await search.pressSequentially('zindan');
    assert.equal(await rows.count(), 1);
    write('config.ini', 'volume=7\n');
    await page.waitForFunction(() => document.querySelector('#games small').textContent.startsWith('5 '));
    assert.equal(await search.evaluate((e) => e === document.activeElement), true);
    await search.pressSequentially('x');
    await page.getByText('Nothing matches').waitFor();
    await search.fill('');
    await count(5);
    await quiet();
  });

  await step('the comparison shows files and the lines inside them', async () => {
    write('slot2.sav', 'hero=Bora\n');
    fs.rmSync(path.join(saves, 'config.ini'));
    await count(6);
    await button('Compare').click();
    const list = await snapshots();
    await box.getByText('Both states are the same.').waitFor();
    await box.getByLabel('From').selectOption(list.at(-1).id);
    await box.getByText('3 files are the same').waitFor({ state: 'detached' });
    await box.locator('.count.changed').waitFor();
    assert.deepEqual(await box.locator('.count').allTextContents(), ['+ 1 Added', '~ 1 Changed', '− 1 Deleted']);
    await box.locator('summary', { hasText: 'slot1.sav' }).click();
    await box.locator('.lines .plus', { hasText: 'level=13' }).waitFor();
    assert.equal(await box.locator('.lines .minus', { hasText: 'level=1' }).count(), 1);
    await inBox('Close').click();
    await closed();
  });

  await step('a restore shows first what it does, then the folder is exactly the same', async () => {
    const pinned = page.locator('.snap.pinned');
    await pinned.getByRole('button', { name: 'Restore' }).click();
    await box.locator('.sign').first().waitFor();
    const listed = async () => (await box.locator('.files li').allTextContents()).map((x) => x.trim()).sort();
    assert.deepEqual(await listed(), ['+config.iniPut back', '−slot2.savRemoved'].sort());
    await box.getByLabel('Keep files that the snapshot does not have').check();
    assert.deepEqual(await listed(), ['+config.iniPut back']);
    await box.getByLabel('Keep files that the snapshot does not have').uncheck();
    await inBox('Restore').click();
    await page.locator('#toast', { hasText: 'Restored: 1 written, 1 removed' }).waitFor();
    assert.deepEqual(fs.readdirSync(saves).sort(), ['config.ini', 'slot1.sav']);
    assert.equal(read('config.ini'), 'volume=5\n');
    await page.waitForTimeout(2500);
    assert.equal(await rows.count(), 6, 'the restore itself must not become a snapshot');
    assert.match(await pinned.textContent(), /Folder now/);
  });

  await step('a file in use stops the restore and nothing is changed', async () => {
    const handle = fs.openSync(path.join(saves, 'slot1.sav'), 'r+');
    try {
      expectErrors = true;
      await rows.last().getByRole('button', { name: 'Restore' }).click();
      await page.locator('#toast.bad', { hasText: 'The game is just writing slot1.sav' }).waitFor();
      expectErrors = false;
    } finally {
      fs.closeSync(handle);
    }
    assert.match(read('slot1.sav'), /level=13/);
  });

  await step('a damaged backup is found, marked and repaired by the next one', async () => {
    const blobs = path.join(vault, 'blobs');
    const hash = Buffer.from(await crypto.subtle.digest('SHA-256', fs.readFileSync(path.join(saves, 'slot1.sav')))).toString('hex');
    fs.writeFileSync(path.join(blobs, hash.slice(0, 2), `${hash}.gz`), 'rubbish');
    await button('Check backups').click();
    await page.locator('#health.error', { hasText: '1 of' }).waitFor();
    assert.ok(await page.getByText('Cannot be restored completely').count() >= 2);
    await button('Back up now').click();
    await inBox('Back up').click();
    await closed();
    await count(7);
    await page.getByText('Cannot be restored completely').first().waitFor({ state: 'detached' });
    await button('Check backups').click();
    await page.locator('#health', { hasText: 'stored contents are intact' }).waitFor();
  });

  await step('a crash that empties a save is recognised', async () => {
    write('slot1.sav', '');
    const row = page.locator('.snap.warned');
    await row.getByText('slot1.sav is empty, before it had').waitFor();
    await button('Suspicious').click();
    assert.equal(await rows.count(), 1);
    await row.getByRole('button', { name: 'This is right' }).click();
    await page.getByText('Nothing matches').waitFor();
    await button('All').click();
    write('slot1.sav', 'hero=Işıl\nlevel=14\nzone=Castle\n');
    await count(9);
    await quiet();
  });

  await step('smaller limits say what they delete, and pinned and manual snapshots stay', async () => {
    await button('Settings').click();
    await box.getByLabel('One per day for so many days').fill('0');
    await box.getByLabel('Automatic snapshots to keep').fill('2');
    await box.getByText('This deletes 5 old automatic snapshots at once.').waitFor();
    await inBox('Save').click();
    await closed();
    await count(4);
    const left = await snapshots();
    assert.deepEqual(left.map((s) => s.trigger).sort(), ['Auto', 'Auto', 'Manual', 'Manual']);
  });

  await step('the ZIP download contains the save', async () => {
    const [download] = await Promise.all([page.waitForEvent('download'), page.locator('.snap.pinned').getByRole('link', { name: 'ZIP' }).click()]);
    const data = fs.readFileSync(await download.path());
    assert.equal(data.subarray(0, 4).toString('latin1'), 'PK\x03\x04');
    assert.ok(data.includes('slot1.sav') && data.includes('config.ini'));
  });

  await step('a second tab follows, and a stopped program is told', async () => {
    const other = await context.newPage();
    watch(other);
    await other.goto(server.page);
    await other.locator('.snap').first().waitFor();
    await page.locator('.snap').last().getByRole('button', { name: 'Note' }).click();
    await box.getByLabel('Note').fill('seen in both');
    await inBox('Save').click();
    await other.getByText('seen in both').waitFor();
    await other.close();

    expectErrors = true;
    await stop(server);
    await page.locator('#offline').waitFor();
    write('slot1.sav', 'hero=Işıl\nlevel=15\nzone=Castle\n'); // the player goes on while nobody watches
    server = await start(server.port);
    await page.getByText('GameSave was started again').waitFor(); // a new start has a new key
    await page.goto(server.page);
    await page.locator('#offline').waitFor({ state: 'hidden' });
    expectErrors = false;
    await page.locator('.snap', { hasText: 'Folder now' }).waitFor();
    await page.waitForFunction(async (headers) => (await (await fetch('/api/state', { headers })).json()).snapshots.length === 4, server.headers);
    await quiet();
  });

  await step('language and theme are there after a reload', async () => {
    await button('Türkçe').click();
    await button('Açık').click();
    await page.reload();
    await page.getByRole('button', { name: 'Şimdi yedekle' }).waitFor();
    assert.equal(await page.locator('html').getAttribute('data-theme'), 'light');
    await button('English').click();
    await button('Dark').click();
  });

  await step('a removed game is gone, its folder stays', async () => {
    await button('Settings').click();
    await inBox('Remove game').click();
    await box.getByText('4 snapshots are deleted').waitFor();
    await inBox('Remove game').click();
    await page.getByText('No game yet').waitFor();
    assert.match(read('slot1.sav'), /level=15/);
    assert.deepEqual(fs.readdirSync(path.join(vault, 'blobs'), { recursive: true }).filter((f) => f.endsWith('.gz')), []);
  });

  const views = {
    start: async () => {},
    studio: async () => {
      if (await page.locator('#sample').count()) {
        await page.locator('#sample').click();
        await count(3);
        await page.locator('#watch.watching').waitFor();
      }
    },
    compare: async () => {
      await page.locator('#compare').click();
      await box.locator('.pair select').first().selectOption((await snapshots()).at(-1).id);
      await box.locator('.pair select').last().selectOption((await snapshots())[1].id);
      await box.locator('.count.changed').waitFor();
      await box.locator('summary').first().click();
      await box.locator('.lines').first().waitFor();
    },
    restore: async () => {
      await page.locator('.snap.pinned [data-do=restore]').click();
      await box.locator('.sign').first().waitFor();
    },
    settings: async () => {
      await page.locator('#settings').click();
      await box.locator('input[name=keepLast]').waitFor();
    },
    backup: async () => {
      await page.locator('#backup').click();
      await box.locator('textarea').waitFor();
    },
    scan: async () => {
      await page.locator('#scan').click();
      await box.locator('h2').waitFor();
    },
  };
  await step(`nothing is unreadable, cut off or untranslated: ${Object.keys(views).length} views × 2 languages × 2 themes × 4 widths`, async () => {
    const texts = Object.fromEntries(['en', 'tr'].map((l) => [l, JSON.parse(fs.readFileSync(path.join(root, 'src/GameSave.App/wwwroot/locales', `${l}.json`), 'utf8'))]));
    const differs = (l, o) => Object.keys(texts[l]).filter((k) => texts[l][k] !== texts[o][k] && k !== 'top.language').map((k) => texts[o][k]).filter((v) => !Object.values(texts[l]).includes(v));
    await page.locator('#toast').waitFor({ state: 'hidden' }); // the last message is still in the old language
    for (const [name, open] of Object.entries(views)) {
      await page.setViewportSize({ width: 1366, height: 900 });
      for (const language of ['en', 'tr']) {
        if ((await page.locator('html').getAttribute('lang')) !== language) await page.locator('#language').click();
        await page.waitForFunction((l) => document.documentElement.lang === l, language);
        for (const theme of ['dark', 'light']) {
          if ((await page.locator('html').getAttribute('data-theme')) !== theme) await page.locator('#theme').click();
          await open();
          for (const width of [1366, 1100, 768, 390]) {
            await page.setViewportSize({ width, height: 900 });
            for (const p of await inspect(page, differs(language, language === 'en' ? 'tr' : 'en'))) problems.push(`${name} ${language} ${theme} ${width}: ${p}`);
          }
          await page.setViewportSize({ width: 1366, height: 860 });
          // Never the settings: they show the full path, and with it the name of the user.
          const shot = { 'studio en dark': 'vault-dark-en', 'studio tr light': 'vault-light-tr', 'compare tr dark': 'compare-dark-tr', 'restore en light': 'restore-light-en' }[`${name} ${language} ${theme}`];
          if (shots && shot) await page.screenshot({ path: path.join(shots, `${shot}.png`) });
          if (await box.count()) {
            await page.keyboard.press('Escape');
            await closed();
          }
        }
      }
    }
  });
  const all = [...new Set(problems)];
  assert.equal(all.length, 0, `\n${all.slice(0, 40).join('\n')}`);
  console.log(`All ${steps} interface checks passed in ${channel} ${browser.version()}.`);
} finally {
  await browser?.close();
  if (server?.child.exitCode === null) await stop(server);
  fs.rmSync(work, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 });
}
