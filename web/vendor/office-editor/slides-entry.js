import { mountEditor } from '@office-kit/pptx-editor';

export function mount(target, {bytes, name, dirty, ready, save, error}) {
  const editor=mountEditor(target,{
    source:bytes,fileName:name,compact:true,autoSave:false,
    onSave:data=>save(()=>data)
  });
  editor.ready.then(ready,error);
  editor.on('change',event=>dirty(event.source==='source'));
  return {snapshot:()=>editor.snapshot()};
}
