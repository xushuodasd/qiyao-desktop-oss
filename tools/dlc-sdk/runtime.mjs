const states = new Set(['queued', 'running', 'awaiting_confirmation', 'stopping', 'stopped', 'succeeded', 'failed', 'interrupted']);
const identifier = /^[A-Za-z0-9_][A-Za-z0-9_.-]{0,127}$/;
const digestPattern = /^[0-9a-f]{64}$/;
const text = value => typeof value === 'string' && value.trim().length > 0;
const timestamp = value => text(value) && Number.isFinite(Date.parse(value));
const segment = value => {
  if (typeof value !== 'string' || !identifier.test(value)) throw new TypeError('无效的运行协议标识。');
  return value;
};

export class RuntimeError extends Error {
  constructor(code, message, status) {
    super(message);
    this.name = 'RuntimeError';
    this.code = code;
    this.status = status;
  }
}

function validSnapshot(value, runId) {
  if (!value || !states.has(value.state) || !Number.isSafeInteger(value.sequence) || value.sequence < 0 ||
      !text(value.runId) || !identifier.test(value.runId) || (runId && runId !== value.runId) || !timestamp(value.at)) {
    throw new RuntimeError('invalid_response', '执行器返回的任务快照无效。');
  }
  if (value.approval !== undefined || value.state === 'awaiting_confirmation') {
    const approval = value.approval;
    if (!approval || ![approval.id, approval.action, approval.target, approval.summary].every(text) ||
        !identifier.test(approval.id) || !timestamp(approval.expiresAt) || !text(approval.digest) || !digestPattern.test(approval.digest)) {
      throw new RuntimeError('invalid_response', '执行器返回的审批内容无效。');
    }
  }
  return value;
}

export class RuntimeClient {
  #base;
  #token;

  constructor({ baseUrl, token, allowLoopback = false }) {
    const base = new URL(baseUrl);
    const loopback = ['localhost', '127.0.0.1', '[::1]'].includes(base.hostname);
    if ((base.protocol !== 'https:' && !(allowLoopback && base.protocol === 'http:' && loopback)) ||
        base.username || base.password || base.search || base.hash) {
      throw new TypeError('执行器须使用 HTTPS 地址。仅本机联调可启用环回 HTTP。');
    }
    if (typeof token !== 'string' || !/^[A-Za-z0-9._~+/-]+=*$/.test(token)) throw new TypeError('需要运行服务签发的访问凭证。');
    base.pathname = `${base.pathname.replace(/\/+$/, '')}/`;
    this.#base = base;
    this.#token = token;
  }

  async #request(path, { data, signal, accept = 'application/json' } = {}) {
    const headers = { Accept: accept, Authorization: `Bearer ${this.#token}` };
    if (data !== undefined) headers['Content-Type'] = 'application/json';
    const body = data === undefined ? undefined : JSON.stringify(data);
    let response;
    try {
      response = await fetch(new URL(path, this.#base), {
        method: data === undefined ? 'GET' : 'POST', redirect: 'error', credentials: 'omit',
        headers, body, signal
      });
    } catch (error) {
      if (signal?.aborted) throw error;
      throw new RuntimeError('unavailable', '无法连接运行服务。');
    }
    if (response.ok) return response;
    const error = await response.json().catch(() => null);
    const defaults = { 401: 'unauthorized', 403: 'forbidden', 404: 'not_found', 409: 'conflict', 410: 'cursor_expired', 426: 'incompatible' };
    throw new RuntimeError(typeof error?.code === 'string' ? error.code : defaults[response.status] || 'unavailable',
      typeof error?.message === 'string' ? error.message : `运行服务请求失败 (${response.status})。`, response.status);
  }

  async #json(path, options) {
    const response = await this.#request(path, options);
    return response.json().catch(() => { throw new RuntimeError('invalid_response', '运行服务未返回 JSON。'); });
  }

  #workspace(workspaceId) { return `v1/workspaces/${segment(workspaceId)}`; }
  #run(workspaceId, runId) { return `${this.#workspace(workspaceId)}/runs/${segment(runId)}`; }

  async capabilities(required = [], signal) {
    const result = await this.#json('v1/capabilities', { signal });
    if (!text(result?.instanceId) || !Array.isArray(result.protocolMajors) || !result.protocolMajors.includes(1) ||
        !Array.isArray(result.capabilities) || !result.capabilities.every(text) || !required.every(item => result.capabilities.includes(item))) {
      throw new RuntimeError('incompatible', '运行服务版本或能力不满足套件要求。');
    }
    return result;
  }

  async openWorkspace(workspaceId, signal) {
    const session = await this.#json(`${this.#workspace(workspaceId)}/sessions`, { data: {}, signal });
    if (typeof session?.url !== 'string' || !session.url) throw new RuntimeError('invalid_response', '工作台地址无效。');
    let target;
    try { target = new URL(session.url, this.#base); }
    catch { throw new RuntimeError('invalid_response', '工作台地址无效。'); }
    if (target.origin !== this.#base.origin || target.username || target.password ||
        [...target.searchParams.values()].includes(this.#token) || target.hash.slice(1) === this.#token) {
      throw new RuntimeError('invalid_response', '工作台地址超出配对服务的来源。');
    }
    return { ...session, url: target.href };
  }

  async startRun(workspaceId, { packageId, packageVersion, workflowId, requestKey, inputs = {} }, signal) {
    [packageId, packageVersion, workflowId, requestKey].forEach(segment);
    if (!inputs || typeof inputs !== 'object' || Array.isArray(inputs)) throw new TypeError('任务输入必须是对象。');
    return validSnapshot(await this.#json(`${this.#workspace(workspaceId)}/runs`, {
      data: { packageId, packageVersion, workflowId, requestKey, inputs }, signal
    }));
  }

  async getRun(workspaceId, runId, signal) {
    return validSnapshot(await this.#json(this.#run(workspaceId, runId), { signal }), runId);
  }

  async stopRun(workspaceId, runId, signal) {
    return validSnapshot(await this.#json(`${this.#run(workspaceId, runId)}/stop`, { data: {}, signal }), runId);
  }

  async listArtifacts(workspaceId, runId, signal) {
    const value = await this.#json(`${this.#run(workspaceId, runId)}/artifacts`, { signal });
    if (!Array.isArray(value?.artifacts) || !value.artifacts.every(item => item?.runId === runId &&
        [item.id, item.name, item.mimeType].every(text) && identifier.test(item.id))) {
      throw new RuntimeError('invalid_response', '运行服务返回的产物列表无效。');
    }
    return value;
  }

  readArtifact(workspaceId, runId, artifactId, signal) {
    return this.#request(`${this.#run(workspaceId, runId)}/artifacts/${segment(artifactId)}`, { accept: '*/*', signal });
  }

  async decideApproval(workspaceId, runId, approvalId, { decision, digest }, signal) {
    if (!['approve', 'deny'].includes(decision) || !text(digest) || !digestPattern.test(digest)) {
      throw new TypeError('审批需要明确的决定与原操作摘要。');
    }
    const result = await this.#json(`${this.#run(workspaceId, runId)}/approvals/${segment(approvalId)}`, { data: { decision, digest }, signal });
    if (result?.decision !== decision) throw new RuntimeError('invalid_response', '运行服务未确认本次审批决定。');
    return result;
  }

  async *events(workspaceId, runId, { after = 0, signal } = {}) {
    if (!Number.isSafeInteger(after) || after < 0) throw new TypeError('进度游标无效。');
    const response = await this.#request(`${this.#run(workspaceId, runId)}/events?after=${after}`, { accept: 'text/event-stream', signal });
    if (!response.body || response.headers.get('content-type')?.split(';')[0].trim() !== 'text/event-stream') {
      await response.body?.cancel();
      throw new RuntimeError('invalid_response', '运行服务未返回进度事件流。');
    }
    let pending = '';
    let data = [];
    let size = 0;
    for await (const chunk of response.body.pipeThrough(new TextDecoderStream())) {
      pending += chunk;
      if (pending.length > 1024 * 1024) throw new RuntimeError('invalid_response', '进度事件过大。');
      const lines = pending.split(/\r\n|\n|\r(?!$)/);
      pending = lines.pop();
      for (const line of lines) {
        if (line.startsWith('data:')) {
          size += line.length;
          if (size > 1024 * 1024 || data.length >= 1024) throw new RuntimeError('invalid_response', '进度事件过大。');
          data.push(line.slice(5).replace(/^ /, ''));
        }
        if (line !== '' || !data.length) continue;
        let value;
        try { value = JSON.parse(data.join('\n')); }
        catch { throw new RuntimeError('invalid_response', '进度事件不是有效 JSON。'); }
        data = [];
        size = 0;
        validSnapshot(value, runId);
        if (value.sequence <= after) continue;
        after = value.sequence;
        yield value;
      }
    }
  }
}
