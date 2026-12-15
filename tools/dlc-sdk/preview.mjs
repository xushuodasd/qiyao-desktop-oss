import { createServer } from 'node:http';

const escapeHtml = value => String(value).replace(/[&<>"']/g, char => ({
  '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;'
})[char]);

const mime = new Map([
  ['html', 'text/html; charset=utf-8'], ['css', 'text/css; charset=utf-8'],
  ['json', 'application/json; charset=utf-8'], ['md', 'text/plain; charset=utf-8'],
  ['txt', 'text/plain; charset=utf-8'], ['png', 'image/png'], ['jpeg', 'image/jpeg'],
  ['jpg', 'image/jpeg'], ['webp', 'image/webp']
]);

export async function servePreview(bundle, port = 0) {
  if (!Number.isInteger(port) || port < 0 || port > 65535) throw new TypeError('预览端口无效。');
  const { manifest, files } = bundle;
  const links = manifest.entrypoints.map(id => manifest.content.find(item => item.id === id)).map(item => {
    const path = `/files/${item.path}`;
    if (item.kind === 'page') return `<iframe sandbox title="${escapeHtml(item.id)}" src="${path}"></iframe>`;
    return `<p><a href="${path}">${escapeHtml(item.id)} · 工作流 JSON</a></p>`;
  }).join('');
  const permissions = manifest.permissions.map(item => `<li>${escapeHtml(`${item.action} · ${item.resource} · ${item.scope} · ${item.execution} · ${item.destination}`)}</li>`).join('');
  const html = `<!doctype html><html lang="zh-CN"><meta charset="utf-8"><title>${escapeHtml(manifest.name)}</title>
<style>body{font:16px system-ui,sans-serif;margin:32px auto;padding:0 20px;max-width:840px;color:#222934}iframe{display:block;width:100%;height:340px;border:1px solid #ddd;border-radius:12px}small{color:#5b6570}</style>
<small>七曜 DLC 开发预览 · ${escapeHtml(manifest.publisher)} · ${escapeHtml(manifest.version)}</small>
<h1>${escapeHtml(manifest.name)}</h1><p>${escapeHtml(manifest.description)}</p>
${permissions ? `<h2>声明的权限</h2><ul>${permissions}</ul>` : '<p>此套件没有声明额外权限。</p>'}${links}</html>`;
  const server = createServer((request, response) => {
    const origin = `127.0.0.1:${server.address().port}`;
    if (request.headers.host !== origin || request.method !== 'GET') {
      response.writeHead(403).end();
      return;
    }
    response.setHeader('Cache-Control', 'no-store');
    response.setHeader('X-Content-Type-Options', 'nosniff');
    response.setHeader('Referrer-Policy', 'no-referrer');
    const path = request.url;
    if (path === '/') {
      response.setHeader('Content-Security-Policy', "default-src 'none'; style-src 'unsafe-inline'; frame-src 'self'; frame-ancestors 'none'; base-uri 'none'");
      response.writeHead(200, { 'Content-Type': 'text/html; charset=utf-8' }).end(html);
      return;
    }
    const name = path.startsWith('/files/') ? path.slice(7) : '';
    const bytes = files.get(name);
    if (!bytes) { response.writeHead(404).end(); return; }
    response.setHeader('Content-Security-Policy', "sandbox; default-src 'none'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; base-uri 'none'; form-action 'none'");
    response.writeHead(200, { 'Content-Type': mime.get(name.split('.').pop().toLowerCase()) || 'application/octet-stream' }).end(bytes);
  });
  await new Promise((resolve, reject) => {
    server.once('error', reject);
    server.listen(port, '127.0.0.1', resolve);
  });
  return { url: `http://127.0.0.1:${server.address().port}/`, close: () => new Promise(resolve => server.close(resolve)) };
}
