(() => {
  'use strict';
  const call = window.qy.call;

  function hostOf(url) {
    try {return new URL(url).host || url} catch {return url}
  }

  window.QyCredentials = Object.freeze({
    mount(body, ui, openPage) {
      const {el, btn, input, field, status, say, title, actions, perform} = ui;
      const note = status();
      const state = {config: {}, oauth: [], oauthError: false};
      let turn = 0;

      async function read() {
        const current = ++turn;
        const [config, list] = await Promise.all([
          call('config.get'),
          call('mcp.oauth.list').then(value => Array.isArray(value) ? value : []).catch(() => null)
        ]);
        if (current !== turn || !body.isConnected) return false;
        state.config = config || {};
        state.oauth = list || [];
        state.oauthError = list === null;
        return true;
      }

      function textBlock(name, lines, statusText, statusState) {
        const box = el('div', 'qs-cred-copy'), head = el('strong', 'qs-cred-name');
        head.append(document.createTextNode(name));
        if (statusText) {
          const tag = el('span', 'qs-cred-status', statusText);
          tag.dataset.state = statusState;
          head.append(tag);
        }
        box.append(head);
        for (const line of lines || []) if (line) box.append(el('small', 'qs-cred-detail', line));
        return box;
      }

      function row(copy, controls) {
        const item = el('div', 'qs-cred-row');
        item.append(copy);
        if (controls && controls.length) item.append(actions(...controls));
        return item;
      }

      function section(label) {
        const box = el('section', 'qs-group qs-cred-group');
        box.setAttribute('aria-label', label);
        return box;
      }

      function heading(label, extra) {
        const head = el('div', 'qs-cred-head');
        head.append(el('strong', 'qs-cred-title', label));
        if (extra) head.append(extra);
        return head;
      }

      function openSecret(spec) {
        const modal = el('dialog', 'qs-model-modal');
        modal.id = 'qy-credentials-secret';
        const form = el('form', 'qs-model-form');
        const titleId = 'qy-credentials-secret-title';
        const headingNode = el('h3', '', spec.title);
        headingNode.id = titleId;
        modal.setAttribute('aria-labelledby', titleId);
        const close = btn('×', () => modal.close());
        close.className = 'qs-x';
        close.setAttribute('aria-label', '关闭密钥设置');
        const header = el('header', 'qs-model-modal-head');
        header.append(headingNode, close);
        const secret = input('', '不会显示已保存的密钥', 'password');
        secret.maxLength = 8192;
        secret.autocomplete = 'new-password';
        secret.required = true;
        const modalNote = status();
        const content = el('div', 'qs-model-modal-content');
        content.append(field('新密钥', secret), modalNote);
        const footer = el('div', 'qs-model-actions');
        footer.classList.add('qs-model-modal-foot');
        const save = btn('保存', null, true);
        save.type = 'submit';
        footer.append(btn('取消', () => modal.close()), save);
        form.append(header, content, footer);
        modal.append(form);
        modal.addEventListener('close', () => modal.remove());
        form.onsubmit = event => {
          event.preventDefault();
          const value = secret.value;
          if (!value) {say(modalNote, '请输入新密钥。', true); secret.focus(); return;}
          void perform(modalNote, '正在保存…', async () => {
            await call('config.set', spec.patch(value));
            secret.value = '';
            await window.QyApp?.refreshSettings?.();
            modal.close();
            if (await read()) {draw(); say(note, '已更新。');}
          });
        };
        body.append(modal);
        modal.showModal();
        secret.focus();
      }

      function providerSection() {
        const providers = Array.isArray(state.config.modelProviders) ? state.config.modelProviders : [];
        const box = section('模型提供商');
        box.append(heading('模型提供商', btn('前往模型设置', () => openPage('model'))));
        if (!providers.length) {box.append(el('p', 'qs-cred-empty', '尚未添加模型提供商。')); return box;}
        for (const provider of providers) {
          const saved = !!provider.hasKey, controls = [];
          if (saved) {
            const rotate = btn('轮换密钥', () => openSecret({
              title: '轮换 ' + provider.name + ' 的密钥',
              patch: value => ({provider: {action: 'save', id: provider.id, name: provider.name, baseUrl: provider.baseUrl,
                preset: provider.preset || 'custom', models: provider.models, key: value}})
            }));
            rotate.setAttribute('aria-label', '轮换 ' + provider.name + ' 的密钥');
            const remove = btn('删除密钥', () => removeProviderSecret(provider));
            remove.className = 'qs-provider-delete';
            remove.setAttribute('aria-label', '删除 ' + provider.name + ' 的密钥');
            controls.push(rotate, remove);
          } else {
            const add = btn('添加密钥', () => openSecret({
              title: '为 ' + provider.name + ' 添加密钥',
              patch: value => ({provider: {action: 'save', id: provider.id, name: provider.name, baseUrl: provider.baseUrl,
                preset: provider.preset || 'custom', models: provider.models, key: value}})
            }));
            add.setAttribute('aria-label', '为 ' + provider.name + ' 添加密钥');
            controls.push(add);
          }
          box.append(row(textBlock(provider.name, [provider.baseUrl], saved ? '已保存' : '未保存', saved ? 'saved' : 'empty'), controls));
        }
        return box;
      }

      function gatewaySection() {
        const gateway = state.config.gateway || {};
        const baseUrl = String(gateway.baseUrl || ''), saved = !!gateway.hasSecret;
        const box = section('应用网关');
        box.append(heading('应用网关'));
        let statusText = '未配置', statusState = 'unset';
        const controls = [];
        if (!baseUrl) {
          controls.push(btn('前往应用网关', () => openPage('gateway')));
        } else {
          statusText = saved ? '已保存' : '未保存';
          statusState = saved ? 'saved' : 'empty';
          if (saved) {
            const rotate = btn('轮换运行时令牌', () => openSecret({
              title: '轮换应用网关运行时令牌',
              patch: value => ({gateway: {baseUrl, secret: value}})
            }));
            rotate.setAttribute('aria-label', '轮换应用网关运行时令牌');
            const remove = btn('删除运行时令牌', () => removeGatewaySecret());
            remove.className = 'qs-provider-delete';
            remove.setAttribute('aria-label', '删除应用网关运行时令牌');
            controls.push(rotate, remove);
          } else {
            const add = btn('添加运行时令牌', () => openSecret({
              title: '添加应用网关运行时令牌',
              patch: value => ({gateway: {baseUrl, secret: value}})
            }));
            add.setAttribute('aria-label', '添加应用网关运行时令牌');
            controls.push(add);
          }
        }
        box.append(row(textBlock('应用网关', baseUrl ? [baseUrl] : [], statusText, statusState), controls));
        return box;
      }

      function feishuSection() {
        const feishu = state.config.feishu || {};
        const appId = String(feishu.appId || ''), saved = !!feishu.hasSecret;
        const region = feishu.region === 'lark' ? 'Lark（国际）' : '飞书（中国）';
        const box = section('飞书');
        box.append(heading('飞书'));
        let statusText = '未配置', statusState = 'unset';
        const controls = [];
        if (!appId) {
          controls.push(btn('前往飞书文档', () => openPage('feishu')));
        } else {
          statusText = saved ? '已保存' : '未保存';
          statusState = saved ? 'saved' : 'empty';
          if (saved) {
            const rotate = btn('轮换飞书密钥', () => openSecret({
              title: '轮换飞书应用密钥',
              patch: value => ({feishu: {appId, region: feishu.region || 'feishu', secret: value}})
            }));
            rotate.setAttribute('aria-label', '轮换飞书应用密钥');
            const remove = btn('删除飞书密钥', () => removeFeishuSecret());
            remove.className = 'qs-provider-delete';
            remove.setAttribute('aria-label', '删除飞书应用密钥');
            controls.push(rotate, remove);
          } else {
            const add = btn('添加飞书密钥', () => openSecret({
              title: '添加飞书应用密钥',
              patch: value => ({feishu: {appId, region: feishu.region || 'feishu', secret: value}})
            }));
            add.setAttribute('aria-label', '添加飞书应用密钥');
            controls.push(add);
          }
        }
        box.append(row(textBlock('飞书', appId ? [appId, region] : [], statusText, statusState), controls));
        return box;
      }

      function oauthSection() {
        const box = section('MCP 授权');
        box.append(heading('MCP 授权'));
        if (state.oauthError) {
          box.append(el('p', 'qs-cred-hint', 'MCP 授权列表读取失败，请稍后刷新。'));
          return box;
        }
        if (!state.oauth.length) {box.append(el('p', 'qs-cred-empty', '暂无已授权的 MCP 连接。')); return box;}
        for (const entry of state.oauth) {
          const url = String(entry.url || '');
          const lines = [];
          if (entry.issuer) lines.push('授权服务 ' + entry.issuer);
          if (entry.scope) lines.push('权限范围 ' + entry.scope);
          const connected = !!entry.connected;
          const unbind = btn('解除绑定', () => forget(entry));
          unbind.setAttribute('aria-label', '解除 ' + url + ' 的绑定');
          box.append(row(textBlock(url, lines, connected ? '已授权' : '仅可续期', connected ? 'saved' : 'empty'), [unbind]));
        }
        return box;
      }

      function removeProviderSecret(provider) {
        void perform(note, '正在删除…', async () => {
          const ok = await call('native.confirm', {
            title: '删除「' + provider.name + '」的密钥？',
            message: '只删除本机保存的密钥，连接和其他设置会保留。',
            action: '删除密钥', danger: true
          });
          if (!ok) {say(note, '已取消删除。'); return;}
          await call('config.set', {provider: {action: 'save', id: provider.id, name: provider.name, baseUrl: provider.baseUrl,
            preset: provider.preset || 'custom', models: provider.models, clearKey: true}});
          await window.QyApp?.refreshSettings?.();
          if (await read()) {draw(); say(note, '已删除密钥。');}
        });
      }

      function removeGatewaySecret() {
        const gateway = state.config.gateway || {};
        void perform(note, '正在删除…', async () => {
          const ok = await call('native.confirm', {
            title: '删除「应用网关」的运行时令牌？',
            message: '只删除本机保存的运行时令牌，网关地址和其他设置会保留。',
            action: '删除运行时令牌', danger: true
          });
          if (!ok) {say(note, '已取消删除。'); return;}
          await call('config.set', {gateway: {baseUrl: gateway.baseUrl, clearSecret: true}});
          await window.QyApp?.refreshSettings?.();
          if (await read()) {draw(); say(note, '已删除运行时令牌。');}
        });
      }

      function removeFeishuSecret() {
        const feishu = state.config.feishu || {};
        void perform(note, '正在删除…', async () => {
          const ok = await call('native.confirm', {
            title: '删除「飞书」的应用密钥？',
            message: '只删除本机保存的应用密钥，App ID、区域和其他设置会保留。',
            action: '删除飞书密钥', danger: true
          });
          if (!ok) {say(note, '已取消删除。'); return;}
          await call('config.set', {feishu: {appId: feishu.appId, region: feishu.region || 'feishu', clearSecret: true}});
          await window.QyApp?.refreshSettings?.();
          if (await read()) {draw(); say(note, '已删除飞书密钥。');}
        });
      }

      function forget(entry) {
        const url = String(entry.url || '');
        void perform(note, '正在解除绑定…', async () => {
          const ok = await call('native.confirm', {
            title: '解除「' + hostOf(url) + '」的授权绑定？',
            message: '解除后需要重新授权才能继续使用这个 MCP 连接。',
            action: '解除绑定', danger: true
          });
          if (!ok) {say(note, '已取消解除。'); return;}
          await call('mcp.oauth.forget', {url});
          if (await read()) {draw(); say(note, '已解除绑定。');}
        });
      }

      function refresh() {
        void perform(note, '正在刷新…', async () => {
          if (await read()) {draw(); say(note, '已刷新。');}
        });
      }

      function draw() {
        if (!body.isConnected) return;
        body.replaceChildren();
        title('凭据与密钥', '统一查看本机保存的密钥来源；密钥经 Windows 账户保护，不回显明文，轮换或删除后立即生效。');
        body.append(actions(btn('刷新', refresh)));
        body.append(providerSection(), gatewaySection(), feishuSection(), oauthSection(), note);
      }

      title('凭据与密钥', '统一查看本机保存的密钥来源；密钥经 Windows 账户保护，不回显明文，轮换或删除后立即生效。');
      body.append(actions(btn('刷新', refresh)), el('p', 'qs-note', '正在读取本机凭据…'));
      void (async () => {
        try {if (await read()) draw();}
        catch (error) {if (body.isConnected) body.replaceChildren(el('p', 'qs-note', error.message || '凭据读取失败。'));}
      })();
    }
  });
})();
