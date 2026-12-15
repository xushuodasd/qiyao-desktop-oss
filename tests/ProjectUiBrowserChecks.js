'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const http = require('node:http');
const os = require('node:os');
const path = require('node:path');
const {audit} = require('../tools/automation/project-ui-audit.cjs');

async function serve(handle) {
  const server = http.createServer(handle);
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  return server;
}

function htmlPage(style, body, script = '') {
  return `<!doctype html><meta name="viewport" content="width=device-width,initial-scale=1">` +
    `<style>${style}</style>${body}<script>${script}</script>`;
}

async function main() {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'qiyao-ui-audit-'));
  const dir = name => path.join(root, name);
  let externalHits = 0, fixed = false;
  const other = await serve((_, res) => { externalHits++; res.end('other'); });
  const project = await serve((req, res) => {
    if (req.url === '/redirect') {
      res.writeHead(302, {Location:'http://127.0.0.1:' + other.address().port + '/redirection'}).end();
      return;
    }
    res.setHeader('Content-Type', 'text/html; charset=utf-8');
    if (req.url === '/touch') {
      res.end(htmlPage(`
        *{box-sizing:border-box}button,a{display:inline-block}
        #short,#nav-action{width:36px;height:32px}#open,label{display:inline-flex;width:100px;height:48px}
        #expanded{position:relative;width:18px;height:18px;margin:20px}
        #expanded::before{position:absolute;content:"";inset:-16px}
        p a{display:inline}#confirm{width:38px;height:32px}
        #below{display:block;margin-top:950px;width:36px;height:32px}
      `, `<button id="short">改</button><a id="nav-action" href="#later">走</a>
        <button id="open" onclick="document.querySelector('dialog').showModal()">打开弹层</button>
        <input id="choice" type="checkbox"><label for="choice">选择项目</label>
        <label><input id="implicit" type="radio">选项</label>
        <button id="expanded" aria-label="扩大命中范围"></button>
        <p>阅读 <a id="inline" href="#later">说明</a> 后继续。</p>
        <button disabled>停用</button><span>装饰</span><a id="skip" style="position:absolute;left:-9000px" href="#later">跳转</a><button id="below">撤</button>
        <dialog><button id="confirm">确认</button></dialog>`));
      return;
    }
    if (req.url === '/hidden') {
      res.end(htmlPage('#async { min-height:1.4em }', `<main>
        <p id="visible">可见文字</p>
        <p id="hidden-all"><span style="display:none">隐藏甲</span><span style="visibility:hidden">隐藏乙</span><span style="opacity:0">隐藏丙</span><span style="display:block;content-visibility:hidden">隐藏丁</span><span inert>隐藏戊</span><span aria-hidden="true">隐藏己</span></p>
        <p id="mixed"><span style="display:none">隐藏部分</span>可见部分</p>
        <div style="opacity:0"><button id="transparent">尚未显示的按钮</button></div>
        <p id="async"></p>
        <button id="reveal">稍后显示</button>
      </main>`, `document.querySelector('#reveal').addEventListener('click', () => {
        setTimeout(() => { document.querySelector('#async').textContent = '稍后可见'; }, 600);
      });`));
      return;
    }
    if (req.url === '/motion') {
      res.end(htmlPage(`
        #banner { animation: banner 4s linear infinite }
        #resultOne.one { animation: one 2s linear infinite }
        #resultTwo.two { animation: two 2s linear infinite }
        @keyframes banner { from { transform: translateX(0) } to { transform: translateX(4px) } }
        @keyframes one { from { transform: scale(1) } to { transform: scale(1.02) } }
        @keyframes two { from { transform: rotate(0) } to { transform: rotate(1deg) } }
        @media(prefers-reduced-motion:reduce){ #banner,#resultOne.one,#resultTwo.two { animation: none } }
      `, `<main>
        <div id="banner">首屏动画</div>
        <button id="one">第一动作</button>
        <button id="two">第二动作</button>
        <div id="resultOne"></div>
        <div id="resultTwo"></div>
      </main>`, `
        document.querySelector('#one').addEventListener('click', () => { document.querySelector('#resultOne').className = 'one'; });
        document.querySelector('#two').addEventListener('click', () => { document.querySelector('#resultTwo').className = 'two'; });
      `));
      return;
    }
    if (req.url === '/actionability') {
      res.end(htmlPage(`
        main { height: 3000px }
        #waited { width: 160px; height: 24px }
        #waited.moving { animation: wait 2s linear infinite }
        @keyframes wait { from { transform: translateY(0) } to { transform: translateY(3px) } }
        @media(prefers-reduced-motion:reduce){ #waited.moving { animation: none } }
      `, `<main>
        <div id="waited">等待动作</div>
        <input id="search" aria-label="搜索">
        <div style="position:absolute;top:2400px"><button id="far" disabled>远处按钮</button></div>
      </main>`, `
        setTimeout(() => {
          document.querySelector('#search').focus();
          document.querySelector('#waited').classList.add('moving');
        }, 200);
        setTimeout(() => {document.querySelector('#far').disabled = false}, 500);
        addEventListener('scroll', () => { document.querySelector('#waited').classList.add('moving'); }, {once:true});
      `));
      return;
    }
    if (req.url === '/clip') {
      res.end(htmlPage('main { margin:16px }', `<main>
        <div id="clipped" style="height:0;overflow:hidden">
          <p>被完全裁切的说明</p>
          <button id="invisible-control">隐藏按钮</button>
        </div>
        <div id="decor" style="position:absolute;width:1px;height:1px;overflow:hidden;clip:rect(0,0,0,0)">装饰文字</div>
        <button id="visible-control">正常按钮</button>
      </main>`));
      return;
    }
    if (req.url === '/scroll') {
      res.end(htmlPage('main { margin:16px }', `<main>
        <div id="list" style="height:80px;overflow:auto;border:1px solid #ccc">
          <p>第一行</p><p>第二行</p><p>第三行</p><p>第四行</p><p id="deep">末尾文字</p>
        </div>
        <p id="headline" style="width:6em;white-space:nowrap;overflow:hidden;text-overflow:ellipsis">今日预约：正在等待处理，保存成功</p>
        <section aria-roledescription="carousel" style="display:flex;width:120px;overflow:hidden">
          <div style="flex:0 0 120px">本周活动</div><div aria-hidden="true" style="flex:0 0 120px">下周活动</div>
        </section>
      </main>`));
      return;
    }
    const legacyStyle = `
      body { margin:16px } main { width:${fixed ? 'min(700px,100%)' : '700px'} }
      .show { animation: arrive .25s } @keyframes arrive { from {transform:translateY(12px)} to {transform:translateY(0)} }
      ${fixed ? '@media(prefers-reduced-motion:reduce){.show{animation:none}}' : ''}`;
    const legacyScript = `${fixed ? '' : "console.error('表单日志错误');"}const result=document.querySelector('p');
      for(let i=0;i<125;i++){const noise=document.createElement('i');noise.id='noise'+i;document.body.append(noise);
        noise.animate([{opacity:.1},{opacity:.2}],6000);}
      result.textContent=localStorage.name||'';
      document.querySelector('button').onclick=()=>{localStorage.name=document.querySelector('input').value;
        result.textContent=localStorage.name;result.className='show';};`;
    const legacyImages = fixed ? '' : `<img src="/redirect"><img src="http://127.0.0.1:${other.address().port}/direct">`;
    res.end(htmlPage(legacyStyle, `<main><label>名称<input id="name"></label><button>保存</button><p></p></main>${legacyImages}`, legacyScript));
  });
  const url = route => 'http://127.0.0.1:' + project.address().port + route;
  try {
    const fileStep = {action:'selectFile',selector:'button',value:'samples/example.csv'};
    const fileAudit = {url:url('/'),steps:[fileStep],artifactDir:dir('file-rejection')};
    await assert.rejects(audit(fileAudit), /宿主提供的测试文件/);
    await assert.rejects(audit({...fileAudit,fixtures:{[fileStep.value]:'invalid!'}}), /测试文件数据无效/);
    const wrongInput = await audit({...fileAudit,fixtures:{[fileStep.value]:Buffer.from('sample').toString('base64')}});
    assert(wrongInput.runs.every(run => run.findings.some(row => row.action==='selectFile' && row.message.includes('输入控件'))));
    assert(!JSON.stringify(wrongInput).includes(Buffer.from('sample').toString('base64')));
    const steps = [
      {action:'fill', selector:'#name', value:'山茶'},
      {action:'assertFocused', selector:'#name'},
      {action:'assertNoOverlap', selector:'#name', value:'button'},
      {action:'click', selector:'button'},
      {action:'assertText', selector:'button', value:'保存'},
      {action:'assertVisible', selector:'#name'},
      {action:'assertText', selector:'p', value:'山茶'},
      {action:'assertMotion', selector:'p'},
      {action:'reload'},
      {action:'assertText', selector:'p', value:'山茶'}
    ];
    await assert.rejects(audit({url:'https://example.com/', steps, artifactDir:dir('rejected')}), /本机/);
    for (const phase of ['before', 'after']) {
      fixed = phase === 'after';
      const artifactDir = dir('legacy-' + phase);
      const result = await audit({url:url('/'), steps, artifactDir});
      assert.equal(result.runs.length, 4);
      assert.equal(result.passed, fixed, JSON.stringify(result));
      for (const run of result.runs) {
        assert.equal(run.steps.length, steps.length);
        for (const step of run.steps) {
          assert.equal(typeof step.selector, 'string', JSON.stringify(step));
          assert.equal(typeof step.value, 'string', JSON.stringify(step));
        }
        const motionStep = run.steps.find(step => step.action === 'assertMotion');
        assert(run.steps.filter(step => step.selector === 'p' && step.action === 'assertText').every(step => step.changedFromInitial === true));
        assert.equal(run.steps.find(step => step.action === 'assertText' && step.selector === 'button').changedFromInitial, false);
        assert.equal(run.steps.find(step => step.action === 'assertVisible').changedFromInitial, false);
        assert(run.steps.filter(step => step !== motionStep).every(step => step.passed));
        assert.equal(motionStep.selector, 'p');
        assert.equal(motionStep.passed, run.reducedMotion ? null : true);
        if (run.reducedMotion) {
          assert.equal(motionStep.status, 'skipped');
          assert.equal(motionStep.reason, 'reduced-motion');
        }
        assert.equal(motionStep.motionEvidence.some(sample => sample.target === 'p.show' &&
          sample.name === 'arrive' && sample.properties.includes('transform') && sample.durationMs === 250),
          !run.reducedMotion || !fixed, JSON.stringify(motionStep));
        assert.equal(run.motion.samples.length, 18);
        assert(run.motion.samples.every(sample => sample.target.startsWith('i#noise')));
        const png = fs.readFileSync(path.join(artifactDir, run.screenshot));
        assert.equal(png.readUInt32BE(16), run.size.width);
        assert.equal(png.readUInt32BE(20), run.size.height);
        if (fixed) continue;
        const kinds = run.findings.map(item => item.kind);
        assert(kinds.includes('blockedRequest'), JSON.stringify(kinds));
        assert(run.findings.some(item => item.kind === 'consoleError' && item.message === '表单日志错误'));
        assert.equal(kinds.includes('overflow'), run.viewport === 'mobile');
        assert.equal(kinds.includes('reducedMotion'), run.reducedMotion);
      }
      assert.equal(externalHits, 0);
    }
    const badStep = await audit({url:url('/'), steps:[{action:'assertText', selector:'button', value:'Missing', viewport:'mobile'}],
      artifactDir:dir('failed-step')});
    for (const run of badStep.runs) {
      assert.equal(run.passed, run.viewport === 'desktop');
      if (!run.passed) assert.equal(run.findings[0].kind, 'interaction');
    }

    // Hidden descendants never satisfy a visible-text assertion, while text that
    // becomes visible asynchronously still does.
    const hiddenSteps = [
      {action:'assertVisible', selector:'#visible'},
      {action:'assertText', selector:'#visible', value:'可见文字'},
      {action:'assertText', selector:'#mixed', value:'可见部分'},
      {action:'click', selector:'#reveal'},
      {action:'assertText', selector:'#async', value:'稍后可见'}
    ];
    const hidden = await audit({url:url('/hidden'), steps:hiddenSteps, artifactDir:dir('hidden')});
    assert.equal(hidden.passed, true, JSON.stringify(hidden));
    for (const run of hidden.runs) {
      assert.equal(run.steps.length, hiddenSteps.length);
      assert(run.steps.every(step => step.passed));
    }
    const leaked = await audit({url:url('/hidden'), steps:[
      {action:'assertText', selector:'#hidden-all', value:'隐藏', viewport:'desktop'}
    ], artifactDir:dir('hidden-leak')});
    for (const run of leaked.runs) {
      if (run.viewport !== 'desktop') { assert.equal(run.passed, true); continue; }
      assert.equal(run.passed, false);
      assert.equal(run.findings[0].kind, 'interaction');
      assert.equal(run.steps[0].passed, false);
    }
    const transparent = await audit({url:url('/hidden'), steps:[
      {action:'assertVisible', selector:'#transparent', viewport:'mobile'}
    ], artifactDir:dir('transparent')});
    for (const run of transparent.runs) {
      assert.equal(run.passed, run.viewport !== 'mobile', JSON.stringify(run));
      if (!run.passed) assert.equal(run.findings[0].action, 'assertVisible');
    }

    // First-screen motion is legitimate on its own, and the animation started by
    // the current click is attributed to that click.
    const motionSteps = [
      {action:'assertMotion', selector:'#banner'},
      {action:'click', selector:'#one'},
      {action:'assertMotion', selector:'#resultOne'}
    ];
    const motion = await audit({url:url('/motion'), steps:motionSteps, artifactDir:dir('motion')});
    assert.equal(motion.passed, true, JSON.stringify(motion));
    for (const run of motion.runs) {
      assert.equal(run.steps.length, motionSteps.length);
      for (const step of run.steps) {
        if (step.action === 'assertMotion') assert.equal(step.passed, run.reducedMotion ? null : true);
        else assert.equal(step.passed, true);
      }
      if (run.reducedMotion) continue;
      assert(run.steps[0].motionEvidence.some(sample => sample.target === 'div#banner' && sample.name === 'banner'));
      assert(run.steps[2].motionEvidence.some(sample => sample.target === 'div#resultOne.one' && sample.name === 'one'));
    }

    // A previous click's animation is not this click's evidence.
    const previous = await audit({url:url('/motion'), steps:[
      {action:'click', selector:'#one', viewport:'desktop'},
      {action:'click', selector:'#two', viewport:'desktop'},
      {action:'assertMotion', selector:'#resultOne', viewport:'desktop'}
    ], artifactDir:dir('motion-previous')});
    for (const run of previous.runs) {
      if (run.viewport !== 'desktop') { assert.equal(run.passed, true); continue; }
      assert.equal(run.passed, run.reducedMotion, JSON.stringify(run));
      if (!run.reducedMotion) assert.equal(run.findings[0].kind, 'interaction');
    }

    // Scrolling done by Playwright while it waits for actionability is not the
    // click's effect either.
    const waited = await audit({url:url('/actionability'), steps:[
      {action:'click', selector:'#far', viewport:'desktop'},
      {action:'assertMotion', selector:'#waited', viewport:'desktop'}
    ], artifactDir:dir('actionability')});
    for (const run of waited.runs) {
      if (run.viewport !== 'desktop') { assert.equal(run.passed, true); continue; }
      assert.equal(run.passed, run.reducedMotion, JSON.stringify(run));
      if (!run.reducedMotion) assert.equal(run.findings[0].kind, 'interaction');
    }

    // Fully clipped text and controls are reported; a standard visually-hidden
    // utility and scrollable content are not.
    const clipped = await audit({url:url('/clip'), steps:[
      {action:'assertVisible', selector:'#visible-control'}
    ], artifactDir:dir('clip')});
    for (const run of clipped.runs) {
      assert.equal(run.passed, false);
      const finding = run.findings.find(item => item.kind === 'contentClipped');
      assert(finding, JSON.stringify(run.findings));
      assert(finding.elements.some(item => item.target === 'button#invisible-control'), JSON.stringify(finding));
      assert(!finding.elements.some(item => item.text.includes('装饰文字')), JSON.stringify(finding));
      assert(!run.findings.some(item => item.kind === 'reducedMotion'));
    }
    const scrolled = await audit({url:url('/scroll'), steps:[
      {action:'assertText', selector:'#deep', value:'末尾文字'},
      {action:'assertText', selector:'#headline', value:'今日预约'}
    ], artifactDir:dir('scroll')});
    assert.equal(scrolled.passed, true, JSON.stringify(scrolled));
    for (const run of scrolled.runs) {
      assert.equal(run.steps.length, 2);
      assert(run.steps.every(step => step.passed));
    }
    const truncated = await audit({url:url('/scroll'), steps:[
      {action:'assertText', selector:'#headline', value:'保存成功', viewport:'desktop'}
    ], artifactDir:dir('truncated-text')});
    for (const run of truncated.runs) {
      assert.equal(run.passed, run.viewport !== 'desktop', JSON.stringify(run));
      if (!run.passed) assert.equal(run.findings[0].action, 'assertText');
    }

    const touch=await audit({url:url('/touch'),steps:[{action:'click',selector:'#open',viewport:'mobile'}],artifactDir:dir('touch')});
    assert.equal(touch.passed,true,JSON.stringify(touch.runs));
    const hints=touch.recommendations;
    assert.deepEqual(hints.map(row=>row.selector).sort(),['#below','#confirm','#nav-action','#short']);
    assert.equal(hints.find(row=>row.selector==='#short').label,'改');
    for(const hint of hints){
      assert.equal(hint.viewport,'mobile');
      assert.equal(hint.goal,44);
      assert.equal(hint.layoutHeight,32,JSON.stringify(hint));
      assert.equal(hint.layoutWidth,hint.inDialog?38:36,JSON.stringify(hint));
      assert(hint.width>0 && hint.height>0 && Math.min(hint.width,hint.height)<hint.goal,JSON.stringify(hint));
      assert.equal(hint.stage,hint.inDialog?'step 1':'load');
      assert.equal(hint.method,hint.selector==='#below'?'layout':'hit-test');
    }
    console.log('PASS desktop and mobile layout, attributed motion, hidden text, clipping, screenshots and mobile touch suggestions');
  } finally {
    project.close(); other.close();
    fs.rmSync(root, {recursive:true, force:true});
  }
}
main().catch(error => { console.error(error); process.exitCode = 1; });
