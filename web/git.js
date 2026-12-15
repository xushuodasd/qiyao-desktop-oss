(() => {
  'use strict';
  const call = window.qy.call;

  function mount(body, ui) {
    const {el, btn, input, field, status, say, title, actions, perform} = ui;
    const note = status();
    let turn = 0;
    let loaded = false;

    function heading() {
      title('Git 与工作树', '这些默认值用于之后的编程任务；项目自己的 Git 配置优先。');
    }

    function card(label) {
      const box = el('section', 'qs-group qs-git-section');
      box.setAttribute('aria-label', label);
      box.append(el('h4', 'qs-git-title', label));
      return box;
    }

    function line(label, control, hint) {
      const row = el('div', 'qs-git-line');
      row.append(field(label, control), el('p', 'qs-git-hint', hint));
      return row;
    }

    function showError(error) {
      loaded = false;
      body.replaceChildren();
      heading();
      const box = card('无法读取 Git 设置');
      box.append(el('p', 'qs-note', (error && error.message) || 'Git 设置读取失败。'));
      box.append(actions(btn('重试', () => void load(), true)));
      body.append(box, note);
      say(note, '读取失败，可重试。', true);
    }

    async function load() {
      const current = ++turn;
      if (!loaded) {
        body.replaceChildren();
        heading();
        body.append(el('p', 'qs-note', '正在读取 Git 设置…'), note);
      }
      try {
        const [defaults, trees] = await Promise.all([call('git.defaults.get'), call('git.worktrees.info')]);
        if (current !== turn || !body.isConnected) return;
        loaded = true;
        draw(defaults || {}, trees || {});
      } catch (error) {
        if (current !== turn || !body.isConnected) return;
        showError(error);
      }
    }

    function save(values) {
      return perform(note, '正在保存 Git 设置…', async () => {
        await call('git.defaults.set', values);
        say(note, 'Git 设置已保存。');
      });
    }

    function clean(paths) {
      void (async () => {
        const confirmed = await call('native.confirm', {
          title: '清理孤立工作树？', action: '清理工作树', danger: true,
          message: '将删除 ' + paths.length + ' 个未登记的任务工作树目录，其中的文件会一并删除，无法恢复。'
        });
        if (!confirmed) { say(note, '已取消清理。'); return; }
        await perform(note, '正在清理孤立工作树…', async () => {
          const result = await call('git.worktrees.clean', {paths});
          const deleted = Number(result && result.deleted) || 0;
          const failed = Number(result && result.failed) || 0;
          say(note, '已删除 ' + deleted + ' 个，失败 ' + failed + ' 个。');
          await load();
        });
      })();
    }

    function settings(defaults) {
      const box = card('默认值');
      const form = el('form', 'qs-form qs-git-form');
      const branch = input(defaults.branch || 'main', 'main');
      branch.maxLength = 80;
      branch.setAttribute('aria-label', '默认分支');
      const authorName = input(defaults.authorName || '', '例如：你的名字');
      authorName.maxLength = 100;
      authorName.setAttribute('aria-label', '提交作者名称');
      const authorEmail = input(defaults.authorEmail || '', '例如：you@example.com');
      authorEmail.maxLength = 200;
      authorEmail.setAttribute('aria-label', '提交作者邮箱');
      const checkCommand = el('textarea', 'qs-input qs-git-command');
      checkCommand.value = defaults.checkCommand || '';
      checkCommand.maxLength = 2000;
      checkCommand.placeholder = '例如：python tests/checks.py';
      checkCommand.setAttribute('aria-label', '默认检查命令');
      const worktreeRoot = input(defaults.worktreeRoot || '', defaults.defaultWorktreeRoot || '七曜本机数据目录中的 worktrees');
      worktreeRoot.maxLength = 400;
      worktreeRoot.setAttribute('aria-label', '工作树存放目录');
      const saveBtn = btn('保存 Git 设置', null, true);
      saveBtn.type = 'submit';
      form.onsubmit = event => {
        event.preventDefault();
        void save({
          branch: branch.value.trim(),
          authorName: authorName.value.trim(),
          authorEmail: authorEmail.value.trim(),
          checkCommand: checkCommand.value,
          worktreeRoot: worktreeRoot.value.trim()
        });
      };
      form.append(
        line('默认分支', branch, '项目主检出需在该分支，任务工作树从它创建。'),
        line('提交作者名称', authorName, '仅在项目没有配置 Git 身份时使用。'),
        line('提交作者邮箱', authorEmail, '仅在项目没有配置 Git 身份时使用。'),
        line('默认检查命令', checkCommand, '对话没有推荐检查命令时作为合入检查，最多 2000 字。'),
        line('工作树存放目录', worktreeRoot, '留空使用七曜本机数据目录。自定义时填写已存在的绝对路径。'),
        actions(saveBtn));
      box.append(form);
      return box;
    }

    function worktrees(trees) {
      const box = card('孤立工作树');
      const total = Number(trees.count) || 0;
      const paths = Array.isArray(trees.paths) ? trees.paths.map(String) : [];
      box.append(el('p', 'qs-git-summary', total ? '发现 ' + total + ' 个未登记的任务工作树' : '没有发现孤立工作树'));
      if (paths.length) {
        const list = el('ul', 'qs-git-paths');
        for (const path of paths) list.append(el('li', 'qs-git-path', path));
        box.append(list);
        if (total > paths.length) box.append(el('p', 'qs-git-hint', '仅显示前 200 个'));
      }
      if (total && paths.length) {
        const cleanBtn = btn('清理孤立工作树', () => void clean(paths));
        cleanBtn.className = 'qs-git-danger';
        box.append(actions(cleanBtn));
      }
      box.append(el('p', 'qs-git-hint', '可清理项目组里未登记的空目录。'));
      return box;
    }

    function draw(defaults, trees) {
      body.replaceChildren();
      heading();
      body.append(settings(defaults), worktrees(trees), note);
    }

    void load();
  }

  window.QyGitSettings = Object.freeze({mount});
})();
