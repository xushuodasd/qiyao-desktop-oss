"""Verify workflow rename through the editor, save, undo, reload and preview."""
import json
import os
from pathlib import Path
from playwright.sync_api import expect, sync_playwright
from AppUiChecks import NATIVE


def node(node_id, title, node_type, x, **data):
    return {"id": node_id, "position": {"x": x, "y": 155},
            "data": {"title": title, "type": node_type, **data}}


def edge(source, target):
    return {"id": f"{source}-{target}", "source": source, "target": target,
            "sourceHandle": "source", "targetHandle": "target"}


inner = {
    "nodes": [
        node("inner-start", "子流程输入", "start", 46, variables=[]),
        node("inner-template", "子流程模板", "template-transform", 342,
             template="{{#s.topic#}} / {{#env.team#}}"),
        node("inner-end", "子流程输出", "end", 638,
             outputs=[{"variable": "result", "value_selector": ["inner-template", "text"]}]),
    ],
    "edges": [edge("inner-start", "inner-template"), edge("inner-template", "inner-end")],
}
workflow = {
    "id": "rename-fixture", "name": "重命名回归", "flowMode": "task",
    "environmentVariables": {"team": "七曜", "other": 3},
    "graph": {
        "nodes": [
            node("s", "材料输入", "start", 46, variables=[
                {"variable": "topic", "label": "会议主题", "type": "text", "required": True},
                {"variable": "other", "label": "备用", "type": "text", "required": False},
            ]),
            node("outer-loop", "材料循环", "loop", 342, loop_count=1, graph=inner,
                 output_selector=["inner-end", "result"]),
            node("out", "结果输出", "end", 638,
                 outputs=[{"variable": "result", "value_selector": ["outer-loop", "text"]}]),
        ],
        "edges": [edge("s", "outer-loop"), edge("outer-loop", "out")],
    },
}
workspace = {"threads": [], "documents": [], "settings": {},
             "studio": {"employees": [workflow], "automations": []}}
web = Path(__file__).resolve().parents[1] / "web"

with sync_playwright() as driver:
    chrome = os.environ.get("QIYAO_TEST_CHROME") or str(
        Path(os.environ["ProgramFiles"]) / "Google/Chrome/Application/chrome.exe")
    browser = driver.chromium.launch(executable_path=chrome)
    page = browser.new_page(viewport={"width": 1440, "height": 900}, locale="zh-CN")
    page.set_default_timeout(5000)
    page.add_init_script("if (!localStorage.workspace) localStorage.workspace = "
                         + json.dumps(json.dumps(workspace, ensure_ascii=False)) + ";" + NATIVE)
    page.goto((web / "index.html").as_uri())
    expect(page.locator("body")).to_have_attribute("data-ready", "true")
    studio = page.locator(".fx-studio")

    def click(name):
        studio.get_by_role("button", name=name, exact=True).click()

    def open_workflow():
        page.locator("#qy-rail").get_by_role("button", name="扩展中心", exact=True).click()
        page.get_by_role("button", name="工作流", exact=True).click()
        click("编辑重命名回归")

    def stored():
        page.evaluate("QyStudio.flush()")
        return page.evaluate("JSON.parse(localStorage.workspace).studio.employees.find(p => p.id === 'rename-fixture')")

    open_workflow()
    click("编辑节点 材料输入")
    inputs = studio.get_by_label("变量名", exact=True)
    inputs.first.fill("other")
    click("保存设置")
    expect(studio.locator(".fx-error")).to_contain_text("有效且唯一")
    assert stored()["graph"]["nodes"][0]["data"]["variables"][0]["variable"] == "topic"
    inputs.first.fill("subject")
    click("保存设置")
    saved = stored()
    assert saved["graph"]["nodes"][0]["data"]["variables"][0]["variable"] == "subject"
    body = saved["graph"]["nodes"][1]["data"]["graph"]
    assert body["nodes"][1]["data"]["template"] == "{{#s.subject#}} / {{#env.team#}}"
    assert body["edges"] == inner["edges"]
    click("撤销")
    restored = stored()
    assert restored["graph"] == workflow["graph"]
    click("重做")
    assert stored()["graph"] == saved["graph"]

    click("编辑节点 材料循环")
    click("编辑子画板")
    click("编辑节点 子流程输出")
    studio.get_by_label("结果名称", exact=True).fill("summary.part")
    click("保存设置")
    expect(studio.locator(".fx-error")).to_contain_text("有效且唯一")
    assert stored()["graph"]["nodes"][1]["data"]["output_selector"] == ["inner-end", "result"]
    studio.get_by_label("结果名称", exact=True).fill("summary")
    click("保存设置")
    container = stored()["graph"]["nodes"][1]["data"]
    assert container["output_selector"] == ["inner-end", "summary"]
    assert container["graph"]["nodes"][2]["data"]["outputs"][0]["variable"] == "summary"
    click("返回上层画板")

    studio.locator(".fx-more > summary").click()
    click("工作流变量")
    studio.get_by_label("变量名", exact=True).first.fill("group")
    studio.get_by_label("初始值", exact=True).nth(1).fill("invalid number")
    click("保存变量")
    expect(studio.locator(".fx-error")).to_be_visible()
    rejected = stored()
    assert "team" in rejected["environmentVariables"]
    assert rejected["graph"]["nodes"][1]["data"]["graph"]["nodes"][1]["data"]["template"].endswith("{{#env.team#}}")
    studio.get_by_label("初始值", exact=True).nth(1).fill("4")
    click("保存变量")
    assert stored()["environmentVariables"] == {"group": "七曜", "other": 4}
    click("撤销")
    assert stored()["environmentVariables"] == workflow["environmentVariables"]
    click("重做")
    assert stored()["environmentVariables"] == {"group": "七曜", "other": 4}

    page.reload()
    expect(page.locator("body")).to_have_attribute("data-ready", "true")
    open_workflow()
    click("预览")
    studio.get_by_label("会议主题", exact=True).fill("团队周报")
    click("开始试跑")
    expect(studio.locator(".fx-result > .fx-output")).to_have_text("团队周报 / 七曜")
    browser.close()

print("PASS: editor rename validates atomically, preserves its subgraph, and survives undo/redo and reload")
