/* npm ci --ignore-scripts && node build.cjs */
const fs=require('node:fs');
const path=require('node:path');
const esbuild=require('esbuild');

const destination=path.resolve(__dirname,'../../web/vendor/flow-code');
const source=esbuild.buildSync({entryPoints:[path.join(__dirname,'worker.mjs')],bundle:true,minify:true,
  platform:'browser',format:'iife',target:'es2022',write:false,
  nodePaths:require.resolve.paths('quickjs-emscripten-core')}).outputFiles[0].text;
const runner=fs.readFileSync(path.join(__dirname,'runner.js'),'utf8');
fs.mkdirSync(destination,{recursive:true});
fs.writeFileSync(path.join(destination,'runner.js'),runner.replace('WORKER_SOURCE',()=>JSON.stringify(source)));
const skulpt=path.dirname(require.resolve('skulpt/package.json'));
const pythonInterpreter=['skulpt.min.js','skulpt-stdlib.js'].map(file=>fs.readFileSync(path.join(skulpt,'dist',file),'utf8')).join('\n;\n');
fs.writeFileSync(path.join(destination,'python-data.js'),'window.QyFlowPythonSource='+JSON.stringify(pythonInterpreter)+';\n');
fs.copyFileSync(path.join(skulpt,'LICENSE'),path.join(destination,'LICENSE-python'));
const jsbi=path.resolve(path.dirname(require.resolve('jsbi')),'..');
fs.copyFileSync(path.join(jsbi,'LICENSE'),path.join(destination,'LICENSE-jsbi'));
const nunjucks=path.dirname(require.resolve('nunjucks/package.json'));
const templates=fs.readFileSync(path.join(nunjucks,'browser/nunjucks.min.js'),'utf8');
fs.writeFileSync(path.join(destination,'template-data.js'),'window.QyFlowTemplateSource='+JSON.stringify(templates)+';\n');
fs.copyFileSync(path.join(nunjucks,'LICENSE'),path.join(destination,'LICENSE-templates'));
for(const [pkg,file] of [['quickjs-emscripten-core','LICENSE-core'],['@jitl/quickjs-singlefile-browser-release-sync','LICENSE-wasm']]){
  const dir=path.resolve(path.dirname(require.resolve(pkg)),'..');
  fs.copyFileSync(path.join(dir,'LICENSE'),path.join(destination,file));
}
