(() => {
  'use strict';
  const call = window.qy.call;

  function mount(body, ui) {
    const {el, btn, status, say, title, actions, perform, field} = ui;
    const note = status();
    const prefs = window.QyApp.preferences();

    title('启动与工作模式', '控制七曜启动时打开什么、默认进入哪种工作模式，以及开机和关闭行为。');

    function section(label) {
      const box = el('section', 'qs-group qs-startup-section');
      box.setAttribute('aria-label', label);
      box.append(el('h4', 'qs-startup-title', label));
      return box;
    }

    function setting(label, hint, control) {
      const row = el('div', 'qs-startup-row');
      row.append(field(label, control), el('p', 'qs-startup-hint', hint));
      return row;
    }

    function choose(label, options, value) {
      const select = el('select', 'qs-input');
      select.setAttribute('aria-label', label);
      for (const [key, text] of options) {
        const option = el('option', '', text);
        option.value = key;
        select.append(option);
      }
      select.value = value;
      return select;
    }

    const start = section('启动');
    let autostartEnabled = false;
    const autostart = choose('开机自启', [['off', '关闭'], ['on', '开启']], 'off');
    autostart.disabled = true;
    autostart.onchange = () => {
      const next = autostart.value === 'on';
      void perform(note, '正在更新开机自启…', async () => {
        try {
          const info = await call('native.autostart.set', {enabled: next});
          autostartEnabled = !!(info && info.enabled === true);
          autostart.value = autostartEnabled ? 'on' : 'off';
          say(note, autostartEnabled ? '已开启开机自启。' : '已关闭开机自启。');
        } catch (error) {
          autostart.value = autostartEnabled ? 'on' : 'off';
          throw error;
        }
      });
    };
    void (async () => {
      try {
        const info = await call('native.autostart.get');
        autostartEnabled = !!(info && info.enabled === true);
        autostart.value = autostartEnabled ? 'on' : 'off';
      } catch (error) {
        say(note, (error && error.message) || '无法读取开机自启，请检查系统权限。', true);
      } finally {
        autostart.disabled = false;
      }
    })();

    const startPage = choose('启动页', [['last', '上次对话'], ['new', '新建对话'], ['library', '资料库']], prefs.startPage);
    const workbench = choose('默认工作模式', [['general', '通用对话'], ['coding', '编程']], prefs.defaultWorkbench);
    start.append(
      setting('开机自启', '登录 Windows 后自动打开七曜，仅写入当前账户。', autostart),
      setting('启动页', '每次打开七曜时先显示的内容。', startPage),
      setting('默认工作模式', '每次启动的初始模式，本次会话中仍可随时切换。', workbench)
    );

    const closeToTray = choose('关闭窗口', [['off', '退出七曜'], ['on', '留在托盘']], prefs.closeToTray);
    const closeBehavior = section('关闭');
    closeBehavior.append(setting('关闭窗口', '点关闭按钮时退出七曜，或留在托盘以便稍后继续。', closeToTray));

    const model = section('默认模型');
    const choice = window.QyApp.defaultModelChoice();
    const modelValue = !choice ? '未设置' :
      choice.source === 'official' ? '官方模型 · ' + choice.id : choice.providerId + ' / ' + choice.id;
    const modelRow = el('div', 'qs-startup-row qs-startup-model');
    const modelCopy = el('div', 'qs-startup-model-copy');
    modelCopy.append(el('strong', '', '当前默认模型'), el('span', 'qs-startup-model-value', modelValue));
    modelRow.append(modelCopy, btn('在模型设置中管理', () => {
      const dialog = document.getElementById('qy-settings');
      if (!dialog || !dialog.open) { window.QySettings.open('model'); return; }
      dialog.addEventListener('close', () => window.QySettings.open('model'), {once: true});
      dialog.close();
    }));
    model.append(modelRow);

    const form = el('form', 'qs-form qs-startup-form');
    const saveBtn = btn('保存启动设置', null, true);
    saveBtn.type = 'submit';
    form.onsubmit = event => {
      event.preventDefault();
      void perform(note, '正在保存启动设置…', async () => {
        await window.QyApp.savePreferences({
          startPage: startPage.value,
          defaultWorkbench: workbench.value,
          closeToTray: closeToTray.value
        });
        say(note, '启动设置已保存。');
      });
    };
    form.append(start, closeBehavior, model, actions(saveBtn), note);
    body.append(form);
  }

  window.QyStartup = Object.freeze({mount});
})();
