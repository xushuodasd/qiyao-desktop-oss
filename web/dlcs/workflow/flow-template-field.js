(() => {
  'use strict';
  const reference=/\{\{#([^{}\r\n]+)#\}\}/gu;
  function create(label,value,variables){
    const wrapper=document.createElement('div');wrapper.className='fx-template-field';
    const header=document.createElement('div');header.className='fx-template-head';
    const name=document.createElement('span');name.className='fx-field-name';name.textContent=label;
    const insert=document.createElement('button');insert.type='button';insert.className='fx-ref-action';insert.textContent='插入变量';
    insert.setAttribute('aria-label','插入变量 · '+label);header.append(name,insert);
    const editor=document.createElement('div');editor.className='fx-template-input';editor.contentEditable='true';editor.spellcheck=false;
    editor.setAttribute('role','textbox');editor.setAttribute('aria-label',label);editor.setAttribute('aria-multiline','true');
    wrapper.append(header,editor);
    const options=new Map(variables);
    const caption=key=>options.get(key)?.split(' · ')[0]||'引用失效';
    const token=key=>{
      const span=document.createElement('span');span.contentEditable='false';span.className='fx-ref';span.dataset.reference=key;
      span.title=options.get(key)||key;span.textContent=caption(key);
      if(!options.has(key))span.dataset.missing='true';
      return span;
    };
    function fragments(text){
      const content=document.createDocumentFragment();let end=0;
      for(const entry of text.matchAll(reference)){
        content.append(text.slice(end,entry.index),token(entry[1]));end=entry.index+entry[0].length;
      }
      content.append(text.slice(end));return content;
    }
    let nextCaret=0;
    function caretShim(){
      const span=document.createElement('span');span.dataset.caret=String(++nextCaret);span.textContent='\u200b';return span;
    }
    editor.append(fragments(value||''));
    if(editor.lastElementChild?.matches('.fx-ref')&&!editor.lastElementChild.nextSibling?.textContent)editor.append(caretShim());
    function read(container){
      let value='';
      for(const child of container.childNodes){
        if(child.nodeType===Node.TEXT_NODE){value+=child.data;continue;}
        if(child.tagName==='BR'){if(child!==container.lastChild)value+='\n';continue;}
        if(child.hasAttribute('data-reference')){value+='{{#'+child.dataset.reference+'#}}';continue;}
        if(['DIV','P'].includes(child.tagName)&&child!==container.firstChild)value+='\n';
        const text=read(child);value+=child.hasAttribute('data-caret')?text.replace(/\u200b/g,''):text;
      }
      return value;
    }
    function storeRange(){
      const selection=getSelection();
      if(selection.rangeCount&&editor.contains(selection.anchorNode)&&editor.contains(selection.focusNode))cursor=selection.getRangeAt(0).cloneRange();
    }
    let cursor;
    function place(content){
      const selection=getSelection(),range=cursor&&editor.contains(cursor.commonAncestorContainer)?cursor:document.createRange();
      if(range!==cursor){range.selectNodeContents(editor);range.collapse(false);}
      const shim=caretShim(),markup=document.createElement('div');markup.append(content,shim);
      editor.focus({preventScroll:true});selection.removeAllRanges();selection.addRange(range);
      // A real editable character after the atomic reference keeps the Chromium caret and undo stack usable.
      if(!document.execCommand('insertHTML',false,markup.innerHTML)){
        const fragment=document.createDocumentFragment();fragment.append(...markup.childNodes);range.deleteContents();range.insertNode(fragment);
      }
      const caret=editor.querySelector('[data-caret="'+shim.dataset.caret+'"]')?.firstChild;
      if(caret){const next=document.createRange();next.setStart(caret,caret.length);next.collapse(true);selection.removeAllRanges();selection.addRange(next);}
      storeRange();
      editor.dispatchEvent(new Event('change',{bubbles:true}));
    }
    editor.addEventListener('keyup',storeRange);editor.addEventListener('pointerup',storeRange);editor.addEventListener('input',storeRange);
    editor.addEventListener('blur',()=>{storeRange();editor.dispatchEvent(new Event('change',{bubbles:true}));});
    editor.addEventListener('beforeinput',event=>{if(event.inputType==='insertLineBreak'&&event.cancelable){event.preventDefault();document.execCommand('insertParagraph');}});
    editor.addEventListener('paste',event=>{event.preventDefault();storeRange();place(fragments(event.clipboardData.getData('text/plain')));});
    editor.addEventListener('drop',event=>event.preventDefault());
    editor.addEventListener('copy',copy);editor.addEventListener('cut',copy);
    function copy(event){
      const selection=getSelection();if(selection.isCollapsed||!selection.rangeCount||!editor.contains(selection.anchorNode)||!editor.contains(selection.focusNode))return;
      const range=selection.getRangeAt(0);
      event.preventDefault();event.clipboardData.setData('text/plain',read(range.cloneContents()));
      if(event.type==='cut'){range.deleteContents();storeRange();editor.dispatchEvent(new Event('change',{bubbles:true}));}
    }
    insert.addEventListener('pointerdown',storeRange);
    editor.addEventListener('keydown',event=>{
      if(event.key!=='/'||event.isComposing||event.ctrlKey||event.metaKey||event.altKey)return;
      event.preventDefault();storeRange();insert.click();
    });
    QyChoiceMenu.attach(insert,{items:()=>variables.map(([key,label])=>({key,label})),onSelect:key=>place(token(key))});
    return {element:wrapper,value:()=>read(editor)};
  }
  window.QyFlowTemplateField=Object.freeze({create});
})();
