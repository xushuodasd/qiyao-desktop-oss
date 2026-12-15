const readline = require('node:readline');

const version = '1.0.0';
let initialized = false;
const tool = {
  name: 'validate_json',
  description: '在本机校验 JSON 文本，并返回根类型和项目数。',
  inputSchema: {type: 'object', properties: {text: {type: 'string'}}, required: ['text'], additionalProperties: false},
  annotations: {readOnlyHint: true, openWorldHint: false}
};

const lines = readline.createInterface({input: process.stdin, crlfDelay: Infinity});
lines.on('line', line => {
  if (line.length > 8192) return;
  let request;
  try { request = JSON.parse(line); } catch { return; }
  if (request?.jsonrpc !== '2.0') return;
  if (request.method === 'notifications/initialized' && request.id === undefined) {
    initialized = true;
    return;
  }
  if (!Number.isSafeInteger(request.id)) return;
  let result, error;
  switch (request.method) {
    case 'initialize':
      result = {protocolVersion: '2025-11-25', serverInfo: {name: '七曜本机 JSON 校验', version}, capabilities: {tools: {}}};
      break;
    case 'tools/list':
      if (initialized) result = {tools: [tool]};
      break;
    case 'tools/call': {
      const args = request.params?.arguments;
      if (!initialized || request.params?.name !== tool.name || typeof args?.text !== 'string' ||
          Object.keys(args).length !== 1 || args.text.length > 4000) break;
      let output;
      try {
        const value = JSON.parse(args.text);
        const kind = value === null ? 'null' : Array.isArray(value) ? 'array' : typeof value;
        output = {valid: true, type: kind};
        if (kind === 'object' || kind === 'array') output.items = Object.keys(value).length;
      } catch { output = {valid: false}; }
      result = {content: [{type: 'text', text: JSON.stringify(output)}], structuredContent: output};
      break;
    }
  }
  if (!result) error = {code: -32602, message: 'Unsupported method or invalid parameters'};
  process.stdout.write(JSON.stringify({jsonrpc: '2.0', id: request.id, ...(error ? {error} : {result})}) + '\n');
});
