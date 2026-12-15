'use strict';

const {chromium} = require('playwright-core');
const fs = require('node:fs');
const http = require('node:http');
const path = require('node:path');
const readline = require('node:readline');

const views = {desktop: {width: 1440, height: 900}, mobile: {width: 390, height: 844}};
const actions = ['click', 'fill', 'press', 'selectFile', 'assertText', 'assertVisible', 'assertMotion', 'assertFocused', 'assertNoOverlap', 'reload'];
const keys = ['Enter', 'Tab', 'Escape', 'Space', 'ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight'];
const fileTypes = {csv:'text/csv', tsv:'text/tab-separated-values', txt:'text/plain', json:'application/json', xml:'application/xml',
  xlsx:'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet', pdf:'application/pdf',
  png:'image/png', jpg:'image/jpeg', jpeg:'image/jpeg', gif:'image/gif', webp:'image/webp'};
function validate(request) {
  const url = new URL(request.url);
  if (url.protocol !== 'http:' || !['localhost', '127.0.0.1'].includes(url.hostname) ||
      !url.port || url.username || url.password) throw Error('需要带端口的本机项目 HTTP 地址。');
  if (!path.isAbsolute(request.artifactDir)) throw Error('截图需要宿主分配的绝对目录。');
  const steps = request.steps ?? [];
  if (!Array.isArray(steps) || steps.length > 12) throw Error('验收最多支持 12 个步骤。');
  const files = new Map();
  let total = 0;
  for (const step of steps) {
    if (!step || !actions.includes(step.action) || (step.viewport && !Object.hasOwn(views, step.viewport)))
      throw Error('验收动作或视口无效。');
    if (step.action !== 'reload' && (typeof step.selector !== 'string' || !step.selector.trim() || step.selector.length > 256))
      throw Error('验收步骤需要有效的 CSS 选择器。');
    if ((step.value !== undefined && (typeof step.value !== 'string' || step.value.length > 512)) ||
        (['fill', 'assertText'].includes(step.action) && typeof step.value !== 'string') ||
        (step.action === 'assertText' && !step.value) ||
        (step.action === 'assertNoOverlap' && (typeof step.value !== 'string' || !step.value.trim() || step.value.length > 256)) ||
        (step.action === 'press' && !keys.includes(step.value)))
      throw Error('验收步骤参数无效。');
    if (step.action === 'selectFile' && !files.has(step.value)) {
      const relative = step.value;
      if (typeof relative !== 'string' || relative.length > 220 || /[\\:\x00-\x1f]/u.test(relative) ||
          relative.split('/').some(part => !part || part.startsWith('.')) || !Object.hasOwn(request.fixtures || {}, relative))
        throw Error('缺少宿主提供的测试文件。');
      const name = path.posix.basename(relative), extension = path.posix.extname(name).slice(1).toLowerCase();
      const data = request.fixtures[relative];
      if (!Object.hasOwn(fileTypes, extension) || typeof data !== 'string' || data.length > Math.ceil(256 * 1024 / 3) * 4)
        throw Error('测试文件格式或大小无效。');
      const buffer = Buffer.from(data, 'base64');
      total += buffer.length;
      if (buffer.toString('base64') !== data || buffer.length > 256 * 1024 || total > 768 * 1024) throw Error('测试文件数据无效。');
      files.set(relative, {name, mimeType:fileTypes[extension], buffer});
    }
  }
  return {url, steps, artifactDir: request.artifactDir, files};
}

// Chromium routes all HTTP traffic (including redirects and loopback) through
// this proxy. The destination socket is always the approved loopback port.
async function startProxy(origin) {
  const proxy = http.createServer((req, res) => {
    let target;
    try { target = new URL(req.url); } catch { res.writeHead(403).end(); return; }
    if (target.origin !== origin.origin || target.username || target.password || req.headers.host !== origin.host) {
      res.writeHead(403).end(); return;
    }
    const headers = {...req.headers};
    delete headers['proxy-connection'];
    delete headers['proxy-authorization'];
    const upstream = http.request({host: '127.0.0.1', port: origin.port, method: req.method,
      path: target.pathname + target.search, headers, timeout: 10000}, response => {
      res.writeHead(response.statusCode, response.headers);
      response.on('error', () => res.destroy());
      response.pipe(res);
    });
    upstream.on('timeout', () => upstream.destroy());
    upstream.on('error', () => res.headersSent ? res.destroy() : res.writeHead(502).end());
    res.on('close', () => upstream.destroy());
    req.on('error', () => upstream.destroy());
    req.pipe(upstream);
  });
  proxy.on('connect', (_, socket) => socket.destroy());
  proxy.on('upgrade', (_, socket) => socket.destroy());
  await new Promise((resolve, reject) => {
    proxy.once('error', reject);
    proxy.listen(0, '127.0.0.1', resolve);
  });
  return proxy;
}

function browserPath() {
  for (const root of [process.env.ProgramFiles, process.env['ProgramFiles(x86)'], process.env.LOCALAPPDATA].filter(Boolean)) {
    for (const name of ['Microsoft/Edge/Application/msedge.exe', 'Google/Chrome/Application/chrome.exe']) {
      const exe = path.join(root, name);
      if (fs.existsSync(exe)) return exe;
    }
  }
  throw Error('需要 Microsoft Edge 或 Google Chrome 进行前端验收。');
}

// Runs in the inspected page from document start, including after a reload.
// Motion is attributed to the real input event that triggered it. Playwright's
// pre-click actionability work (hover, scrolling, stability waits) happens
// before that event, so it cannot be mistaken for this action's effect.
function installObserver(selectors) {
  const events = [], observed = new WeakSet();
  const requested = new Map(selectors.map(selector => [selector, []]));
  const triggers = {click:['pointerdown'], press:['keydown'], fill:['focusin', 'beforeinput', 'input', 'change'], selectFile:['input', 'change']};
  let triggerAt = null, pendingAction = null;
  const numeric = value => value === null || value === undefined ? null : Number(value);
  const timelineNow = () => {
    const time = document.timeline?.currentTime;
    return typeof time === 'number' && Number.isFinite(time) ? time : performance.now();
  };
  const startedAt = animation => {
    const start = numeric(animation.startTime);
    if (Number.isFinite(start)) return start;
    const current = numeric(animation.currentTime);
    return Number.isFinite(current) ? timelineNow() - current : timelineNow();
  };
  const describe = el => (el.localName + (el.id ? '#' + el.id : '') +
    Array.from(el.classList || []).slice(0, 2).map(c => '.' + c).join('')).slice(0, 110);
  const measure = () => {
    for (const animation of document.getAnimations()) {
      const el = animation.effect?.target;
      if (!(el instanceof Element) || observed.has(animation)) continue;
      observed.add(animation);
      const timing = animation.effect.getComputedTiming();
      const properties = [...new Set(animation.effect.getKeyframes().flatMap(frame => Object.keys(frame))
        .filter(key => !['offset', 'computedOffset', 'easing', 'composite'].includes(key)))];
      const sample = {target: describe(el), name: String(animation.animationName || animation.transitionProperty || 'animation').slice(0, 80),
        properties: properties.slice(0, 12), durationMs: Math.round(Number(timing.duration) || 0),
        repeats: timing.iterations === Infinity ? 'infinite' : timing.iterations,
        startedAt: Math.round(startedAt(animation) * 1000) / 1000};
      if (events.length < 120) events.push(sample);
      // Explicit assertions keep their own samples even on animation-heavy pages.
      for (const [selector, evidence] of requested) {
        if (evidence.length >= 8) continue;
        try {
          if (el.matches(selector) && !evidence.some(item => item.startedAt === sample.startedAt &&
              item.target === sample.target && item.name === sample.name)) evidence.push(sample);
        } catch { /* Invalid selectors fail their own assertion. */ }
      }
    }
  };
  // In-memory file selection dispatches input/change from Playwright. Accept
  // those events only on an armed input with the expected File already set.
  const triggered = event => {
    if (!pendingAction || !triggers[pendingAction.action].includes(event.type)) return;
    if (!event.isTrusted) {
      if (pendingAction.action !== 'selectFile' || !(event.target instanceof HTMLInputElement)) return;
      const file = event.target.files?.[0];
      if (!file || file.name !== pendingAction.name || file.size !== pendingAction.size) return;
    }
    if (!event.composedPath().some(el => el instanceof Element && el.matches(pendingAction.selector))) return;
    measure();
    for (const evidence of requested.values()) evidence.length = 0;
    pendingAction = null;
    triggerAt = timelineNow();
  };
  for (const type of new Set(Object.values(triggers).flat())) window.addEventListener(type, triggered, true);
  for (const event of ['animationstart', 'transitionrun']) document.addEventListener(event, measure, true);
  Object.defineProperty(window, '__qyBeginAction', {value: step => {
    pendingAction = step;
    triggerAt = null;
    measure();
    for (const evidence of requested.values()) evidence.length = 0;
  }});
  Object.defineProperty(window, '__qyUiAudit', {value: (selector = '') => {
    measure();
    if (!selector) return events.concat(...requested.values());
    const evidence = requested.get(selector) || [];
    // No interactive step yet: first screen and reload motion are legitimate.
    if (triggerAt === null) return pendingAction ? [] : evidence;
    return evidence.filter(sample => sample.startedAt >= triggerAt - 1);
  }});
}

// Only content that cannot be reached counts as clipped: a scroll container can
// bring its content back into view, while overflow:hidden/clip cannot. The
// classic visually-hidden utility is deliberate only when it is the standard
// 1px absolute box with a clip rectangle and contains no controls.
function installPresentationChecks() {
  function reader() {
    const states = new WeakMap();
    const unbounded = () => ({left:-Infinity, right:Infinity, top:-Infinity, bottom:Infinity});
    function paddingBox(el) {
      const box = el.getBoundingClientRect();
      const left = box.left + el.clientLeft, top = box.top + el.clientTop;
      return {left, top, right:left + el.clientWidth, bottom:top + el.clientHeight};
    }
    function controls(el) {
      return el.querySelector('a[href],button,summary,input:not([type=hidden]),select,textarea,' +
        '[role=button],[contenteditable="true"],[tabindex]:not([tabindex="-1"])') !== null;
    }
    function state(el) {
      if (!el) return {hidden:true, bounds:unbounded(), children:unbounded(), style:null, intentional:true, clips:false};
      if (states.has(el)) return states.get(el);
      const style = getComputedStyle(el);
      const parent = el.parentElement;
      const inherited = parent && parent !== el ? state(parent) : null;
      // display/opacity/content-visibility/inert cannot be undone by a
      // descendant. visibility can, so it is checked from computed style.
      const hidden = Boolean(inherited?.hidden) || style.display === 'none' || style.opacity === '0' ||
        style.contentVisibility === 'hidden' || el.hasAttribute('inert');
      const bounds = inherited ? {...inherited.children} : unbounded();
      const children = {...bounds};
      let clips = false;
      // Inline and contents boxes report clientWidth 0 and do not establish a
      // reliable scroll/clip rectangle.
      const boxLike = el instanceof HTMLElement && el !== document.documentElement && el !== document.body &&
        !['inline', 'contents', 'none'].includes(style.display);
      if (boxLike) {
        const box = paddingBox(el);
        for (const [overflow, start, end, size, scrollSize] of [
          [style.overflowX, 'left', 'right', el.clientWidth, el.scrollWidth],
          [style.overflowY, 'top', 'bottom', el.clientHeight, el.scrollHeight]
        ]) {
          if (!['auto', 'scroll', 'hidden', 'clip'].includes(overflow)) continue;
          if ((overflow === 'auto' || overflow === 'scroll') && scrollSize > size + 1 &&
              Math.min(box[end], bounds[end]) > Math.max(box[start], bounds[start])) {
            // The user can scroll this axis; its content is still reachable.
            children[start] = -Infinity; children[end] = Infinity;
          } else {
            children[start] = Math.max(children[start], box[start]);
            children[end] = Math.min(children[end], box[end]);
            clips = true;
          }
        }
      }
      const utility = clips && el.clientWidth <= 1 && el.clientHeight <= 1 &&
        (style.position === 'absolute' || style.position === 'fixed') &&
        ((style.clip && style.clip !== 'auto') || /inset\(\s*(?:50|100)%/.test(style.clipPath || '')) &&
        !controls(el);
      const visuallyHidden = Boolean(inherited?.visuallyHidden) || utility;
      const intentional = Boolean(inherited?.intentional) || style.textOverflow === 'ellipsis' ||
        (style.webkitLineClamp && style.webkitLineClamp !== 'none') || utility;
      const value = {bounds, children, style, hidden, intentional, clips, visuallyHidden};
      states.set(el, value);
      return value;
    }
    function clipping(rects, bounds) {
      const boxes = Array.from(rects).filter(rect => rect.width > 0 && rect.height > 0);
      if (!boxes.length) return 'empty';
      if (bounds.right <= bounds.left || bounds.bottom <= bounds.top) return 'clipped';
      return boxes.some(rect => rect.right > bounds.left && rect.left < bounds.right &&
        rect.bottom > bounds.top && rect.top < bounds.bottom) ? 'visible' : 'clipped';
    }
    function textGeometry(node) {
      const parent = node.parentElement;
      if (!parent) return 'hidden';
      const info = state(parent);
      if (info.hidden || info.style.visibility !== 'visible') return 'hidden';
      const range = document.createRange();
      range.selectNodeContents(node);
      return clipping(range.getClientRects(), info.children);
    }
    const privateFields = 'input,textarea,select,[contenteditable]:not([contenteditable=false]),[data-private],[data-sensitive]';
    function renderedText(node, diagnostic = false) {
      if (node.nodeType === Node.TEXT_NODE) {
        const info = state(node.parentElement);
        if (info.hidden || info.visuallyHidden || info.style.visibility !== 'visible') return '';
        const bounds = info.children;
        if (!Object.values(bounds).some(Number.isFinite)) {
          return textGeometry(node) === 'visible' || !node.textContent.trim() ? node.textContent : '';
        }
        const range = document.createRange();
        // A single text node can span both a visible prefix and a clipped suffix.
        function visiblePart(start, end) {
          range.setStart(node, start);
          range.setEnd(node, end);
          const rects = Array.from(range.getClientRects()).filter(r => r.width > 0 && r.height > 0);
          if (!rects.length) return node.textContent.slice(start, end).trim() ? '' : ' ';
          if (clipping(rects, bounds) !== 'visible') return '';
          if (end - start <= 1 || rects.every(r => r.left >= bounds.left && r.right <= bounds.right && r.top >= bounds.top && r.bottom <= bounds.bottom)) {
            return node.textContent.slice(start, end);
          }
          const middle = start + Math.floor((end - start) / 2);
          return visiblePart(start, middle) + visiblePart(middle, end);
        }
        return visiblePart(0, node.length);
      }
      if (!(node instanceof Element) || state(node).hidden || node.closest('[aria-hidden=true]')) return '';
      if (diagnostic && node.closest(privateFields)) return '';
      if (['script', 'style', 'template', 'noscript'].includes(node.localName)) return '';
      if (node.localName === 'br') return ' ';
      const text = Array.from(node.childNodes, child => renderedText(child, diagnostic)).join('');
      return /^(block|flex|grid|table|list-item)/.test(state(node).style.display) ? ' ' + text + ' ' : text;
    }
    function visible(el) {
      const info = state(el);
      if (info.hidden || info.visuallyHidden || info.style.visibility !== 'visible') return false;
      if (info.style.display === 'contents') return Array.from(el.childNodes).some(node =>
        node instanceof Element ? visible(node) : node.nodeType === Node.TEXT_NODE && textGeometry(node) === 'visible');
      return clipping(el.getClientRects(), info.bounds) === 'visible';
    }
    function assertionMatches({action, selector, value}) {
      const elements = document.querySelectorAll(selector);
      if (action === 'assertVisible') return elements.length === 1 && visible(elements[0]);
      const normalize = text => text.replace(/\s+/g, ' ').trim().toLowerCase();
      return Array.from(elements).some(el => normalize(renderedText(el)).includes(normalize(value)));
    }
    function assertionObservation({action, selector, inputs}) {
      const targets = Array.from(document.querySelectorAll(selector));
      const shown = targets.filter(visible);
      const facts = {matchCount:targets.length, visibleCount:shown.length};
      if (!targets.length) return {...facts, state:'missing'};
      const privateTarget = el => el.matches('html,body') || !!el.closest(privateFields);
      const emptyBox = el => !privateTarget(el) && !el.hasChildNodes() && !state(el).hidden &&
        !state(el).visuallyHidden && state(el).style.visibility === 'visible';
      if (!shown.length) return {...facts, state:targets.every(emptyBox) ? 'empty' : 'hidden'};
      const ambiguous = action === 'assertVisible' && targets.length !== 1;
      const evidence = {...facts, state:ambiguous ? 'multiple' : 'visible'};
      // Attribute values and form contents never become a text source. Suppress
      // visible copies of entered values (including values echoed by the app).
      const values = [...inputs, ...Array.from(document.querySelectorAll('input,textarea'), field => field.value)].filter(Boolean);
      const excerpts = [];
      let withheld = false;
      for (const el of shown.slice(0, 2)) {
        if (privateTarget(el)) { withheld = true; continue; }
        const walker = document.createTreeWalker(el, NodeFilter.SHOW_ALL);
        let count = 0, large = false, node;
        while ((node = walker.nextNode())) {
          if (++count > 100 || (node.nodeType === Node.TEXT_NODE && node.length > 1200)) { large = true; break; }
        }
        if (large) { withheld = true; continue; }
        const text = renderedText(el, true).replace(/\s+/gu, ' ').trim();
        if (values.some(value => text.includes(value.replace(/\s+/gu, ' ').trim()) && value.trim())) { withheld = true; continue; }
        if (text) excerpts.push(Array.from(text).slice(0, 96).join(''));
        else if (el.querySelector(privateFields)) withheld = true;
      }
      if (excerpts.length) evidence.visibleText = excerpts;
      else if (withheld || shown.length > 2) evidence.textWithheld = true;
      else if (!ambiguous) evidence.state = 'empty';
      return evidence;
    }
    return {state, clipping, textGeometry, renderedText, visible, assertionMatches, assertionObservation};
  }
  Object.defineProperty(window, '__qyPresentation', {value:reader});
}

function inspectLayout(expectedWidth) {
  const root = document.documentElement;
  const width = root.clientWidth;
  const scrollWidth = Math.max(root.scrollWidth, document.body?.scrollWidth || 0);
  const findings = [];
  if (width > expectedWidth + 2) findings.push({kind:'viewport', expectedWidth, layoutWidth:width});
  if (scrollWidth > width + 2) {
    const elements = [];
    for (const el of document.querySelectorAll('body *')) {
      const box = el.getBoundingClientRect();
      if (box.width && (box.right > width + 2 || box.left < -2)) {
        elements.push({target:(el.tagName.toLowerCase() + (el.id ? '#' + el.id : '') +
          Array.from(el.classList || []).slice(0, 2).map(c => '.' + c).join('')).slice(0, 110),
          left:Math.round(box.left), right:Math.round(box.right)});
        if (elements.length === 6) break;
      }
    }
    findings.push({kind:'overflow', viewportWidth:width, scrollWidth, elements});
  }
  const {state, clipping, textGeometry} = window.__qyPresentation();
  const elements = [];
  const interactive = 'input:not([type=hidden]),textarea,select,button,summary,a[href],' +
    '[role=button],[contenteditable="true"],[tabindex]:not([tabindex="-1"])';
  const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_ELEMENT | NodeFilter.SHOW_TEXT);
  for (let node = walker.nextNode(); node && elements.length < 6; node = walker.nextNode()) {
    const text = node.nodeType === Node.TEXT_NODE;
    const el = text ? node.parentElement : node;
    if (!el) continue;
    if (text ? !node.textContent.trim() : !el.matches(interactive)) continue;
    const info = state(el);
    if (info.hidden || info.intentional || info.style.visibility !== 'visible' || el.closest('[aria-hidden=true]')) continue;
    const bounds = text ? info.children : info.bounds;
    if (!Object.values(bounds).some(Number.isFinite)) continue;
    if ((text ? textGeometry(node) : clipping(el.getClientRects(), bounds)) === 'clipped') {
      elements.push({target:el.localName + (el.id ? '#' + el.id : ''), text:(text ? node.textContent.trim() : el.getAttribute('aria-label') || '').slice(0, 80)});
    }
  }
  if (elements.length) findings.push({kind:'contentClipped', elements});
  return findings;
}

function movement(sample) {
  return sample.repeats === 'infinite' || (sample.durationMs >= 150 &&
    sample.properties.some(p => /^(transform|translate|rotate|scale|offset.*|left|right|top|bottom|width|height|margin.*)$/i.test(p)));
}

async function checkOverlap(first, second) {
  await Promise.all([first.waitFor({state:'visible'}), second.waitFor({state:'visible'})]);
  const [a, b] = await Promise.all([first.boundingBox(), second.boundingBox()]);
  if (!a || !b) throw Error('未能取得两个可见元素的位置。');
  const width = Math.min(a.x + a.width, b.x + b.width) - Math.max(a.x, b.x);
  const height = Math.min(a.y + a.height, b.y + b.height) - Math.max(a.y, b.y);
  if (width > 1 && height > 1) throw Error('元素重叠 ' + Math.round(width) + ' × ' + Math.round(height) + ' CSS 像素。');
}

// Inspect without clicking, scrolling or changing the state of the tested page.
// Labels activate their associated control. Keep disconnected label boxes
// separate so the whitespace between them never inflates a touch target.
function inspectTouchTargets() {
  const goal = 44;
  const {state, visible} = window.__qyPresentation();
  const actions = 'button,input:not([type=hidden]),select,textarea,summary,a[href],[role=button],[role=link]';
  const modal = Array.from(document.querySelectorAll('dialog:modal,[aria-modal=true]')).filter(visible).at(-1);
  const suggestions = [];
  function selector(el) {
    const parts = [];
    for (let node = el; node; node = node.parentElement) {
      if (node.id && document.querySelectorAll('#'+CSS.escape(node.id)).length === 1) {
        parts.unshift('#'+CSS.escape(node.id));
        break;
      }
      const siblings = Array.from(node.parentElement?.children || []).filter(other=>other.localName===node.localName);
      // Keep singleton indices too: opening an action panel can insert a
      // sibling without changing the identity of the original button.
      parts.unshift(node.localName + (node.parentElement ? ':nth-of-type('+(siblings.indexOf(node)+1)+')' : ''));
    }
    return parts.join(' > ');
  }
  for (const el of Array.from((modal || document).querySelectorAll(actions)).slice(0,160)) {
    if (el.matches(':disabled') || el.closest('[inert],[aria-disabled=true],[aria-hidden=true]')) continue;
    // Text links embedded in a sentence follow the line height of the prose.
    if (el.matches('a[href],[role=link]') && state(el).style.display === 'inline' &&
      Array.from(el.parentNode.childNodes).some(node=>node.nodeType===Node.TEXT_NODE && node.textContent.trim())) continue;
    const surfaces = [el, ...Array.from(el.labels || [])].filter(surface=>
      visible(surface) && state(surface).style.pointerEvents !== 'none' && !surface.closest('[aria-hidden=true],[inert]'));
    function hits(x,y) {
      const hit = document.elementFromPoint(x+.5,y+.5);
      if (!hit) return false;
      const owner = hit.closest(actions);
      return owner ? owner === el : hit.closest('label')?.control === el;
    }
    let best = null, comfortable = false;
    for (const surface of surfaces) {
      const bounds = state(surface).bounds;
      for (const rect of surface.getClientRects()) {
        const left=Math.max(rect.left,bounds.left), right=Math.min(rect.right,bounds.right);
        const top=Math.max(rect.top,bounds.top), bottom=Math.min(rect.bottom,bounds.bottom);
        if (left>=right || top>=bottom || right+scrollX<=0 || bottom+scrollY<=0) continue;
        let width=right-left, height=bottom-top, method='layout';
        const x=Math.floor((left+right)/2), y=Math.floor((top+bottom)/2);
        if (x>=0 && x<innerWidth && y>=0 && y<innerHeight) {
          if (!hits(x,y)) continue;
          // Verify the horizontal and vertical contiguous hit intervals. This
          // includes CSS pseudo-element hit areas outside the element's box.
          if (left>=0 && right<=innerWidth && top>=0 && bottom<=innerHeight) {
            const radius=Math.ceil(goal/2);
            const paddedLeft=Math.max(0,Math.min(Math.floor(left),x-radius));
            const paddedRight=Math.min(innerWidth-1,Math.max(Math.ceil(right)-1,x+radius));
            const paddedTop=Math.max(0,Math.min(Math.floor(top),y-radius));
            const paddedBottom=Math.min(innerHeight-1,Math.max(Math.ceil(bottom)-1,y+radius));
            let lo=x, hi=x, up=y, down=y;
            while(lo>paddedLeft && hits(lo-1,y)) lo--;
            while(hi<paddedRight && hits(hi+1,y)) hi++;
            while(up>paddedTop && hits(x,up-1)) up--;
            while(down<paddedBottom && hits(x,down+1)) down++;
            width=hi-lo+1; height=down-up+1; method='hit-test';
          }
        }
        width=Math.round(width*10)/10; height=Math.round(height*10)/10;
        if (width>=goal && height>=goal) {comfortable=true;break;}
        // Outside the viewport we cannot hit-test a generated CSS surface.
        if (method==='layout' && ['::before','::after'].some(p=>!['none','normal'].includes(getComputedStyle(surface,p).content))) {
          comfortable=true;break;
        }
        if (!best || Math.min(width,height)>Math.min(best.width,best.height)) {
          best={width,height,method,layoutWidth:right-left,layoutHeight:bottom-top};
        }
      }
      if (comfortable) break;
    }
    if (!comfortable && best) suggestions.push({kind:'smallTouchTarget',selector:selector(el),
      label:el.matches('button,summary,a,[role=button],[role=link]') ? (el.innerText||'').trim().replace(/\s+/g,' ').slice(0,32) : '',
      width:best.width,height:best.height,method:best.method,goal,
      layoutWidth:Math.round(best.layoutWidth*10)/10,layoutHeight:Math.round(best.layoutHeight*10)/10,
      inDialog:!!el.closest('dialog,[role=dialog],[role=alertdialog]')});
    if (suggestions.length>=16) break;
  }
  return suggestions;
}

async function runView(browser, job, viewport, reducedMotion, touchSuggestions) {
  const mobile = viewport === 'mobile';
  const size = views[viewport];
  const context = await browser.newContext({viewport:size, screen:size, deviceScaleFactor:1,
    isMobile:mobile, hasTouch:mobile, reducedMotion:reducedMotion ? 'reduce' : 'no-preference',
    serviceWorkers:'block', acceptDownloads:false});
  const page = await context.newPage();
  page.setDefaultTimeout(2800);
  page.setDefaultNavigationTimeout(7000);
  const findings = [], checked = [], samples = [], seenFindings = new Set(), seenMotion = new Set();
  const report = (finding, stage) => {
    const key = JSON.stringify(finding);
    if (!seenFindings.has(key) && findings.length < 12) {
      seenFindings.add(key); findings.push({...finding, stage});
    }
  };
  let stage = 'load', screenshot = null;
  try {
    const motionSelectors = job.steps.filter(step => step.action === 'assertMotion' &&
      (!step.viewport || step.viewport === viewport)).map(step => step.selector);
    await context.addInitScript(installObserver, motionSelectors);
    await context.addInitScript(installPresentationChecks);
    await context.route('**/*', route => {
      const req = route.request(), url = new URL(req.url());
      let allowed = url.origin === job.url.origin && !url.username && !url.password;
      if (allowed && req.isNavigationRequest()) {
        try { allowed = req.frame().page() === page; } catch { allowed = false; }
      }
      if (allowed) return route.continue();
      report({kind:'blockedRequest', type:req.resourceType()}, stage);
      return route.abort();
    });
    await context.routeWebSocket('**/*', socket => socket.close());
    context.on('page', other => {
      if (other !== page) { report({kind:'popup'}, stage); other.close().catch(() => {}); }
    });
    page.on('download', download => { report({kind:'download'}, stage); download.cancel().catch(() => {}); });
    page.on('pageerror', error => report({kind:'pageError', message:error.message.slice(0, 240)}, stage));
    page.on('console', message => {
      if (message.type() === 'error') report({kind:'consoleError', message:message.text().slice(0, 240)}, stage);
    });
    page.on('response', response => {
      if (response.status() >= 400 && new URL(response.url()).origin === job.url.origin)
        report({kind:'httpError', path:new URL(response.url()).pathname.slice(0, 160), status:response.status()}, stage);
    });
    async function observe() {
      if (new URL(page.url()).origin !== job.url.origin) throw Error('页面已离开本次授权地址。');
      for (const finding of await page.evaluate(inspectLayout, size.width)) report(finding, stage);
      if (mobile) for (const suggestion of await page.evaluate(inspectTouchTargets)) {
        const previous=touchSuggestions.get(suggestion.selector);
        if (!previous || (previous.method==='layout' && suggestion.method==='hit-test')) {
          touchSuggestions.set(suggestion.selector,{...suggestion,viewport,stage,reducedMotion});
        }
      }
      for (const sample of await page.evaluate(() => window.__qyUiAudit())) {
        const key = JSON.stringify(sample);
        if (seenMotion.has(key)) continue;
        seenMotion.add(key);
        if (samples.length < 18) samples.push({...sample, stage});
        if (reducedMotion && movement(sample)) report({kind:'reducedMotion', ...sample}, stage);
      }
    }
    await page.goto(job.url.href, {waitUntil:'load'});
    await observe();
    let initialMatches, lastAction;
    for (const [index, step] of job.steps.entries()) {
      if (step.viewport && step.viewport !== viewport) continue;
      stage = 'step ' + (index + 1);
      const locator = step.selector ? page.locator('css=' + step.selector) : null;
      const receipt = {index:index + 1, action:step.action, selector:step.selector ?? '', value:step.value ?? '', passed:true};
      try {
        if (['click','fill','press','selectFile'].includes(step.action)) {
          if (!initialMatches) initialMatches = await page.evaluate(({steps, viewport, index}) => {
            const {assertionMatches} = window.__qyPresentation();
            return steps.map((step, i) => {
              if (i <= index || (step.viewport && step.viewport !== viewport) || !['assertText','assertVisible'].includes(step.action)) return null;
              try { return assertionMatches(step); } catch { return null; }
            });
          }, {steps:job.steps, viewport, index});
          const file = step.action === 'selectFile' ? job.files.get(step.value) : null;
          await page.evaluate(step => window.__qyBeginAction(step), {action:step.action, selector:step.selector,
            ...(file ? {name:file.name, size:file.buffer.length} : {})});
        }
        switch (step.action) {
          case 'click': await locator.click(); break;
          case 'fill': await locator.fill(step.value); break;
          case 'press': await locator.press(step.value); break;
          case 'selectFile': {
            const input = await locator.elementHandle();
            try {
              const eligible = await input.evaluate((el, origin) => location.protocol === 'http:' && location.origin === origin &&
                window.top === window && el instanceof HTMLInputElement && el.type === 'file' &&
                !el.webkitdirectory && !el.matches(':disabled'), job.url.origin);
              if (!eligible) throw Error('请选择当前本机验收页面中可用的单文件输入控件。');
              await input.setInputFiles(job.files.get(step.value));
            } finally { await input.dispose(); }
            break;
          }
          case 'reload': await page.reload({waitUntil:'load'}); break;
          case 'assertVisible':
          case 'assertText': {
            const match = await page.waitForFunction(step => window.__qyPresentation().assertionMatches(step), step, {timeout:2800});
            await match.dispose();
            receipt.changedFromInitial = initialMatches?.[index] === false;
            break;
          }
          case 'assertFocused':
            await locator.waitFor({state:'visible'});
            if (!await locator.evaluate(el => el.matches(':focus'))) throw Error('键盘焦点未落在预期元素。');
            break;
          case 'assertNoOverlap':
            await checkOverlap(locator, page.locator('css=' + step.value)); break;
          case 'assertMotion':
            receipt.selector = step.selector;
            if (reducedMotion) {
              receipt.status = 'skipped';
              receipt.reason = 'reduced-motion';
              receipt.passed = null;
            } else {
              const observed = await page.waitForFunction(selector => window.__qyUiAudit(selector).length > 0,
                step.selector, {timeout:2000});
              await observed.dispose();
            }
            receipt.motionEvidence = await page.evaluate(selector => window.__qyUiAudit(selector), step.selector);
            break;
        }
        // Allow style changes to reach a painted frame before recording effects.
        await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
        await observe();
        checked.push(receipt);
        if (['click','fill','press','selectFile','reload'].includes(step.action)) {
          lastAction = {index:index+1, action:step.action};
          if (step.selector && !step.selector.includes('[')) lastAction.selector = step.selector;
          if (step.action === 'selectFile') lastAction.fixture = path.posix.basename(step.value);
          if (step.action === 'press') lastAction.key = step.value;
          if (step.action === 'fill') lastAction.cleared = step.value === '';
        }
      } catch (error) {
        let message = shortError(error);
        if (['assertText','assertVisible'].includes(step.action) && new URL(page.url()).origin === job.url.origin) {
          try {
            const inputs = job.steps.filter(item => item.action === 'fill').map(item => item.value);
            receipt.observation = await page.evaluate(args => window.__qyPresentation().assertionObservation(args),
              {action:step.action, selector:step.selector, inputs});
            if (lastAction) receipt.observation.lastAction = lastAction;
            const observation = receipt.observation;
            const status = {missing:'目标不存在', hidden:'目标不可见', empty:'目标的可见文本为空', multiple:'选择器匹配多个目标', visible:'目标可见'}[observation.state];
            message = status+'（匹配 '+observation.matchCount+'，可见 '+observation.visibleCount+'）'+
              (observation.visibleText ? '，实际文字：'+observation.visibleText.join(' / ') : observation.textWithheld ? '，文字已省略' : '')+'。';
          } catch { /* If the page disappeared, keep the original failure. */ }
        }
        checked.push({...receipt, passed:false});
        report({kind:'interaction', action:step.action, selector:step.selector, message}, stage);
        break;
      }
    }
    stage = 'final';
    await observe();
    const file = viewport + (reducedMotion ? '-reduced' : '') + '.png';
    await page.screenshot({path:path.join(job.artifactDir, file), timeout:5000});
    screenshot = file;
  } catch (error) {
    report({kind:'inspection', message:shortError(error)}, stage);
  } finally { await context.close(); }
  return {viewport, size, reducedMotion, passed:findings.length === 0, findings, steps:checked, motion:{samples}, screenshot};
}

function shortError(error) {
  return String(error.message || error).split('\n')[0].replace(/\x1b\[[0-9;]*m/g, '').slice(0, 240);
}

async function audit(request) {
  const job = validate(request);
  fs.mkdirSync(job.artifactDir, {recursive:true});
  if (fs.readdirSync(job.artifactDir).length) throw Error('每次验收需要独立的空截图目录。');
  const proxy = await startProxy(job.url);
  let browser;
  try {
    browser = await chromium.launch({executablePath:browserPath(), chromiumSandbox:true, headless:true,
      proxy:{server:'http://127.0.0.1:' + proxy.address().port, bypass:'<-loopback>'},
      args:['--disable-quic', '--force-webrtc-ip-handling-policy=disable_non_proxied_udp', '--disable-background-networking']});
    const runs = [], touchSuggestions = new Map();
    for (const viewport of Object.keys(views)) {
      for (const reduced of [false, true]) runs.push(await runView(browser, job, viewport, reduced, touchSuggestions));
    }
    const recommendations=Array.from(touchSuggestions.values()).sort((a,b)=>
      Number(b.inDialog)-Number(a.inDialog)||Number(b.method==='hit-test')-Number(a.method==='hit-test')).slice(0,16);
    return {ok:true, passed:runs.every(run => run.passed), runs, recommendations};
  } finally {
    try { await browser?.close(); } finally { proxy.closeAllConnections(); proxy.close(); }
  }
}

if (require.main === module) {
  const input = readline.createInterface({input:process.stdin});
  input.once('line', async line => {
    input.close();
    let result;
    try { result = await audit(JSON.parse(line)); } catch (error) { result = {ok:false, error:shortError(error)}; }
    process.stdout.write(JSON.stringify(result) + '\n');
  });
}
module.exports = {audit};
