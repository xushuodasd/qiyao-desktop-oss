(() => {
  'use strict';
  const expanded = new WeakSet();
  const pathKey = path => path.replace(/\//g, '\\').toLowerCase();
  const node = (tag, cls, text) => {
    const element = document.createElement(tag);
    if (cls) element.className = cls;
    if (text !== undefined) element.textContent = text;
    return element;
  };
  function button(cls, label, text) {
    const control = node('button', cls, text);
    control.type = 'button';
    if (label) control.setAttribute('aria-label', label);
    return control;
  }
  function newestFiles(receipts) {
    const files = new Map();
    for (const file of Array.isArray(receipts) ? receipts : []) {
      if (typeof file?.path !== 'string' || !file.path) continue;
      if (typeof file.previousPath === 'string') files.delete(pathKey(file.previousPath));
      const key = pathKey(file.path);
      files.delete(key);
      const name = typeof file.name === 'string' && file.name ? file.name : file.path.split(/[\\/]/).at(-1);
      files.set(key, {...file, name});
    }
    return [...files.values()].reverse();
  }
  function relativePath(path, root) {
    const parent = (root || '').replace(/\//g, '\\').replace(/\\+$/, '') + '\\';
    if (root && pathKey(path).startsWith(parent.toLowerCase())) return path.slice(parent.length);
    return /^(?:[a-z]:|[\\/])/i.test(path) ? '' : path;
  }
  function glyph(name) {
    if (/\.html?$/i.test(name)) return 'globe';
    if (/\.(png|jpe?g|webp|gif|bmp|ico)$/i.test(name)) return 'image';
    if (/\.(bat|cmd|ps1|py|js|ts|css|json)$/i.test(name)) return 'terminal';
    return 'file';
  }
  function render(message, {icon, selected, open, scope, copy}) {
    const files = newestFiles(message.localFiles);
    if (!files.length) return null;
    const group = node('section', 'qy-files');
    group.id = 'qy-files-' + message.id;
    const title = node('h2', 'qy-files-title', '本轮文件');
    title.id = group.id + '-title';
    title.append(node('span', 'qy-files-count', '（' + files.length + '）'));
    group.setAttribute('aria-labelledby', title.id);
    const visible = node('ul', 'qy-files-list');
    const status = node('p', 'qy-files-status');
    status.setAttribute('role', 'status');
    if (files.length > 2) {
      const extra = node('details', 'qy-files-extra');
      const summary = node('summary', 'qy-files-disclose');
      const label = node('span');
      const list = node('ul', 'qy-files-list');
      const labelDisclosure = () => {
        label.textContent = (extra.open ? '收起 ' : '另外 ') + (files.length - 2) + ' 个文件';
      };
      summary.append(icon('next'), label);
      extra.open = expanded.has(message);
      labelDisclosure();
      extra.addEventListener('toggle', () => {
        if (extra.open) expanded.add(message); else expanded.delete(message);
        labelDisclosure();
      });
      extra.append(summary, list);
      files.slice(2).forEach(file => list.append(row(file)));
      group.append(title, visible, extra, status);
    } else group.append(title, visible, status);
    files.slice(0, 2).forEach(file => visible.append(row(file)));
    return group;

    function row(file) {
      const key = pathKey(file.path);
      const entry = node('li', 'qy-files-row');
      const main = button('qy-files-open', '打开 ' + file.name);
      main.dataset.fileKey = key;
      main.title = file.path;
      if (selected === key) main.setAttribute('aria-current', 'true');
      const mark = icon(glyph(file.name));
      const label = node('span', 'qy-files-label', file.name);
      if (files.some(other => other !== file && other.name.toLowerCase() === file.name.toLowerCase())) {
        const parent = file.path.replace(/[\\/][^\\/]*$/, '');
        label.append(node('small', 'qy-files-location', parent));
      }
      main.append(mark, label, icon('next'));
      main.onclick = async () => {
        main.disabled = true;
        main.setAttribute('aria-busy', 'true');
        status.textContent = '正在打开 ' + file.name;
        const focused = document.activeElement === main || document.activeElement === document.body;
        try {
          if (await open(file) && focused && document.activeElement === document.body) {
            const replacement = document.getElementById(group.id)?.querySelector('[data-file-key="' + CSS.escape(key) + '"]');
            replacement?.focus({preventScroll:true});
          }
          status.textContent = '';
        } catch (error) {
          status.textContent = error?.message || '预览暂时无法打开。';
        } finally {
          main.disabled = false;
          main.removeAttribute('aria-busy');
        }
      };
      const more = button('qy-files-more', file.name + ' 的更多操作', '⋯');
      more.title = '更多操作';
      const menu = node('div', 'qy-files-menu');
      menu.setAttribute('popover', 'auto');
      menu.setAttribute('role', 'group');
      menu.setAttribute('aria-label', file.name + ' 的文件操作');
      more.popoverTargetElement = menu;
      const absolute = button('qy-files-command', null, '复制绝对路径');
      const relative = button('qy-files-command', null, '复制相对路径');
      relative.hidden = true;
      absolute.onclick = () => copyFromMenu(file.path);
      menu.append(absolute, relative);
      menu.addEventListener('toggle', async () => {
        if (!menu.matches(':popover-open')) return;
        const rect = more.getBoundingClientRect();
        const width = menu.offsetWidth;
        menu.style.left = Math.max(8, Math.min(rect.right - width, innerWidth - width - 8)) + 'px';
        // Leave space for both commands before the permission root arrives.
        menu.style.top = (innerHeight - rect.bottom >= 88 ? rect.bottom + 4 : Math.max(8, rect.top - 86)) + 'px';
        absolute.focus({preventScroll:true});
        const access = await scope().catch(() => null);
        if (!menu.matches(':popover-open')) return;
        const path = relativePath(file.path, access?.root);
        relative.hidden = !path || path === file.path;
        relative.onclick = () => copyFromMenu(path);
      });
      async function copyFromMenu(path) {
        menu.hidePopover();more.focus({preventScroll:true});
        try { await copy(path); status.textContent = '路径已复制。'; }
        catch { status.textContent = path; }
      }
      entry.append(main, more, menu);
      return entry;
    }
  }
  window.QyChatFiles = Object.freeze({render, pathKey});
})();
