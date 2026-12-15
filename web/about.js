(() => {
  'use strict';
  const call = window.qy.call;
  const sourceUrl = 'https://github.com/xushuodasd/qiyao-desktop-oss';
  const releasesUrl = sourceUrl + '/releases';

  function parts(value) {
    return String(value || '').trim().replace(/^v/i, '').split(/[.+-]/).map(part => {
      const match = String(part).match(/\d+/);
      return match ? Number(match[0]) : 0;
    });
  }

  function newer(remote, current) {
    const left = parts(remote), right = parts(current), length = Math.max(left.length, right.length);
    for (let index = 0; index < length; index += 1) {
      const a = left[index] || 0, b = right[index] || 0;
      if (a !== b) return a > b;
    }
    return false;
  }

  window.QyAbout = Object.freeze({
    mount(body, ui) {
      const {el, btn, status, say, title, actions, perform, input, field} = ui;
      const note = status();
      const state = {version: '', channel: window.QyApp.preferences().updateChannel, result: null};

      function openUrl(target, message) {
        if (!target) {say(note, '更新清单未提供可打开的地址。', true); return;}
        void perform(note, '正在打开…', async () => {
          await call('web.openResult', {url: target});
          say(note, message || '已在浏览器打开。');
        });
      }

      title('关于与更新', '查看版本信息、选择更新通道，并在安装包附带更新清单时检查新版本。');

      const brand = el('section', 'qs-group qs-about-brand');
      const mark = el('span', 'qs-about-mark');
      mark.append(window.QyApp.icon('info'));
      const brandCopy = el('div', 'qs-about-brand-copy');
      const versionLine = el('span', 'qs-about-version', '版本 读取中…');
      brandCopy.append(el('strong', 'qs-about-name', '七曜'), versionLine, el('span', 'qs-about-platform', 'Windows 桌面版'));
      brand.append(mark, brandCopy);
      body.append(brand);

      const intro = el('section', 'qs-group qs-about-intro');
      intro.append(
        el('p', 'qs-about-copy', '数据默认保存在本机；登录后可使用官方模型与组织套件。'),
        el('p', 'qs-about-copy', '七曜桌面版的自有代码采用 AGPL-3.0-only 许可证。WebView2、Node.js、Playwright、Mozilla Readability 和 PDF.js 等第三方组件保留各自的许可。')
      );
      body.append(intro);

      const select = el('select', 'qs-input');
      select.setAttribute('aria-label', '更新通道');
      for (const [value, label] of [['stable', '稳定版'], ['beta', '内测版']]) {
        const option = el('option', '', label);
        option.value = value;
        select.append(option);
      }
      select.value = state.channel;
      select.onchange = async () => {
        const value = select.value;
        select.disabled = true;
        try {
          await window.QyApp.savePreferences({updateChannel: value});
          state.channel = value;
          state.result = null;
          drawResult();
          say(note, '更新通道已保存。');
        } catch (error) {
          select.value = state.channel;
          say(note, error.message || '更新通道保存失败。', true);
        } finally {
          select.disabled = false;
        }
      };

      const resultHost = el('div', 'qs-about-result');
      const update = el('section', 'qs-group qs-about-update');
      update.append(field('更新通道', select), actions(btn('检查更新', () => void check(), true)), resultHost);
      body.append(update);

      const footer = el('div', 'qs-about-footer');
      footer.append(actions(btn('发布说明', () => openUrl(releasesUrl)), btn('查看源码', () => openUrl(sourceUrl))), note);
      body.append(footer);

      function releasesButton() {
        const button = btn('发布说明', () => openUrl((state.result && state.result.releasesUrl) || releasesUrl));
        return button;
      }

      function drawResult() {
        resultHost.replaceChildren();
        const data = state.result;
        if (!data) return;
        if (data.configured === false) {
          resultHost.append(
            el('p', 'qs-about-message', '当前安装包未附带更新清单。'),
            el('p', 'qs-about-hint', '未配置更新清单，可在应用目录放置 update.json 后重试。'),
            actions(releasesButton())
          );
          return;
        }
        const remote = data.version || '', current = data.current || state.version;
        if (!remote || !newer(remote, current)) {
          resultHost.append(el('p', 'qs-about-message', '当前已是最新版本。'));
          return;
        }
        resultHost.append(el('strong', 'qs-about-result-title', '发现新版本 ' + remote));
        if (data.publishedAt) resultHost.append(el('span', 'qs-about-date', data.publishedAt));
        if (data.notes) resultHost.append(el('p', 'qs-about-notes', data.notes));
        const download = btn('下载新版本', () => openUrl(data.url));
        if (!data.url) download.disabled = true;
        resultHost.append(actions(download, releasesButton()));
      }

      async function check() {
        state.result = null;
        drawResult();
        await perform(note, '正在检查更新…', async () => {
          const result = await call('update.check', {channel: state.channel});
          if (!body.isConnected) return;
          state.result = result || {configured: false};
          drawResult();
          say(note, state.result.configured === false ? '当前安装包未附带更新清单。' : '已检查更新。');
        });
      }

      void (async () => {
        try {
          const info = await call('workspace.info');
          if (!body.isConnected) return;
          state.version = info && info.version ? String(info.version) : '';
          versionLine.textContent = '版本 ' + (state.version || '未知');
        } catch (error) {
          if (body.isConnected) versionLine.textContent = '版本 读取失败';
        }
      })();
    }
  });
})();
