'use strict';

const readline = require('node:readline');
const babel = require('./node_modules/@babel/parser/lib/index.js');
const json = require('./node_modules/jsonc-parser/lib/umd/main.js');

const maxDiagnostics = 8;
const jsonMessages = {
  InvalidSymbol: '无效的 JSON 字符。',
  InvalidNumberFormat: '无效的 JSON 数字。',
  PropertyNameExpected: '应为双引号包围的属性名。',
  ValueExpected: '应为 JSON 值。',
  ColonExpected: '属性名后应为冒号。',
  CommaExpected: '应为逗号。',
  CloseBraceExpected: '缺少右花括号。',
  CloseBracketExpected: '缺少右方括号。',
  EndOfFileExpected: '完整 JSON 值之后存在额外内容。',
  InvalidCommentToken: '此 JSON 文件不允许注释。',
  UnexpectedEndOfComment: '注释未闭合。',
  UnexpectedEndOfString: '字符串未闭合。',
  UnexpectedEndOfNumber: '数字未写完整。',
  InvalidUnicode: '无效的 Unicode 转义。',
  InvalidEscapeCharacter: '无效的转义字符。',
  InvalidCharacter: 'JSON 字符串包含不允许的字符。'
};

function offsetLocation(source, offset) {
  const lines = source.slice(0, offset).split(/\r\n|[\r\n]/);
  return { line: lines.length, column: lines[lines.length - 1].length + 1 };
}

function summarize(errors, format) {
  return { status: 'checked', diagnostics: errors.slice(0, maxDiagnostics).map(format), limited: errors.length > maxDiagnostics };
}

function jsonDiagnostics(language, source) {
  const errors = [];
  const jsonc = language === 'jsonc';
  json.parse(source, errors, { disallowComments: !jsonc, allowTrailingComma: jsonc });
  return summarize(errors, ({ error, offset }) => ({
    ...offsetLocation(source, offset),
    severity: 'error',
    message: jsonMessages[json.printParseErrorCode(error)] || '无效的 JSON 语法。'
  }));
}

function parseSource(source, sourceType, plugins) {
  try {
    return babel.parse(source, { sourceType, plugins, errorRecovery: true }).errors;
  } catch (error) {
    if (!(error instanceof SyntaxError) || !error.loc) throw error;
    return [error];
  }
}

function sourceDiagnostics({ language, source, sourceType, declaration }) {
  const typed = language === 'typescript' || language === 'tsx';
  const plugins = [];
  if (typed) plugins.push(['typescript', { dts: declaration === true, disallowAmbiguousJSXLike: sourceType === 'module' }]);
  if (language === 'jsx' || language === 'tsx') plugins.push('jsx');
  const mode = sourceType || 'unambiguous';
  let errors = parseSource(source, mode, typed ? ['decorators-legacy', ...plugins] : plugins);
  if (typed && errors.length && source.includes('@') && !parseSource(source, mode, ['decorators', ...plugins]).length)
    errors = [];
  return summarize(errors, ({ loc, message }) => ({
    line: loc.line,
    column: loc.column + 1,
    severity: 'error',
    message: message.replace(/ \(\d+:\d+\)$/, '').slice(0, 240)
  }));
}

function inspect(args) {
  if (typeof args.source !== 'string' || args.source.length > 128 * 1024)
    throw new Error('invalid source input');
  switch (args.language) {
    case 'json':
    case 'jsonc':
      return jsonDiagnostics(args.language, args.source);
    case 'javascript':
    case 'typescript':
    case 'jsx':
    case 'tsx':
      return sourceDiagnostics(args);
    default:
      return { status: 'unsupported', diagnostics: [], limited: false };
  }
}

const input = readline.createInterface({ input: process.stdin, crlfDelay: Infinity });
input.once('line', line => {
  input.close();
  try {
    const result = inspect(JSON.parse(line));
    process.stdout.write(JSON.stringify({ ok: true, result }) + '\n');
  } catch {
    process.stdout.write(JSON.stringify({ ok: false, error: '编辑诊断组件不可用。' }) + '\n');
  }
});
