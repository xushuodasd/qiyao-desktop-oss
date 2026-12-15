'use strict';

const assert = require('node:assert/strict');
const { spawnSync } = require('node:child_process');
const path = require('node:path');
const worker = process.argv[2] || path.join(__dirname, '../tools/automation/project-diagnostics.cjs');

function check(language, source, sourceType) {
  const run = spawnSync(process.execPath, [worker], {
    input: JSON.stringify({ language, source, sourceType }) + '\n',
    encoding: 'utf8',
    timeout: 5000,
    windowsHide: true
  });
  assert.equal(run.error, undefined);
  assert.equal(run.status, 0, run.stderr);
  const reply = JSON.parse(run.stdout);
  assert.equal(reply.ok, true);
  return reply.result;
}

const broken = check('javascript', 'export const x = 1;\r\nconst n = ;');
assert.equal(broken.status, 'checked');
assert.deepEqual(broken.diagnostics.map(({ line, column, severity }) => ({ line, column, severity })), [
  { line: 2, column: 11, severity: 'error' }
]);
assert.match(broken.diagnostics[0].message, /Unexpected token/);

assert.deepEqual(check('javascript', 'process.exit(19);'), { status: 'checked', diagnostics: [], limited: false });
assert.deepEqual(check('jsx', 'export default <div />;').diagnostics, []);
assert.deepEqual(check('tsx', 'export const value: JSX.Element = <div />;').diagnostics, []);
assert.deepEqual(check('typescript', '@logged\nexport class Account {}').diagnostics, []);
assert.deepEqual(check('typescript', 'export @logged class Account {}').diagnostics, []);
assert.deepEqual(check('typescript', 'class Account { add(@positive amount: number) {} }').diagnostics, []);
assert.deepEqual(check('typescript', 'import fs = require("node:fs"); export = fs;').diagnostics, []);
assert.deepEqual(check('javascript', 'return;', 'commonjs').diagnostics, []);
assert.ok(check('javascript', 'export const n = 1;', 'commonjs').diagnostics.length);
assert.ok(check('typescript', 'const n = <number>1;', 'module').diagnostics.length);
assert.equal(check('typescript', 'export const n: number = ;').diagnostics[0].column, 26);
const invalidJson = check('json', '{\r\n  "amount": ,\r\n  "memo": "咖啡"\r\n}');
assert.deepEqual(invalidJson.diagnostics[0], { line: 2, column: 13, severity: 'error', message: '应为 JSON 值。' });
assert.ok(check('json', '{"amount": 12,}').diagnostics.length);
assert.deepEqual(check('jsonc', '// note\n{"amount": 12,}').diagnostics, []);
const limited = check('json', '[' + Array(100).fill(',,0').join(',') + ']');
assert.equal(limited.diagnostics.length, 8);
assert.equal(limited.limited, true);
assert.deepEqual(check('python', 'sys.exit(19)'), { status: 'unsupported', diagnostics: [], limited: false });
console.log('PASS: bundled syntax diagnostics report exact locations, preserve parser modes and never run source');
