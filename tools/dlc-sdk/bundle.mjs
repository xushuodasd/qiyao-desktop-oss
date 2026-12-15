import { createHash } from 'node:crypto';
import { lstat, readFile, realpath } from 'node:fs/promises';
import { join } from 'node:path';

const format = 'qiyao.dlc/1';
const manifestFile = 'qiyao.dlc.json';
const id = /^[a-z][a-z0-9]*(?:[.-][a-z0-9]+)*$/;
const version = /^v?(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)(?:-[\da-z-]+(?:\.[\da-z-]+)*)?$/i;
const kinds = new Set(['workflow', 'template', 'page', 'agent', 'asset', 'tool']);
const resourceKinds = new Set(['file', 'task', 'connector', 'model']);
const actions = new Set(['read', 'write', 'send', 'run', 'background']);
const execution = new Set(['desktop', 'node']);
const maxSource = 8 * 1024 * 1024;
const maxBundle = 12 * 1024 * 1024;
const maxManifest = 64 * 1024;
const reserved = /^(con|prn|aux|nul|com[0-9]|lpt[0-9])(?:\.|$)/i;
const expectedFields = new Set(['schemaVersion', 'id', 'version', 'name', 'description', 'publisher', 'license',
  'compatibility', 'entrypoints', 'content', 'dependencies', 'permissions', 'dataVersion', 'migration']);

function requireThat(condition, message) {
  if (!condition) throw new TypeError(message);
}

const shortText = (value, max = 160) => typeof value === 'string' && value.trim().length > 0 && value.length <= max;
const identifier = value => shortText(value, 96) && id.test(value);
const release = value => shortText(value, 64) && version.test(value);
const record = value => value !== null && typeof value === 'object' && !Array.isArray(value);
const list = (value, max) => Array.isArray(value) && value.length <= max;
const sha256 = data => createHash('sha256').update(data).digest('hex');

function safePath(path) {
  return shortText(path, 180) && path.toLowerCase() !== manifestFile && path.split('/').every(part =>
    /^[a-zA-Z0-9_-][a-zA-Z0-9._-]*$/.test(part) && !part.endsWith('.') && !reserved.test(part));
}

export function validateManifest(manifest) {
  requireThat(record(manifest) && manifest.schemaVersion === 1, '套件清单 schemaVersion 必须为 1。');
  requireThat(Object.keys(manifest).every(key => expectedFields.has(key)), '套件清单含未知字段。');
  requireThat(identifier(manifest.id) && manifest.id.includes('.') && release(manifest.version), '套件需要带命名空间的 ID 和版本。');
  requireThat(shortText(manifest.name) && shortText(manifest.description, 2000) && identifier(manifest.publisher) &&
    manifest.id.startsWith(`${manifest.publisher}.`) && shortText(manifest.license), '套件名称、描述、作者或许可无效。');

  const c = manifest.compatibility;
  requireThat(record(c) && release(c.minQiyaoVersion) && c.sdkMajor === 1 &&
    (c.runtimeMajor === undefined || c.runtimeMajor === 1), '套件兼容性声明无效。');
  const capabilities = [...(list(c.requiredCapabilities, 32) ? c.requiredCapabilities : [null]),
    ...(list(c.optionalCapabilities, 32) ? c.optionalCapabilities : [null])];
  requireThat(capabilities.every(identifier) && new Set(capabilities).size === capabilities.length, '套件能力声明无效或重复。');

  requireThat(list(manifest.content, 128) && manifest.content.length > 0, '套件需要声明至少一项内容。');
  const content = new Map();
  const paths = new Set();
  for (const item of manifest.content) {
    requireThat(record(item) && identifier(item.id) && kinds.has(item.kind) && !content.has(item.id), '套件内容的 ID 或类型无效。');
    content.set(item.id, item);
    if (item.kind === 'tool') {
      requireThat(identifier(item.ref) && item.path === undefined, '工具必须引用已登记的标识。');
      continue;
    }
    requireThat(safePath(item.path) && !paths.has(item.path.toLowerCase()), '套件文件路径无效或重复。');
    paths.add(item.path.toLowerCase());
    if (item.kind === 'page') requireThat(/\.html$/i.test(item.path), '页面入口必须是 HTML 文件。');
    if (item.kind === 'workflow' || item.kind === 'agent') requireThat(/\.json$/i.test(item.path), '工作流或 Agent 必须是 JSON 文件。');
  }
  requireThat(list(manifest.entrypoints, 24) && manifest.entrypoints.length > 0 &&
    manifest.entrypoints.every(value => ['workflow', 'page'].includes(content.get(value)?.kind)) &&
    new Set(manifest.entrypoints).size === manifest.entrypoints.length, '入口必须引用套件内不同的页面或工作流。');

  requireThat(list(manifest.dependencies, 64) && manifest.dependencies.every(item => record(item) && identifier(item.id) &&
    item.id !== manifest.id && release(item.version)) && new Set(manifest.dependencies.map(item => item.id)).size === manifest.dependencies.length,
  '依赖必须指定不同的套件 ID 和固定版本。');
  requireThat(list(manifest.permissions, 64) && manifest.permissions.every(item => record(item) &&
    actions.has(item.action) && resourceKinds.has(item.resource) && shortText(item.scope) && execution.has(item.execution) && shortText(item.destination)),
  '权限必须声明动作、资源、范围、运行位置和数据去向。');
  requireThat(Number.isSafeInteger(manifest.dataVersion) && manifest.dataVersion >= 1, 'dataVersion 必须为正整数。');
  if (manifest.dataVersion > 1 || manifest.migration !== undefined) {
    requireThat(record(manifest.migration) && shortText(manifest.migration.upgrade, 2000) && shortText(manifest.migration.rollback, 2000),
      '数据迁移需要升级和回退说明。');
  }
  return manifest;
}

async function readSource(root, segments, limit) {
  let path = root;
  for (const [index, segment] of segments.entries()) {
    path = join(path, segment);
    const info = await lstat(path);
    const leaf = index === segments.length - 1;
    requireThat(!info.isSymbolicLink() && (leaf ? info.isFile() : info.isDirectory()), `套件只允许普通目录和文件：${segments.join('/')}`);
    if (leaf) requireThat(info.size <= limit, `套件文件超过大小限制：${segments.join('/')}`);
  }
  const data = await readFile(path);
  requireThat(data.length <= limit, `套件文件超过大小限制：${segments.join('/')}`);
  return data;
}

function json(bytes) {
  return JSON.parse(new TextDecoder('utf-8', { fatal: true }).decode(bytes));
}

function contentPaths(manifest) {
  return manifest.content.flatMap(item => item.kind === 'tool' ? [] : [item.path]).sort();
}

function checkContent(manifest, files) {
  for (const item of manifest.content) {
    if (item.kind === 'agent') requireThat(record(json(files.get(item.path))), `Agent 配置无效：${item.path}`);
    if (item.kind !== 'workflow') continue;
    const flow = json(files.get(item.path));
    requireThat(flow?.format === 'qiyao.workflow' && flow.version === 1 && shortText(flow.workflow?.name) &&
      ['chat', 'task'].includes(flow.workflow?.flowMode) && Array.isArray(flow.workflow?.graph?.nodes) &&
      Array.isArray(flow.workflow.graph.edges), `需要七曜导出的工作流 JSON：${item.path}`);
  }
}

export async function packDlc(directory) {
  const root = await realpath(directory);
  const manifest = validateManifest(json(await readSource(root, [manifestFile], maxManifest)));
  let remaining = maxSource;
  const files = new Map();
  for (const path of contentPaths(manifest)) {
    const bytes = await readSource(root, path.split('/'), remaining);
    remaining -= bytes.length;
    files.set(path, bytes);
  }
  checkContent(manifest, files);
  const entries = [...files].map(([path, bytes]) => ({ path, sha256: sha256(bytes), data: bytes.toString('base64') }));
  const bytes = Buffer.from(`${JSON.stringify({ format, manifest, files: entries })}\n`);
  return { bytes, sha256: sha256(bytes), manifest };
}

export function readDlc(bytes) {
  requireThat(bytes instanceof Uint8Array && bytes.byteLength <= maxBundle, 'DLC 包超过大小限制。');
  const value = json(bytes);
  requireThat(value?.format === format && list(value.files, 128), 'DLC 包格式无效。');
  const manifest = validateManifest(value.manifest);
  requireThat(Buffer.byteLength(JSON.stringify(manifest)) <= maxManifest, '套件清单超过大小限制。');
  const expected = new Set(contentPaths(manifest));
  const files = new Map();
  let total = 0;
  for (const item of value.files) {
    requireThat(record(item) && expected.delete(item.path) && typeof item.data === 'string' &&
      /^[A-Za-z0-9+/]*={0,2}$/.test(item.data), 'DLC 包包含未声明或重复的文件。');
    const data = Buffer.from(item.data, 'base64');
    total += data.length;
    requireThat(total <= maxSource && data.toString('base64') === item.data && sha256(data) === item.sha256, `文件摘要无效：${item.path}`);
    files.set(item.path, data);
  }
  requireThat(expected.size === 0, 'DLC 包缺少已声明文件。');
  checkContent(manifest, files);
  return { manifest, files, sha256: sha256(bytes) };
}
