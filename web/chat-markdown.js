(() => {
  'use strict';

  const markdown = window.markdownit({html:false, linkify:true, breaks:true, maxNesting:16});
  // Chat content may name images, but only uploaded attachments and approved previews display them.
  markdown.renderer.rules.image = (tokens, index) => markdown.utils.escapeHtml(tokens[index].content);
  markdown.renderer.rules.softbreak = () => '<br>';

  function linkDestination(raw) {
    if (typeof raw !== 'string' || raw.length > 4096 || !/^(?:https?:\/\/|file:\/\/\/)/i.test(raw)) return null;
    try {
      const url = new URL(raw);
      if (url.protocol === 'http:' || url.protocol === 'https:') {
        return url.hostname && !url.username && !url.password ? {kind:'web', url:url.href} : null;
      }
      if (url.protocol !== 'file:' || url.hostname || url.search || url.hash || /%2f|%5c/i.test(url.pathname)) return null;
      const pathname = decodeURIComponent(url.pathname);
      if (!/^\/[a-z]:\/[^/]/i.test(pathname) || /[\u0000-\u001f\u007f<>:"|?*\\]/.test(pathname.slice(4))) return null;
      return {kind:'file', path:pathname.slice(1).replaceAll('/', '\\')};
    } catch {
      return null;
    }
  }

  markdown.validateLink = value => !!linkDestination(value);

  function fill(container, text, activate) {
    if (!text || text.length > 128000) {
      container.classList.remove('qy-msg-markdown');
      container.textContent = text;
      return;
    }
    container.classList.add('qy-msg-markdown');

    // markdown-it escapes raw HTML with html:false. The template remains inert until
    // every link is replaced by an action that opens a checked destination inside Qiyao.
    const template = document.createElement('template');
    template.innerHTML = markdown.render(text);
    const fragment = template.content;
    for (const [index, anchor] of [...fragment.querySelectorAll('a')].entries()) {
      const destination = linkDestination(anchor.getAttribute('href'));
      if (!destination || !activate) {
        anchor.replaceWith(...anchor.childNodes);
        continue;
      }
      const link = document.createElement('button');
      link.type = 'button';
      link.className = 'qy-message-link';
      link.dataset.linkIndex = index;
      link.setAttribute('role', 'link');
      if (destination.kind === 'file') {
        link.title = '在右侧打开本机文件';
        const filename = destination.path.split('\\').at(-1);
        if (/^(?:file:\/\/\/|[a-z]:[\\/])/i.test(anchor.textContent.trim())) {
          anchor.textContent = filename;
        }
      } else {
        link.title = destination.url;
      }
      link.append(...anchor.childNodes);
      link.addEventListener('click', () => activate(destination, link));
      anchor.replaceWith(link);
    }
    for (const table of fragment.querySelectorAll('table')) {
      const scroll = document.createElement('div');
      scroll.className = 'qy-message-table';
      table.before(scroll);
      scroll.append(table);
    }
    container.replaceChildren(fragment);
  }

  window.QyChatMarkdown = Object.freeze({fill});
})();
