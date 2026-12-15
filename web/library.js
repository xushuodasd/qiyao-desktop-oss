(() => {
  'use strict';
  // The workspace stores a catalog. File bytes stay in the library folder.
  // A later retrieval pack may replace search; reading and writing stay here.
  const providers = [];
  let ready = false;
  let root = '';
  let fallback = false;

  function uid() {
    if (globalThis.crypto && crypto.randomUUID) return crypto.randomUUID();
    return 'doc-' + Math.random().toString(16).slice(2) + Date.now().toString(16);
  }
  function unavailable(error) {
    const message = String(error && error.message || error || '');
    return message.includes('未实现') || message.includes('未知的网络操作') || message.includes('未知的工作区操作') || message.includes('未知的资料库操作');
  }
  function split(text) {
    const value = String(text ?? '');
    if (!value) return [];
    return value.split(/\r\n|\n|\r/);
  }
  function join(doc) {
    return (doc.blocks || []).map(block => block.text || '').join(doc.lineEnding || '\n');
  }
  function ending(text) {
    return String(text || '').includes('\r\n') ? '\r\n' : '\n';
  }
  function readOnly(doc) {
    return !!(doc && (doc.kind === 'feishu' || doc.readOnly));
  }
  function entry(doc) {
    const record = {
      id: doc.id, title: doc.title || '未命名', kind: doc.kind || 'local',
      relativePath: doc.relativePath || '', hash: doc.hash || '',
      updatedAt: doc.updatedAt, lineEnding: doc.lineEnding || '\n',
      readOnly: readOnly(doc), series: doc.series || '',
      blockIds: (doc.blocks || []).map(block => block.id), undo: doc.undo || null
    };
    if (doc.extension) record.extension = doc.extension;
    if (doc.exportFormat) record.exportFormat = doc.exportFormat;
    if (doc.revision != null) record.revision = doc.revision;
    if (doc.missing) record.missing = true;
    if (doc.binary) record.binary = true;
    return record;
  }
  function blocksFrom(text, editable, ids, previous) {
    const lines = split(text);
    const reuse = previous && previous.length === lines.length ? previous : null;
    return lines.map((line, index) => ({ id: reuse ? reuse[index] : ids(), type: 2, text: line, editable }));
  }
  function materialize(record, file) {
    const editable = !readOnly(record);
    const same = file.hash && file.hash === record.hash && Array.isArray(record.blockIds) && record.blockIds.length === split(file.text).length;
    const blocks = blocksFrom(file.text, editable, uid, same ? record.blockIds : null);
    return Object.assign({}, record, {
      hash: file.hash, blocks, missing: false, binary: !!file.binary,
      lineEnding: record.lineEnding || ending(file.text)
    });
  }
  function fromLegacy(record) {
    return Object.assign({}, record, {
      kind: record.kind || 'local', relativePath: '', hash: '',
      readOnly: readOnly(record), missing: false, series: record.series || '',
      lineEnding: record.lineEnding || '\n',
      blocks: (record.blocks || []).map(block => Object.assign({}, block, { editable: readOnly(record) ? false : block.editable !== false }))
    });
  }
  function titleFrom(relativePath) {
    const name = String(relativePath || '').split('/').pop() || '未命名';
    return name.replace(/\.(md|txt|pdf|docx?|pptx?|xlsx?|html?|csv|tsv|json)$/i, '') || '未命名';
  }
  function adopt(file) {
    const path = file.relativePath;
    const locked = path.startsWith('只读/');
    return {
      id: uid(), title: titleFrom(path), kind: locked ? 'feishu' : 'local',
      relativePath: path, hash: file.hash, readOnly: locked, missing: false,
      lineEnding: ending(file.text), updatedAt: new Date().toISOString(), undo: null, series: '',
      extension: /\.txt$/i.test(path) ? '.txt' : '.md',
      binary: !!file.binary,
      blocks: blocksFrom(file.binary ? '' : file.text, !locked && !file.binary, uid, null)
    };
  }
  async function open(records, call) {
    const info = await call('library.info');
    ready = true;
    root = info.root || '';
    fallback = !!info.fallback;
    const listed = await call('library.list');
    const docs = [];
    const changed = [];
    let dirty = false;
    for (const record of records || []) {
      if (!record || typeof record.id !== 'string') continue;
      if (Array.isArray(record.blocks) && !record.relativePath) {
        docs.push(fromLegacy(record));
        dirty = true;
        continue;
      }
      if (!record.relativePath) continue;
      let file = await call('library.read', { relativePath: record.relativePath });
      if (file.missing && record.hash) {
        const hits = listed.filter(item => item.hash && item.hash === record.hash);
        if (hits.length === 1) {
          record.relativePath = hits[0].relativePath;
          file = await call('library.read', { relativePath: record.relativePath });
          dirty = true;
        }
      }
      if (file.missing) {
        docs.push(Object.assign({}, record, { blocks: [], missing: true }));
        changed.push(record.id);
        continue;
      }
      const doc = materialize(record, file);
      if (file.hash !== record.hash) {
        changed.push(record.id);
        dirty = true;
      }
      docs.push(doc);
    }
    const known = new Set(docs.map(doc => doc.relativePath).filter(Boolean));
    for (const item of listed) {
      if (!item.relativePath || known.has(item.relativePath)) continue;
      const file = await call('library.read', { relativePath: item.relativePath });
      if (file.missing || !file.hash) continue;
      docs.push(adopt(file));
      dirty = true;
    }
    return { docs, changed, dirty };
  }
  async function pull(doc, call) {
    if (!ready || !doc || !doc.relativePath) return false;
    let file = await call('library.read', { relativePath: doc.relativePath });
    if (file.missing && doc.hash) {
      const listed = await call('library.list');
      const hits = listed.filter(item => item.hash && item.hash === doc.hash);
      if (hits.length === 1) {
        doc.relativePath = hits[0].relativePath;
        file = await call('library.read', { relativePath: doc.relativePath });
      }
    }
    if (file.missing) {
      doc.missing = true;
      doc.blocks = [];
      return true;
    }
    if (file.hash === doc.hash) return false;
    const next = materialize(Object.assign({}, doc, { hash: file.hash, blockIds: null }), file);
    doc.blocks = next.blocks;
    doc.hash = file.hash;
    doc.missing = false;
    doc.lineEnding = next.lineEnding;
    return true;
  }
  async function commit(docs, call) {
    if (!ready) return docs.map(doc => Object.assign({}, doc));
    const catalog = [];
    for (const doc of docs) {
      const locked = readOnly(doc);
      if (doc.missing || doc.binary) {
        if (doc.binary) doc.binary = true;
        catalog.push(entry(doc));
        continue;
      }
      const text = join(doc);
      if (doc.relativePath) {
        const current = await call('library.read', { relativePath: doc.relativePath });
        if (!current.missing && (current.binary || doc.binary)) {
          doc.binary = true;
          doc.hash = current.hash || doc.hash;
          catalog.push(entry(doc));
          continue;
        }
        if (!current.missing && current.hash === doc.hash && current.text === text) {
          catalog.push(entry(doc));
          continue;
        }
        if (locked) {
          if (!current.missing && current.hash !== doc.hash) {
            const next = materialize(Object.assign({}, doc, { hash: current.hash, blockIds: null }), current);
            doc.blocks = next.blocks;
            doc.hash = current.hash;
          }
          catalog.push(entry(doc));
          continue;
        }
      }
      const written = await call('library.write', {
        relativePath: doc.relativePath || '', text, expectedHash: doc.hash || '',
        title: doc.title || '未命名', readOnly: locked, extension: doc.extension || '.md'
      });
      doc.relativePath = written.relativePath;
      doc.hash = written.hash;
      doc.missing = false;
      catalog.push(entry(doc));
    }
    return catalog;
  }
  async function adoptNew(docs, call) {
    if (!ready) return false;
    const listed = await call('library.list');
    const known = new Set(docs.map(doc => doc.relativePath).filter(Boolean));
    let added = false;
    for (const item of listed) {
      if (!item.relativePath || known.has(item.relativePath) || !item.hash) continue;
      const file = await call('library.read', { relativePath: item.relativePath });
      if (file.missing || !file.hash) continue;
      docs.push(adopt(file));
      added = true;
    }
    return added;
  }
  function fileKind(doc) {
    const name = String((doc && (doc.relativePath || doc.title)) || '').toLowerCase();
    const ext = (name.match(/\.([a-z0-9]+)$/) || [])[1] || '';
    if (ext === 'pdf') return 'pdf';
    if (ext === 'doc' || ext === 'docx') return 'doc';
    if (ext === 'ppt' || ext === 'pptx') return 'ppt';
    if (ext === 'xls' || ext === 'xlsx' || ext === 'csv' || ext === 'tsv') return 'sheet';
    if (ext === 'html' || ext === 'htm') return 'html';
    if (ext === 'md' || ext === 'markdown') return 'md';
    if (ext === 'json') return 'json';
    if (['png', 'jpg', 'jpeg', 'gif', 'webp', 'svg'].includes(ext)) return 'image';
    if (doc && doc.kind === 'feishu') return 'doc';
    return 'txt';
  }
  function fileLabel(kind) {
    return { pdf: 'PDF', doc: 'W', ppt: 'P', sheet: '表', html: '</>', md: 'M', json: '{}', image: '图', txt: 'T' }[kind] || 'T';
  }
  function fileName(doc) {
    const path = String(doc.relativePath || '').replace(/\\/g, '/');
    return path.split('/').pop() || String(doc.title || '');
  }
  function folderOf(doc) {
    const path = String(doc.relativePath || '').replace(/\\/g, '/');
    const slash = path.lastIndexOf('/');
    return slash < 0 ? '' : path.slice(0, slash);
  }
  function excerptOf(doc, terms) {
    const lines = (doc.blocks || []).map(block => String(block.text || ''));
    const hit = lines.find(line => terms.some(term => line.toLowerCase().includes(term))) || lines.find(line => line.trim());
    return String(hit || '').trim().slice(0, 180);
  }
  function keyword(query, docs) {
    const terms = String(query || '').toLowerCase().replace(/\.(md|txt)\b/g, ' ').trim().split(/\s+/).filter(Boolean);
    if (!terms.length) return [];
    const matches = [];
    for (const doc of docs || []) {
      if (!doc || doc.missing) continue;
      const title = String(doc.title || '').toLowerCase();
      const file = fileName(doc).toLowerCase();
      const folder = folderOf(doc).toLowerCase();
      const name = title + '\n' + file + '\n' + folder;
      const body = (doc.blocks || []).map(block => block.text || '').join('\n').toLowerCase();
      if (!terms.every(term => name.includes(term) || body.includes(term))) continue;
      const nameHits = terms.filter(term => name.includes(term)).length;
      const asked = String(query || '').toLowerCase().trim();
      const fileRank = doc.relativePath && (file === asked || file.replace(/\.(md|txt)$/, '') === asked.replace(/\.(md|txt)$/, '')) ? 10 : 0;
      matches.push({
        id: doc.id, title: doc.title, file: fileName(doc), folder: folderOf(doc),
        excerpt: excerptOf(doc, terms), rank: fileRank + nameHits * 3 + terms.filter(term => body.includes(term)).length
      });
    }
    return matches.sort((a, b) => b.rank - a.rank).slice(0, 12).map(item => ({
      id: item.id, title: item.title, file: item.file, folder: item.folder, excerpt: item.excerpt
    }));
  }
  function search(query, docs) {
    for (let index = providers.length - 1; index >= 0; index--) {
      try {
        const hit = providers[index](query, docs);
        if (!Array.isArray(hit)) continue;
        return hit.map(item => Object.assign({ id: item.id, title: item.title }, item.locator ? { locator: item.locator } : {}));
      } catch (error) {}
    }
    return keyword(query, docs);
  }
  function registerSearch(fn) {
    providers.push(fn);
    return () => {
      const index = providers.indexOf(fn);
      if (index >= 0) providers.splice(index, 1);
    };
  }
  function createSpec(spec, today) {
    const next = Object.assign({}, spec || {});
    if (next.id || !next.series) return next;
    const date = today || '';
    const title = String(next.title || next.series).trim() || String(next.series);
    next.title = date && !title.includes(date) ? title + ' ' + date : title;
    return next;
  }
  function applySave(docs, spec, ids, stamp) {
    const text = String(spec.text ?? '');
    if (spec.id) {
      const doc = docs.find(item => item.id === spec.id);
      if (!doc) throw Error('资料库中没有这份文档。');
      if (readOnly(doc)) throw Error('这份文档只能查阅。');
      doc.lineEnding = ending(text);
      doc.blocks = blocksFrom(text, true, ids, null);
      doc.updatedAt = stamp();
      doc.undo = null;
      doc.missing = false;
      if (spec.series) doc.series = spec.series;
      return doc;
    }
    const doc = {
      id: ids(), title: String(spec.title || '').trim() || '未命名', kind: 'local',
      series: spec.series || '', lineEnding: ending(text),
      blocks: blocksFrom(text, true, ids, null), updatedAt: stamp(), undo: null,
      hash: '', relativePath: '', readOnly: false, missing: false,
      extension: spec.extension === '.txt' ? '.txt' : '.md'
    };
    docs.push(doc);
    return doc;
  }
  function setRoot(path, usingFallback) {
    root = path || '';
    if (usingFallback != null) fallback = !!usingFallback;
  }

  globalThis.QyLibrary = Object.freeze({
    unavailable, open, pull, commit, adoptNew, search, registerSearch, keyword,
    createSpec, applySave, entry, join, setRoot, fileKind, fileLabel, fileName,
    ready: () => ready, root: () => root, fallback: () => fallback
  });
})();
