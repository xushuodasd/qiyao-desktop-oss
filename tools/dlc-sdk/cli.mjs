#!/usr/bin/env node
import { readFile, stat, writeFile } from 'node:fs/promises';
import { packDlc, readDlc } from './index.mjs';
import { servePreview } from './preview.mjs';

const help = `qiyao-dlc validate <目录>
qiyao-dlc pack <目录> <输出.qydlc>
qiyao-dlc inspect <套件.qydlc>
qiyao-dlc preview <套件.qydlc> [端口]
qiyao-dlc extract-workflow <套件.qydlc> <工作流 ID> <输出.json>`;

async function readBundle(path) {
  if ((await stat(path)).size > 12 * 1024 * 1024) throw new Error('DLC 包超过大小限制。');
  return readDlc(await readFile(path));
}

async function main(args) {
  const [command, source, arg, output] = args;
  if (!command || command === '--help') { console.log(help); return; }
  switch (command) {
    case 'validate': {
      if (args.length !== 2) break;
      const { manifest, sha256 } = await packDlc(source);
      console.log(JSON.stringify({ id: manifest.id, version: manifest.version, sha256 }));
      return;
    }
    case 'pack': {
      if (args.length !== 3 || !/\.qydlc$/i.test(arg)) break;
      const { bytes, sha256 } = await packDlc(source);
      await writeFile(arg, bytes, { flag: 'wx' });
      console.log(JSON.stringify({ file: arg, sha256 }));
      return;
    }
    case 'inspect': {
      if (args.length !== 2) break;
      const { files, manifest, sha256 } = await readBundle(source);
      console.log(JSON.stringify({ manifest, files: [...files.keys()], sha256 }, null, 2));
      return;
    }
    case 'preview': {
      if (args.length < 2 || args.length > 3 || (arg !== undefined && !/^\d+$/.test(arg))) break;
      const preview = await servePreview(await readBundle(source), Number(arg || 0));
      console.log(preview.url);
      process.once('SIGINT', () => void preview.close());
      return;
    }
    case 'extract-workflow': {
      if (args.length !== 4 || !/\.json$/i.test(output)) break;
      const { files, manifest } = await readBundle(source);
      const workflow = manifest.content.find(item => item.kind === 'workflow' && item.id === arg);
      if (!workflow) throw new Error('套件中没有对应的工作流。');
      await writeFile(output, files.get(workflow.path), { flag: 'wx' });
      console.log(output);
      return;
    }
  }
  throw new Error(`命令或参数无效。\n${help}`);
}

main(process.argv.slice(2)).catch(error => {
  console.error(error.message);
  process.exitCode = 1;
});
