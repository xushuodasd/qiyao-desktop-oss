"""Exercise the shipped offline interpreter inside Chromium without the desktop bridge."""
import base64
import io
import os
import zipfile
from pathlib import Path
from playwright.sync_api import sync_playwright

web = Path(__file__).resolve().parents[1] / "web"
with sync_playwright() as driver:
    browser = driver.chromium.launch(executable_path=str(Path(os.environ["ProgramFiles"]) / "Google/Chrome/Application/chrome.exe"))
    page = browser.new_page()
    page.goto((web / "index.html").as_uri())
    page.add_script_tag(path=str(web / "dlcs/workflow/flow-nodes.js"))
    def evaluate(code, timeout=500, language='javascript'):
        return page.evaluate("""async ({code,timeout,language}) => {
          const d={...QyFlowNodes.defaults('code'),code,language,timeout_ms:timeout};
          try {return await QyFlowNodes.run(d,{resolve:()=> '七曜'});}
          catch(e){return {error:e.message};}
        }""", {"code":code,"timeout":timeout,"language":language})
    result = evaluate("function main({text}) { return {result:text+' / '+[1,2,3].map(n=>n*2).join(',')}; }")
    assert result.get("text") == "七曜 / 2,4,6", result
    result = evaluate("function main(){return {result:[typeof window,typeof fetch,typeof require,typeof process,typeof chrome].join(',')}}")
    assert result.get("text") == ",".join(["undefined"]*5), result
    assert evaluate("function main(){while(true){}}",100).get("error")
    assert evaluate("function main(){return {result: 5}}").get("error")
    assert evaluate("function main(){return {result:'继续'}}").get("text") == "继续"
    result=evaluate("def main(inputs):\n    return {'result': inputs['text'] + str(sum(x*x for x in range(5)))}",2000,"python")
    assert result.get("text") == "七曜30", result
    result=evaluate("import math\ndef main(inputs):\n    return {'result': str(int(math.sqrt(16)))}",2500,"python")
    assert result.get("text") == "4", result
    assert evaluate("def main(inputs):\n    while True:\n        pass",1500,"python").get("error")
    result=page.evaluate("""async () => {
      const d={template:'{% for n in items %}{{ n | upper }} {% endfor %}{{#s.tail#}}',variables:[{variable:'items',value_selector:['s','list']}]};
      return await QyFlowNodes.renderTemplate(d,{resolve:([_,k])=>k==='list'?['ab','cd']:'{{ literal }}'});
    }""")
    assert result=='AB CD {{ literal }}',result
    docx=io.BytesIO()
    with zipfile.ZipFile(docx,'w',compression=zipfile.ZIP_DEFLATED) as archive:
        archive.writestr('word/document.xml', '<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>周报</w:t></w:r></w:p><w:tbl><w:tr><w:tc><w:p><w:r><w:t>收入</w:t></w:r></w:p></w:tc></w:tr></w:tbl></w:body></w:document>')
    text=page.evaluate("""async content=>(await QyFlowNodes.readInputFile(new File(
      [Uint8Array.from(atob(content),c=>c.charCodeAt(0))],'sample.docx'))).text""",base64.b64encode(docx.getvalue()).decode())
    assert text=='周报\n收入',text
    result=page.evaluate("""()=>{
      const node=QyFlowNodes.defaults('question-classifier');
      const spec=QyFlowNodes.catalog.find(n=>n.type===node.type).fields.find(f=>f.key==='classes');
      const form=QyFlowNodes.fieldEditor(spec,node.classes,[]);document.body.append(form.element);
      const buttons=Array.from(form.element.querySelectorAll('button'));
      buttons.find(b=>b.textContent==='添加类别').click();
      form.element.querySelectorAll('input')[4].value='退货';
      const value=form.read();form.element.remove();return value;
    }""")
    assert len(result)==3 and result[2]['name']=='退货' and result[2]['id'].startswith('case_'),result
    browser.close()
print("PASS offline JavaScript/Python, Jinja-style templates, interruption, DOCX extraction and structured node controls.")
