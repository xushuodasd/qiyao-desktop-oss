(() => {
  'use strict';
  const call = window.qy.call;

  const blank = value => {
    if (value === undefined || value === null) return '—';
    const text = String(value).trim();
    return text || '—';
  };
  const bytes = value => {
    const size = Number(value) || 0;
    return size >= 1024 ? (size / 1024).toFixed(1) + ' KiB' : size + ' 字节';
  };
  const stamp = date => [date.getFullYear(), String(date.getMonth() + 1).padStart(2, '0'), String(date.getDate()).padStart(2, '0')].join('-');

  window.QyDiagnostics = Object.freeze({
    mount(body, ui) {
      const {el, btn, status, say, title, actions, perform} = ui;
      const note = status();
      const state = {workspace: null, info: null};
      let turn = 0, loading = null;

      function heading() {
        title('高级与诊断', '查看版本和运行环境，打开配置与日志目录，导出诊断信息或重置本机偏好。');
      }

      function row(name, value) {
        const item = el('div', 'qs-diag-row');
        item.append(el('span', 'qs-diag-name', name), el('span', 'qs-diag-value', value));
        return item;
      }

      function box(label) {
        const section = el('section', 'qs-group qs-diag-group');
        section.setAttribute('aria-label', label);
        section.append(el('h4', 'qs-diag-title', label));
        return section;
      }

      function begin() {
        body.replaceChildren();
        heading();
        loading = el('p', 'qs-note', '正在读取诊断信息…');
        body.append(loading, note);
      }

      function showError(error) {
        const card = el('div', 'qs-diag-error');
        card.append(el('p', 'qs-note', (error && error.message) || '诊断信息读取失败。'));
        card.append(actions(btn('重试', () => { void load(); })));
        if (loading && loading.isConnected) loading.replaceWith(card);
        else body.append(card, note);
      }

      async function load() {
        const current = ++turn;
        try {
          const [workspace, info] = await Promise.all([call('workspace.info'), call('diagnostics.info')]);
          if (current !== turn || !body.isConnected || !note.isConnected) return false;
          state.workspace = workspace || {};
          state.info = info || {};
          draw();
          return true;
        } catch (error) {
          if (current === turn && body.isConnected && note.isConnected) showError(error);
          return false;
        }
      }

      function openFolder(target) {
        void perform(note, '正在打开目录…', async () => {
          await call('diagnostics.openFolder', {target});
        });
      }

      function report(now) {
        const workspace = state.workspace || {}, info = state.info || {};
        return [
          '七曜诊断信息',
          '生成时间：' + now.toLocaleString('zh-CN'),
          '',
          '版本与运行环境',
          '七曜版本：' + blank(info.version),
          '工作区格式：' + blank(workspace.schemaVersion),
          '运行环境：' + blank(info.runtime),
          '操作系统：' + blank(info.os),
          '操作系统 64 位：' + (info.os64 ? '是' : '否'),
          '进程 64 位：' + (info.process64 === true ? '是' : info.process64 === false ? '否' : '—'),
          'WebView2：' + blank(info.webView2),
          '界面语言：' + blank(info.culture),
          '时区：' + blank(info.timezone),
          '',
          '目录与文件',
          '应用目录：' + blank(info.appDir),
          '数据目录：' + blank(info.dataDir),
          '日志目录：' + blank(info.logsDir),
          '配置与设置文件：' + blank(info.configFile) + '（' + (info.configExists ? '存在' : '不存在') + '）',
          '工作区文件：' + (info.workspaceBytes ? '存在，' : '不存在，') + bytes(info.workspaceBytes),
          '日志文件：' + (info.logBytes ? '存在，' : '不存在，') + bytes(info.logBytes),
          '',
          '用户代理：' + navigator.userAgent
        ];
      }

      function exportReport() {
        void perform(note, '正在准备诊断信息…', async () => {
          const now = new Date();
          const name = '七曜诊断-' + stamp(now) + '.txt';
          const saved = await call('file.save', {name, text: report(now).join('\r\n'), kind: 'diagnostic'});
          say(note, saved ? '已保存 ' + (saved.name || name) + '。' : '已取消导出。');
        });
      }

      function resetPreferences() {
        void perform(note, '正在重置…', async () => {
          const confirmed = await call('native.confirm', {
            title: '重置本机偏好？',
            message: '会恢复字号、主题、通知、快捷键和个性化偏好。不会影响模型、密钥、记忆和对话。',
            action: '重置本机偏好', danger: true
          });
          if (!confirmed) {say(note, '已取消重置。'); return;}
          await window.QyApp.resetPreferences();
          if (!(await load())) throw Error('已恢复默认偏好，但诊断信息读取失败。');
          say(note, '已恢复默认偏好。');
        });
      }

      function draw() {
        if (!body.isConnected || !note.isConnected) return;
        const workspace = state.workspace || {}, info = state.info || {};
        body.replaceChildren();
        heading();

        const version = box('版本与运行环境');
        version.append(
          row('七曜版本', blank(info.version)),
          row('工作区格式', blank(workspace.schemaVersion)),
          row('操作系统', blank(info.os)),
          row('运行环境', blank(info.runtime)),
          row('进程架构', info.process64 === true ? '64 位' : info.process64 === false ? '32 位' : '—'),
          row('WebView2', blank(info.webView2)),
          row('界面语言', blank(info.culture)),
          row('时区', blank(info.timezone))
        );
        body.append(version);

        const folders = box('目录');
        folders.append(
          row('数据目录', blank(info.dataDir)),
          row('日志目录', blank(info.logsDir)),
          row('配置与设置文件', blank(info.configFile) + '（' + (info.configExists ? '存在' : '不存在') + '）'),
          row('应用目录', blank(info.appDir)),
          actions(btn('打开数据目录', () => openFolder('data')),
            btn('打开日志目录', () => openFolder('logs')),
            btn('打开应用目录', () => openFolder('app')))
        );
        body.append(folders);

        const exportBox = box('诊断导出');
        exportBox.append(el('p', 'qs-diag-copy', '导出的文本只含版本、运行环境、目录路径和文件大小，不含对话内容或密钥。'),
          actions(btn('导出诊断信息', exportReport)));
        body.append(exportBox);

        const reset = box('重置');
        const danger = btn('重置本机偏好', resetPreferences);
        danger.className = 'qs-diag-danger';
        reset.append(el('p', 'qs-diag-copy', '会恢复字号、主题、通知、快捷键和个性化偏好。不会影响模型、密钥、记忆和对话。'),
          actions(danger));
        body.append(reset);

        body.append(note);
      }

      begin();
      void load();
    }
  });
})();
