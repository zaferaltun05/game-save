(() => {
  let state = null;
  let selectedGameId = null;
  let pendingRestoreSnapId = null;
  let lang = localStorage.getItem('gs_lang') || (new URLSearchParams(location.search).get('lang') || 'en');
  let theme = localStorage.getItem('gs_theme') || (new URLSearchParams(location.search).get('theme') || 'dark');
  let dict = {};

  const $ = (id) => document.getElementById(id);
  const t = (key) => dict[key] || key;

  function fmtBytes(n) {
    if (n < 1024) return `${n} B`;
    if (n < 1048576) return `${(n / 1024).toFixed(1)} KB`;
    return `${(n / 1048576).toFixed(2)} MB`;
  }

  function showToast(msg) {
    const el = $('statusToast');
    el.textContent = msg;
    el.classList.remove('hidden');
    setTimeout(() => el.classList.add('hidden'), 3200);
  }

  async function api(url, opts = {}) {
    const headers = opts.body ? { 'Content-Type': 'application/json' } : {};
    const res = await fetch(url, { ...opts, headers });
    const data = await res.json();
    if (!res.ok) throw new Error(data.error || data.message || `HTTP ${res.status}`);
    return data;
  }

  async function loadLocale() {
    const res = await fetch(`/locales/${lang}.json`);
    dict = await res.json();
    document.documentElement.lang = lang;
    $('btnLang').textContent = lang.toUpperCase();
    document.querySelectorAll('[data-i18n]').forEach((el) => {
      const k = el.getAttribute('data-i18n');
      if (dict[k]) el.textContent = dict[k];
    });
    applyTheme();
  }

  function applyTheme() {
    document.documentElement.setAttribute('data-theme', theme);
    $('btnTheme').textContent = theme === 'dark' ? t('themeDark') : t('themeLight');
  }

  function render() {
    if (!state) return;
    const { stats, games, snapshots, templates, latestAudit } = state;

    $('statGames').textContent = String(stats.gameCount);
    $('statSnapshots').textContent = String(stats.snapshotCount);
    $('statAnomalies').textContent = String(stats.anomalyCount);
    $('statDedup').textContent = `${fmtBytes(stats.storedBytesTotal)} / ${fmtBytes(stats.logicalBytesTotal)}`;

    const banner = $('auditBanner');
    if (latestAudit) {
      banner.classList.remove('hidden');
      banner.classList.toggle('corrupt', latestAudit.blobsCorrupt > 0);
      const label = latestAudit.blobsCorrupt > 0 ? t('auditBannerCorrupt') : t('auditBannerOk');
      banner.textContent = `${label} · ${latestAudit.blobsChecked} ${t('auditBlobsLabel')} (${latestAudit.runUtc.slice(0, 19).replace('T', ' ')} UTC)`;
    } else {
      banner.classList.add('hidden');
    }

    if (!selectedGameId && games.length > 0) selectedGameId = games[0].id;
    if (selectedGameId && !games.some((g) => g.id === selectedGameId)) selectedGameId = games[0]?.id || null;

    const gameList = $('gameList');
    gameList.innerHTML = '';
    if (games.length === 0) {
      const li = document.createElement('li');
      li.className = 'empty-state';
      li.textContent = t('emptyGames');
      gameList.appendChild(li);
    } else {
      for (const g of games) {
        const gSnaps = snapshots.filter((s) => s.gameId === g.id);
        const hasAnom = gSnaps.some((s) => s.hasAnomaly);
        const dotClass = hasAnom ? 'amber' : (gSnaps.length > 0 ? 'jade' : '');
        const li = document.createElement('li');
        li.className = `game-item ${g.id === selectedGameId ? 'active' : ''}`;
        li.innerHTML = `
          <div>
            <div class="game-title">${escapeHtml(g.title)}</div>
            <div class="game-meta">${escapeHtml(g.launcherType)} · ${gSnaps.length} ${t('statSnapshots')}</div>
          </div>
          <span class="dot ${dotClass}" aria-hidden="true"></span>
        `;
        li.addEventListener('click', () => { selectedGameId = g.id; render(); });
        gameList.appendChild(li);
      }
    }

    const tplList = $('templateList');
    tplList.innerHTML = '';
    for (const tpl of templates.slice(0, 6)) {
      const li = document.createElement('li');
      li.className = 'template-item';
      li.innerHTML = `
        <div><strong>${escapeHtml(tpl.title)}</strong><div class="game-meta mono">${escapeHtml(tpl.pathTemplate)}</div></div>
        <span class="badge">${escapeHtml(tpl.launcherType)}</span>
      `;
      tplList.appendChild(li);
    }

    const activeGame = games.find((g) => g.id === selectedGameId);
    const header = $('gameHeader');
    const snapList = $('snapshotList');
    snapList.innerHTML = '';

    if (!activeGame) {
      header.classList.add('hidden');
      snapList.innerHTML = `<div class="empty-state">${escapeHtml(t('emptySnapshots'))}</div>`;
      return;
    }

    header.classList.remove('hidden');
    const displayPath = String(activeGame.savePath || '').replace(/^[A-Za-z]:\\Users\\[^\\]+/i, '%USERPROFILE%');
    header.innerHTML = `
      <div>
        <h2>${escapeHtml(activeGame.title)} <span class="badge badge-jade">${escapeHtml(activeGame.launcherType)}</span></h2>
        <div class="game-meta">${escapeHtml(t('savePathLabel'))}: <span class="mono">${escapeHtml(displayPath)}</span></div>
        <div class="game-meta">${escapeHtml(t('retentionLabel'))}: ${activeGame.maxVersions} ${escapeHtml(t('versionsUnit'))}</div>
      </div>
      <div class="game-header-actions">
        <button id="btnBackupNow" class="btn btn-primary">${escapeHtml(t('btnBackupNow'))}</button>
        <button id="btnDeleteGame" class="btn btn-danger">${escapeHtml(t('btnDeleteGame'))}</button>
      </div>
    `;
    $('btnBackupNow').addEventListener('click', async () => {
      try {
        await api(`/api/games/${activeGame.id}/backup`, { method: 'POST', body: JSON.stringify({ triggerType: 'Manual', label: 'Manual Snapshot' }) });
        await refresh();
        showToast('Snapshot created & SHA-256 verified.');
      } catch (e) { showToast(e.message); }
    });
    $('btnDeleteGame').addEventListener('click', async () => {
      await api(`/api/games/${activeGame.id}`, { method: 'DELETE' });
      selectedGameId = null;
      await refresh();
    });

    const gSnaps = snapshots.filter((s) => s.gameId === activeGame.id);
    if (gSnaps.length === 0) {
      snapList.innerHTML = `<div class="empty-state">${escapeHtml(t('emptySnapshots'))}</div>`;
      return;
    }

    for (const s of gSnaps) {
      const card = document.createElement('div');
      card.className = `snap-card ${s.hasAnomaly ? 'anomaly' : ''}`;
      card.innerHTML = `
        <div>
          <div class="snap-top">
            <strong class="mono">${escapeHtml(s.id)}</strong>
            <span class="badge">${escapeHtml(s.triggerType)}</span>
            ${s.isPinned ? `<span class="badge badge-pin">★ ${escapeHtml(t('badgePinned'))}</span>` : ''}
            ${s.hasAnomaly
              ? `<span class="badge badge-amber">⚠ ${escapeHtml(t('badgeAnomaly'))}</span>`
              : `<span class="badge badge-jade">✓ ${escapeHtml(t('badgeHealthy'))}</span>`}
          </div>
          <div class="game-meta">
            ${escapeHtml(s.label || '-')} · ${s.fileCount} files · ${fmtBytes(s.logicalBytes)} (+${fmtBytes(s.storedBytes)} stored) · ${s.createdUtc.slice(0, 19).replace('T', ' ')} UTC
          </div>
          ${s.hasAnomaly ? `<div class="anomaly-reason">${escapeHtml(s.anomalyReason)}</div>` : ''}
        </div>
        <div class="snap-actions">
          <button class="btn btn-sm" data-pin="${s.id}">${escapeHtml(s.isPinned ? t('btnUnpin') : t('btnPin'))}</button>
          <button class="btn btn-sm btn-primary" data-preview="${s.id}">${escapeHtml(t('btnRestorePreview'))}</button>
          <a class="btn btn-sm" href="/api/snapshots/${s.id}/export-zip" download>${escapeHtml(t('btnExportZip'))}</a>
        </div>
      `;
      card.querySelector('[data-pin]').addEventListener('click', async () => {
        await api(`/api/snapshots/${s.id}/pin`, { method: 'POST', body: '{}' });
        await refresh();
      });
      card.querySelector('[data-preview]').addEventListener('click', () => openRestorePreview(s.id));
      snapList.appendChild(card);
    }
  }

  async function openRestorePreview(snapId) {
    try {
      const preview = await api(`/api/snapshots/${snapId}/preview`);
      pendingRestoreSnapId = snapId;
      const rows = preview.items.map((it) => `
        <tr>
          <td class="mono">${escapeHtml(it.relativePath)}</td>
          <td><span class="badge ${it.action === 'Overwrite' ? 'badge-amber' : 'badge-jade'}">${escapeHtml(it.action)}</span></td>
          <td>${fmtBytes(it.snapshotSize)}</td>
          <td>${it.liveSize == null ? '-' : fmtBytes(it.liveSize)}</td>
        </tr>
      `).join('');
      $('restoreDiffBody').innerHTML = `
        <p class="game-meta mono">${escapeHtml(preview.savePath)}</p>
        <table class="diff-table">
          <thead><tr><th>File</th><th>Action</th><th>Snapshot</th><th>Live</th></tr></thead>
          <tbody>${rows}</tbody>
        </table>
      `;
      $('restoreModal').showModal();
    } catch (e) { showToast(e.message); }
  }

  function escapeHtml(s) {
    return String(s ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  }

  async function refresh() {
    state = await api('/api/state');
    render();
  }

  $('btnLang').addEventListener('click', async () => {
    lang = lang === 'en' ? 'tr' : 'en';
    localStorage.setItem('gs_lang', lang);
    await loadLocale();
    render();
  });
  $('btnTheme').addEventListener('click', () => {
    theme = theme === 'dark' ? 'light' : 'dark';
    localStorage.setItem('gs_theme', theme);
    applyTheme();
  });
  $('btnAddGame').addEventListener('click', () => $('addGameModal').showModal());
  $('btnCancelAdd').addEventListener('click', () => $('addGameModal').close());
  $('addGameForm').addEventListener('submit', async (e) => {
    e.preventDefault();
    const fd = new FormData(e.target);
    try {
      const created = await api('/api/games', {
        method: 'POST',
        body: JSON.stringify({
          title: fd.get('title'),
          launcherType: fd.get('launcherType'),
          exeName: fd.get('exeName'),
          savePath: fd.get('savePath'),
          maxVersions: Number(fd.get('maxVersions') || 20)
        })
      });
      selectedGameId = created.id;
      $('addGameModal').close();
      e.target.reset();
      await refresh();
      showToast('Game profile saved.');
    } catch (err) { showToast(err.message); }
  });

  $('btnSeedSample').addEventListener('click', async () => {
    try {
      await api('/api/seed-sample', { method: 'POST', body: '{}' });
      await refresh();
      showToast('Sample vault created.');
    } catch (e) { showToast(e.message); }
  });

  $('btnAudit').addEventListener('click', async () => {
    const res = await api('/api/audit', { method: 'POST', body: '{}' });
    await refresh();
    showToast(`Audit complete: ${res.blobsChecked} checked, ${res.blobsCorrupt} corrupt.`);
  });

  $('btnScan').addEventListener('click', async () => {
    const res = await api('/api/discover', { method: 'POST', body: '{}' });
    const panel = $('discoverPanel');
    const out = $('discoverResults');
    panel.classList.remove('hidden');
    if (!res.discovered || res.discovered.length === 0) {
      out.innerHTML = `<div class="empty-state">${escapeHtml(t('discoverEmpty'))}</div>`;
    } else {
      out.innerHTML = res.discovered.map((d) => `
        <div class="template-item">
          <div><strong>${escapeHtml(d.title)}</strong> <span class="badge">${escapeHtml(d.launcherType)}</span><div class="game-meta mono">${escapeHtml(d.suggestedSavePath)}</div></div>
        </div>
      `).join('');
    }
  });
  $('btnCloseDiscover').addEventListener('click', () => $('discoverPanel').classList.add('hidden'));

  $('btnCancelRestore').addEventListener('click', () => $('restoreModal').close());
  $('btnConfirmRestore').addEventListener('click', async () => {
    if (!pendingRestoreSnapId) return;
    try {
      const res = await api(`/api/snapshots/${pendingRestoreSnapId}/restore`, { method: 'POST', body: '{}' });
      $('restoreModal').close();
      await refresh();
      showToast(res.message);
    } catch (e) { showToast(e.message); }
  });

  (async () => {
    await loadLocale();
    await refresh();
  })();
})();
