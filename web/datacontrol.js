(() => {
  'use strict';
  const call = window.qy.call;

  function stamp(date) {
    return [date.getFullYear(), String(date.getMonth() + 1).padStart(2, '0'), String(date.getDate()).padStart(2, '0')].join('-');
  }

  function mount(body, ui) {
    const {el, btn, input, status, say, title, actions, perform, field} = ui;
    const note = status();

    function heading() {
      title('数据控制', '这里决定哪些数据留在本机、哪些会发送给模型服务。');
    }

    function section(label) {
      const box = el('section', 'qs-group qs-data-section');
      box.append(el('h4', 'qs-data-title', label));
      return box;
    }

    function purpose() {
      const box = section('数据用途');
      const list = el('ul', 'qs-data-purpose');
      for (const line of [
        '对话、资料库和工作区默认保存在本机；只有你发送的当前请求、相关历史和记忆会发给所选模型服务。',
        '登录后，官方模型、点数、账单和组织套件由 Digital Employee OS 处理；七曜不在后台上传对话。',
        '本页只控制本机数据，不改变组织侧记录和账单。'
      ]) list.append(el('li', '', line));
      box.append(list);
      return box;
    }

    function statistics() {
      const box = section('使用统计');
      const row = el('label', 'qs-pref'), copy = el('span');
      copy.append(el('strong', '', '使用统计'), el('small', '', '当前版本尚未接入统计服务，不会发送数据。'));
      const select = el('select', 'qs-input');
      select.setAttribute('aria-label', '使用统计');
      for (const [value, label] of [['off', '不发送'], ['on', '允许匿名统计']]) {
        const option = el('option', '', label);
        option.value = value;
        select.append(option);
      }
      select.value = window.QyApp.preferences().usageStats;
      select.onchange = () => {
        const value = select.value;
        void perform(note, '正在保存使用统计设置…', async () => {
          try {
            await window.QyApp.savePreferences({usageStats: value});
            say(note, value === 'on' ? '已记录允许匿名统计，当前版本仍不会发送数据。' : '已设为不发送统计。');
          } catch (error) {
            select.value = window.QyApp.preferences().usageStats;
            throw error;
          }
        });
      };
      row.append(copy, select);
      box.append(row, el('p', 'qs-note', '当前版本尚未接入统计服务，不会发送数据；开启仅记录你的选择，后续接入时只发送版本、功能和错误类型，不发送对话内容。'));
      return box;
    }

    function exportAll() {
      void perform(note, '正在准备导出…', async () => {
        await window.QyApp?.flush?.();
        try {await window.QyStudio?.flush();} catch {}
        await window.qy.flush();
        const text = await call('workspace.export');
        const saved = await call('file.save', {name: '七曜数据-' + stamp(new Date()) + '.json', text, kind: 'backup'});
        say(note, saved ? '已保存全部数据导出。' : '已取消导出。');
      });
    }

    function exportSection() {
      const box = section('导出全部数据');
      box.append(
        el('p', 'qs-note', '导出对话、资料库目录、工作室和设置，不含模型密钥、账号凭据、日志和资料库原始文件。'),
        actions(btn('导出全部数据', exportAll, true)));
      return box;
    }

    function confirmDelete() {
      const modal = el('dialog', 'qs-model-modal qs-data-modal');
      modal.id = 'qy-data-delete';
      const form = el('form', 'qs-model-form');
      const titleId = 'qy-data-delete-title';
      const headingNode = el('h3', '', '删除全部本机数据？');
      headingNode.id = titleId;
      modal.setAttribute('aria-labelledby', titleId);
      const close = btn('×', () => modal.close());
      close.className = 'qs-x';
      close.setAttribute('aria-label', '关闭');
      const header = el('header', 'qs-model-modal-head');
      header.append(headingNode, close);
      const confirm = input('', '输入「删除」');
      confirm.maxLength = 8;
      confirm.autocomplete = 'off';
      const modalNote = status();
      const content = el('div', 'qs-model-modal-content');
      content.append(
        el('p', 'qs-note', '此操作不可恢复。将删除对话、资料库目录记录、工作室数据、设置、定时运行记录和用量记录。保留资料库原始文件、模型与密钥、账号登录和日志。输入「删除」才能继续。'),
        field('确认文字', confirm),
        modalNote);
      const footer = el('div', 'qs-model-actions qs-model-modal-foot');
      const danger = btn('永久删除', null, true);
      danger.className = 'qs-data-danger';
      footer.append(btn('取消', () => modal.close()), danger);
      form.append(header, content, footer);
      modal.append(form);
      modal.addEventListener('close', () => modal.remove());
      form.onsubmit = event => {
        event.preventDefault();
        if (confirm.value.trim() !== '删除') {
          say(modalNote, '请输入「删除」后再继续。', true);
          confirm.focus();
          return;
        }
        void perform(modalNote, '正在删除本机数据…', async () => {
          await window.QyApp.resetAllData();
        });
      };
      body.append(modal);
      modal.showModal();
      confirm.focus();
    }

    function deleteSection() {
      const box = section('删除全部本机数据');
      box.classList.add('qs-data-danger-zone');
      const danger = btn('删除全部本机数据', confirmDelete);
      danger.className = 'qs-data-danger';
      box.append(
        el('p', 'qs-data-warning', '会删除对话、资料库目录记录、工作室数据、设置、定时运行记录和用量记录。保留资料库原始文件、模型与密钥、账号登录和日志。'),
        actions(danger));
      return box;
    }

    body.replaceChildren();
    heading();
    body.append(purpose(), statistics(), exportSection(), deleteSection(), note);
  }

  window.QyDataControl = Object.freeze({mount});
})();
