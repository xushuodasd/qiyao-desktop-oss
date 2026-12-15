import { createHash, randomUUID } from 'node:crypto';
import { createServer } from 'node:http';
import { pathToFileURL } from 'node:url';

const terminal = new Set(['succeeded', 'stopped']);
const canonical = data => JSON.stringify(data, (_key, value) => value && typeof value === 'object' && !Array.isArray(value)
  ? Object.fromEntries(Object.entries(value).sort(([a], [b]) => a.localeCompare(b))) : value);

async function body(request) {
  const chunks = [];
  let size = 0;
  for await (const chunk of request) {
    size += chunk.length;
    if (size > 64 * 1024) throw new Error('request_too_large');
    chunks.push(chunk);
  }
  return JSON.parse(Buffer.concat(chunks).toString('utf8'));
}

export async function startRuntimeFixture() {
  const token = randomUUID();
  const runs = new Map();
  const keys = new Map();
  const sessions = new Map();

  function advance(run, state, approval) {
    run.snapshot = { runId: run.id, state, sequence: run.events.length + 1, at: new Date().toISOString(), ...(approval && { approval }) };
    run.events.push(run.snapshot);
    for (const subscriber of run.subscribers) {
      subscriber.write(`data: ${JSON.stringify(run.snapshot)}\r\n\r\n`);
      if (terminal.has(state)) subscriber.end();
    }
  }

  const server = createServer(async (request, response) => {
    const send = (status, value) => response.writeHead(status, { 'Content-Type': 'application/json' }).end(JSON.stringify(value));
    const error = (status, code) => send(status, { code });
    try {
      const url = new URL(request.url, 'http://127.0.0.1');
      if (request.method === 'GET' && url.pathname === '/demo') {
        const opening = url.searchParams.get('opening');
        const session = sessions.get(opening);
        sessions.delete(opening);
        response.setHeader('Cache-Control', 'no-store');
        response.setHeader('Referrer-Policy', 'no-referrer');
        if (session?.workspace !== 'demo' || session.expiresAt <= Date.now()) return error(401, 'unauthorized');
        response.writeHead(200, { 'Content-Type': 'text/plain; charset=utf-8' }).end('七曜 Node 联调测试工作台');
        return;
      }
      if (request.headers.authorization !== `Bearer ${token}`) return error(401, 'unauthorized');
      if (request.method === 'GET' && url.pathname === '/v1/capabilities') {
        return send(200, { instanceId: 'fixture', protocolMajors: [1], capabilities: ['runs', 'approvals', 'artifacts'] });
      }
      const [, api, workspaces, workspace, collection, runId, action, itemId] = url.pathname.split('/');
      if (api !== 'v1' || workspaces !== 'workspaces') return error(404, 'not_found');
      if (workspace !== 'demo') return error(403, 'forbidden');
      if (request.method === 'POST' && collection === 'sessions' && !runId) {
        const now = Date.now();
        for (const [id, session] of sessions) if (session.expiresAt <= now) sessions.delete(id);
        const opening = randomUUID();
        sessions.set(opening, { workspace, expiresAt: now + 30000 });
        return send(201, { url: `/demo?opening=${opening}` });
      }
      if (collection !== 'runs') return error(404, 'not_found');
      if (request.method === 'POST' && !runId) {
        const input = await body(request);
        if (!input.requestKey) return error(400, 'invalid_request');
        const existing = keys.get(input.requestKey);
        const fingerprint = canonical(input);
        if (existing) return existing.fingerprint === fingerprint ? send(200, existing.snapshot) : error(409, 'conflict');

        const run = { id: randomUUID(), fingerprint, events: [], subscribers: new Set(), decision: null };
        keys.set(input.requestKey, run);
        runs.set(run.id, run);
        advance(run, 'queued');
        send(201, run.snapshot);
        setTimeout(() => {
          if (run.snapshot.state !== 'queued') return;
          advance(run, 'running');
          if (input.inputs?.requiresConfirmation) {
            const intent = { action: 'write', target: '测试工作区/briefing.md', summary: '生成简报示例' };
            const digest = createHash('sha256').update(canonical(intent)).digest('hex');
            run.approval = { ...intent, id: 'approve-briefing', digest, expiresAt: new Date(Date.now() + 60_000).toISOString() };
            advance(run, 'awaiting_confirmation', run.approval);
          } else advance(run, 'succeeded');
        }, 20).unref();
        return;
      }

      const run = runs.get(runId);
      if (!run) return error(404, 'not_found');
      if (request.method === 'GET' && !action) return send(200, run.snapshot);
      if (request.method === 'GET' && action === 'events') {
        const after = Number(url.searchParams.get('after') ?? 0);
        if (!Number.isSafeInteger(after) || after < 0 || after > run.snapshot.sequence) return error(410, 'cursor_expired');
        response.writeHead(200, { 'Content-Type': 'text/event-stream', 'Cache-Control': 'no-store' });
        response.flushHeaders();
        for (const event of run.events.filter(event => event.sequence > after)) response.write(`data: ${JSON.stringify(event)}\r\n\r\n`);
        if (terminal.has(run.snapshot.state)) response.end();
        else {
          run.subscribers.add(response);
          response.on('close', () => run.subscribers.delete(response));
        }
        return;
      }
      if (request.method === 'POST' && action === 'stop') {
        if (!terminal.has(run.snapshot.state)) { advance(run, 'stopping'); advance(run, 'stopped'); }
        return send(200, run.snapshot);
      }
      if (request.method === 'POST' && action === 'approvals' && itemId === run.approval?.id) {
        const answer = await body(request);
        if (answer.digest !== run.approval.digest || !['approve', 'deny'].includes(answer.decision)) return error(409, 'conflict');
        if (run.decision) return run.decision === answer.decision ? send(200, { decision: run.decision }) : error(409, 'conflict');
        if (run.snapshot.state !== 'awaiting_confirmation' || Date.now() >= Date.parse(run.approval.expiresAt)) return error(409, 'conflict');
        run.decision = answer.decision;
        advance(run, answer.decision === 'approve' ? 'succeeded' : 'stopped');
        return send(200, { decision: run.decision });
      }
      if (request.method === 'GET' && action === 'artifacts' && run.snapshot.state === 'succeeded') {
        const artifact = { id: 'briefing', name: 'briefing.md', mimeType: 'text/markdown', runId };
        if (!itemId) return send(200, { artifacts: [artifact] });
        if (itemId === artifact.id) {
          response.writeHead(200, { 'Content-Type': 'text/markdown; charset=utf-8' }).end('# 简报草稿\n\n联调示例通过。\n');
          return;
        }
      }
      return error(404, 'not_found');
    } catch {
      if (!response.headersSent) error(400, 'invalid_request');
      else response.end();
    }
  });
  await new Promise((resolve, reject) => {
    server.once('error', reject);
    server.listen(0, '127.0.0.1', resolve);
  });
  return { baseUrl: `http://127.0.0.1:${server.address().port}`, token, close: () => new Promise(resolve => {
    server.close(resolve);
    server.closeAllConnections();
  }) };
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const fixture = await startRuntimeFixture();
  console.log(JSON.stringify({ baseUrl: fixture.baseUrl, token: fixture.token, workspaceId: 'demo' }));
}
