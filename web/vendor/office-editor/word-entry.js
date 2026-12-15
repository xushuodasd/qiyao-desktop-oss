import React, { createRef } from 'react';
import { createRoot } from 'react-dom/client';
import { DocxEditor, LocaleProvider } from '@docx-editor.dev/react';
import { zhCN } from '@docx-editor.dev/i18n';
import { setHarfBuzzWasmUrl } from '@docx-editor.dev/core/layout';
import '@docx-editor.dev/core/styles/editor.css';
import '@docx-editor.dev/react/styles.css';

setHarfBuzzWasmUrl(new URL('./harfbuzz.wasm', import.meta.url).href);

export function mount(target, {bytes, name, dirty, ready, save, error}) {
  const ref=createRef();
  async function snapshot() {
    const result=await ref.current?.save();
    if(!result)throw Error('Word 文档尚未加载。');
    return new Uint8Array(result);
  }
  createRoot(target).render(React.createElement(LocaleProvider,{i18n:zhCN},
    React.createElement(DocxEditor,{ref,document:bytes,title:name,locale:'zh-CN',zoomMode:'auto',menu:false,
      onReady:ready,onChange:()=>dirty(),onSave:()=>save(snapshot),
      onOpen:()=>error(Error('请从七曜右侧的文件入口打开其他文档。')),onError:error})));
  return {snapshot};
}
