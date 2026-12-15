(() => {
  'use strict';
  const call = window.qy.call;

  function formatBytes(value) {
    const size = Math.max(0, Number(value) || 0);
    if (size < 1024) return size + ' B';
    const units = ['KB', 'MB', 'GB'];
    let unit = 0, scaled = size / 1024;
    while (scaled >= 1024 && unit < units.length - 1) {scaled /= 1024; unit += 1;}
    return scaled.toFixed(1) + ' ' + units[unit];
  }

  function joinPath(parent, child) {
    const base = String(parent || '').replace(/[\\/]+$/, '');
    return base ? base + '\\' + child : child;
  }

  function mount(body, ui) {
    const {el, btn, status, say, title, actions, perform} = ui;
    const note = status();
    const state = {stats: null, info: null};
    let turn = 0;

    function heading() {
      title('设备存储与清理', '这里只显示本机占用；统计时不会改动对话和资料库的内容。');
    }

    function metric(label, value, big) {
      const box = el('div', 'qs-storage-metric');
      box.append(el('small', '', label), el('strong', big ? 'qs-storage-big' : '', value));
      return box;
    }

    function grid() {
      return el('div', 'qs-storage-grid');
    }

    function card(label) {
      const section = el('section', 'qs-group qs-storage-card');
      section.setAttribute('aria-label', label);
      section.append(el('h4', 'qs-storage-title', label));
      return section;
    }

    function fileRow(name, size, path) {
      const row = el('div', 'qs-storage-file');
      row.append(el('span', 'qs-storage-file-name', name), el('span', 'qs-storage-file-size', formatBytes(size)));
      if (path) row.append(el('span', 'qs-storage-path', path));
      return row;
    }

    function showError(error) {
      body.replaceChildren();
      heading();
      const box = card('无法读取存储信息');
      box.append(el('p', 'qs-note', (error && error.message) || '存储信息读取失败。'));
      box.append(actions(btn('重试', () => void perform(note, '正在重试…', () => load(true)), true)));
      body.append(box, note);
      say(note, '读取失败，可重试。', true);
    }

    async function load(initial) {
      const current = ++turn;
      if (initial) {
        body.replaceChildren();
        heading();
        body.append(el('p', 'qs-note', '正在读取存储占用…'), note);
      }
      try {
        const [stats, info] = await Promise.all([Promise.resolve(window.QyApp.storageStats()), call('storage.info')]);
        if (current !== turn || !body.isConnected) return false;
        state.stats = stats || {threads: {total: 0, active: 0, archived: 0, messages: 0, bytes: 0}, documents: {count: 0, bytes: 0}};
        state.info = info || {};
        draw();
        return true;
      } catch (error) {
        if (current === turn && body.isConnected) showError(error);
        return false;
      }
    }

    function removeArchived() {
      const total = state.stats && state.stats.threads ? state.stats.threads.archived : 0;
      if (!total) return;
      void (async () => {
        const confirmed = await call('native.confirm', {
          title: '删除所有已归档对话？', action: '删除', danger: true,
          message: '将删除 ' + total + ' 段已归档对话，其中的消息会从本机移除，无法恢复。资料库中的文档会保留。'
        });
        if (!confirmed) {say(note, '已取消删除。'); return;}
        await perform(note, '正在删除已归档对话…', async () => {
          const removed = await window.QyApp.deleteArchivedChats();
          say(note, '已删除 ' + removed + ' 段归档对话。');
          await load(true);
        });
      })();
    }

    function clearCache() {
      void (async () => {
        const confirmed = await call('native.confirm', {
          title: '清理 WebView 缓存？', action: '清理缓存',
          message: '将删除 WebView 的缓存文件，不会删除 Cookies、本地存储、登录数据、对话或资料库。'
        });
        if (!confirmed) {say(note, '已取消清理。'); return;}
        await perform(note, '正在清理缓存…', async () => {
          const result = await call('storage.clearCache');
          say(note, '已清理 ' + formatBytes(result && result.freedBytes) + '。');
          await load(true);
        });
      })();
    }

    function draw() {
      body.replaceChildren();
      heading();
      const stats = state.stats || {}, info = state.info || {};
      const threads = stats.threads || {total: 0, active: 0, archived: 0, messages: 0, bytes: 0};
      const documents = stats.documents || {count: 0, bytes: 0};
      const worktrees = info.taskWorktrees || {count: 0, bytes: 0, partial: false};
      const cards = el('div', 'qs-storage-cards');

      const chat = card('对话'), chatGrid = grid();
      chatGrid.append(metric('总对话', String(threads.total)), metric('活跃', String(threads.active)),
        metric('已归档', String(threads.archived)), metric('消息数', String(threads.messages)),
        metric('估算大小', formatBytes(threads.bytes), true));
      chat.append(chatGrid, el('p', 'qs-storage-note', '只统计对话和消息内容的本机占用，不会改动对话。'));
      if (threads.archived > 0) {
        const remove = btn('删除已归档对话', () => removeArchived());
        remove.className = 'qs-storage-danger';
        chat.append(actions(remove));
      }

      const library = card('资料库'), libraryGrid = grid();
      libraryGrid.append(metric('文档', String(documents.count) + ' 份'), metric('估算大小', formatBytes(documents.bytes), true));
      library.append(libraryGrid, el('p', 'qs-storage-note', '在资料库中逐项管理文档；这里只统计占用，不提供删除。'));

      const cache = card('缓存'), cacheGrid = grid();
      cacheGrid.append(metric('WebView 缓存', formatBytes(info.webViewBytes), true));
      cache.append(cacheGrid,
        el('p', 'qs-storage-note', '清理只删除 WebView 缓存，不会删除 Cookies、本地存储、登录数据、对话或资料库。'),
        el('span', 'qs-storage-path', info.webViewDir || ''),
        actions(btn('清理缓存', () => clearCache())));

      const trees = card('任务工作树'), treeGrid = grid();
      treeGrid.append(metric('任务工作树', String(worktrees.count || 0) + ' 个任务工作树'),
        metric('占用', (worktrees.partial ? '约 ' : '') + formatBytes(worktrees.bytes), true));
      trees.append(treeGrid, el('p', 'qs-storage-note', '任务工作树由编程任务在合并或放弃时管理，此处不删除。'));

      const local = card('本机文件');
      local.append(
        fileRow('工作区', info.workspaceBytes, joinPath(info.workspaceDir, 'workspace.json')),
        fileRow('配置', info.configBytes, joinPath(info.workspaceDir, 'connections.v1.dpapi')),
        fileRow('用量账本', info.ledgerBytes, joinPath(info.workspaceDir, 'official-usage.v1.json')),
        fileRow('日志', info.logBytes, joinPath(info.workspaceDir, 'logs')));

      cards.append(chat, library, cache, trees, local);
      body.append(cards, note);
    }

    void load(true);
  }

  window.QyStorage = Object.freeze({mount});
})();
