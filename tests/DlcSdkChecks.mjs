import assert from 'node:assert/strict';
import { mkdtemp, rm, writeFile } from 'node:fs/promises';
import { createServer } from 'node:http';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { test } from 'node:test';
import { packDlc, readDlc, RuntimeClient, RuntimeError, validateManifest } from '../tools/dlc-sdk/index.mjs';
import { servePreview } from '../tools/dlc-sdk/preview.mjs';
import { startRuntimeFixture } from '../tools/dlc-sdk/examples/runtime-fixture.mjs';

const sample = fileURLToPath(new URL('../tools/dlc-sdk/examples/briefing', import.meta.url));

test('packages only declared content and verifies digests', async t => {
  const first = await packDlc(sample);
  const next = readDlc((await packDlc(sample)).bytes);
  assert.equal(first.sha256, next.sha256);
  assert.deepEqual([...next.files.keys()], ['pages/welcome.html', 'workflows/briefing.json']);

  const manifest = structuredClone(next.manifest);
  manifest.content[0].path = '../outside.json';
  assert.throws(() => validateManifest(manifest), /路径/);
  manifest.content[0].path = 'workflows/COM1.json';
  assert.throws(() => validateManifest(manifest), /路径/);
  manifest.content[0].path = 'workflows/briefing.json';
  manifest.entrypoints.push('missing');
  assert.throws(() => validateManifest(manifest), /入口/);
  manifest.entrypoints.pop();
  manifest.permissions.push({ action: 'read', resource: 'file', execution: 'desktop', destination: 'local' });
  assert.throws(() => validateManifest(manifest), /范围/);
  manifest.permissions[0].scope = 'workspace:selected';
  assert.equal(validateManifest(manifest), manifest);

  const dir = await mkdtemp(join(tmpdir(), 'qiyao-dlc-check-'));
  t.after(() => rm(dir, { recursive: true, force: true }));
  await writeFile(join(dir, 'qiyao.dlc.json'), JSON.stringify(first.manifest));
  await assert.rejects(packDlc(dir), { code: 'ENOENT' });

  const modified = JSON.parse(first.bytes);
  modified.files[0].data = Buffer.from('modified').toString('base64');
  assert.throws(() => readDlc(Buffer.from(JSON.stringify(modified))), /摘要/);
  modified.files.push({ path: 'extra.json', data: '' });
  modified.files.shift();
  assert.throws(() => readDlc(Buffer.from(JSON.stringify(modified))), /未声明/);
});

test('previews isolated pages and imports the workflow in the Qiyao runtime', async t => {
  const bundle = readDlc((await packDlc(sample)).bytes);
  const preview = await servePreview(bundle);
  t.after(() => preview.close());
  assert.match(await (await fetch(preview.url)).text(), /iframe sandbox/);
  const page = await fetch(new URL('files/pages/welcome.html', preview.url));
  assert.match(page.headers.get('content-security-policy'), /^sandbox; default-src 'none'/);
  assert.match(await page.text(), /整理一份简报/);
  assert.equal((await fetch(new URL('files/qiyao.dlc.json', preview.url))).status, 404);

  globalThis.window = globalThis;
  await import('../web/dlcs/workflow/flow-versions.js');
  await import('../web/dlcs/workflow/flow-runtime.js');
  await import('../web/dlcs/workflow/studio-flow.js');
  const draft = globalThis.QyFlowVersions.importDraft(bundle.files.get('workflows/briefing.json').toString('utf8'));
  assert.deepEqual(globalThis.QyFlowVersions.issues(draft, { enabledExtensions: [] }), []);
  const result = await globalThis.runStudioEmployee(draft, '本周完成桌面接入。');
  assert.equal(result.text, '# 简报草稿\n\n本周完成桌面接入。');
});

test('runs the six runtime operations including stop, event replay and approval', async t => {
  const fixture = await startRuntimeFixture();
  t.after(() => fixture.close());
  const client = new RuntimeClient({ ...fixture, allowLoopback: true });
  const request = { packageId: 'demo.briefing', packageVersion: '0.1.0', workflowId: 'briefing', requestKey: 'first', inputs: { requiresConfirmation: true } };
  const timeout = AbortSignal.timeout(5000);
  const is = code => error => error instanceof RuntimeError && error.code === code;
  assert.equal((await client.capabilities(['runs', 'artifacts'], timeout)).instanceId, 'fixture');
  await assert.rejects(client.capabilities(['shell'], timeout), is('incompatible'));
  const session = await client.openWorkspace('demo', timeout);
  assert.equal(new URL(session.url).origin, fixture.baseUrl);
  assert.equal((await fetch(`${fixture.baseUrl}/demo`, { signal: timeout })).status, 401);
  assert.match(await (await fetch(session.url, { signal: timeout })).text(), /测试工作台/);
  assert.equal((await fetch(session.url, { signal: timeout })).status, 401);
  await assert.rejects(client.openWorkspace('foreign', timeout), is('forbidden'));
  await assert.rejects(client.openWorkspace('../demo', timeout), /标识/);
  assert.throws(() => new RuntimeClient(fixture), /HTTPS/);
  const unauth = new RuntimeClient({ ...fixture, allowLoopback: true, token: 'incorrect' });
  await assert.rejects(unauth.capabilities([], timeout), is('unauthorized'));
  await assert.rejects(client.startRun('demo', { ...request, inputs: { value: 1n } }, timeout), TypeError);

  const run = await client.startRun('demo', request, timeout);
  assert.equal(run.state, 'queued');
  assert.equal((await client.startRun('demo', request, timeout)).runId, run.runId);
  await assert.rejects(client.startRun('demo', { ...request, workflowId: 'other' }, timeout), is('conflict'));
  let pending;
  const states = [];
  for await (const event of client.events('demo', run.runId, { signal: timeout })) {
    states.push(event.state);
    if (event.approval) { pending = event; break; }
  }
  assert.deepEqual(states, ['queued', 'running', 'awaiting_confirmation']);
  assert.equal((await client.getRun('demo', run.runId, timeout)).sequence, pending.sequence);
  await assert.rejects(client.listArtifacts('demo', run.runId, timeout), is('not_found'));
  const { id, digest } = pending.approval;
  await assert.rejects(client.decideApproval('demo', run.runId, id, { decision: 'approve', digest: 'f'.repeat(64) }, timeout), is('conflict'));
  const decision = { decision: 'approve', digest };
  assert.deepEqual(await client.decideApproval('demo', run.runId, id, decision, timeout), { decision: 'approve' });
  assert.deepEqual(await client.decideApproval('demo', run.runId, id, decision, timeout), { decision: 'approve' });
  const resumed = [];
  for await (const event of client.events('demo', run.runId, { after: pending.sequence, signal: timeout })) resumed.push(event.state);
  assert.deepEqual(resumed, ['succeeded']);
  const { artifacts: [artifact] } = await client.listArtifacts('demo', run.runId, timeout);
  assert.equal(artifact.runId, run.runId);
  assert.match(await (await client.readArtifact('demo', run.runId, artifact.id, timeout)).text(), /联调示例通过/);
  await assert.rejects(async () => {
    for await (const _event of client.events('demo', run.runId, { after: 99, signal: timeout })) { /* ignored */ }
  }, is('cursor_expired'));

  const other = await client.startRun('demo', { ...request, requestKey: 'second' }, timeout);
  const stopped = await client.stopRun('demo', other.runId, timeout);
  assert.equal(stopped.state, 'stopped');
  assert.deepEqual(await client.stopRun('demo', other.runId, timeout), stopped);
});

test('rejects invalid responses instead of surfacing them as usable state', async t => {
  const server = createServer((request, response) => {
    const value = request.url.endsWith('/sessions') ? { url: 'https://example.com/other-origin' } :
      request.url.endsWith('/artifacts') ? { artifacts: [{ id: 'item', name: 'report.md', mimeType: 'text/plain', runId: 'another-run' }] } :
        request.url.includes('/approvals/') ? { decision: 'deny' } :
          { runId: 'run', state: 'awaiting_confirmation', sequence: 2, at: new Date().toISOString() };
    response.writeHead(200, { 'Content-Type': 'application/json' }).end(JSON.stringify(value));
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  t.after(() => new Promise(resolve => server.close(resolve)));
  const client = new RuntimeClient({ baseUrl: `http://127.0.0.1:${server.address().port}`, allowLoopback: true, token: 'test-token' });
  const invalid = error => error instanceof RuntimeError && error.code === 'invalid_response';
  await assert.rejects(client.getRun('demo', 'run'), invalid);
  await assert.rejects(client.listArtifacts('demo', 'run'), invalid);
  await assert.rejects(client.decideApproval('demo', 'run', 'approval', { decision: 'approve', digest: 'a'.repeat(64) }), invalid);
  await assert.rejects(client.openWorkspace('demo'), invalid);
});
