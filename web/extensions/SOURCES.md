# 扩展来源

## 基础技能

基础技能随七曜分发。前端 UI 设计与通用办公分别参考下列方法，按七曜的模型、预览与文件工具改写为中文规则。上游脚本、示例素材和外部服务未纳入此插件。

- Hallmark 2.0.0（MIT）。参考设计系统优先、减少模板化装饰、键盘与动效验收。固定提交 [04977e1 的前端设计指南](https://github.com/Nutlope/hallmark/blob/04977e15f3dfd6ee4b74c887dac3eb52665d6c92/skills/hallmark/SKILL.md) · [随包许可证](foundation/Hallmark-LICENSE.txt)。
- Hermes Agent 的 Microsoft Office 2.0.0（MIT）。参考按格式选择方法、最小范围修改和保存后重新核验。固定提交 [443ad89 的办公指南](https://github.com/NousResearch/hermes-agent/blob/443ad89371a5da9843b2cae8b7f452aee594eba1/skills/productivity/microsoft-office/SKILL.md) · [随包许可证](foundation/Hermes-LICENSE.txt)。

## 工作工具

- 聊天正文由 [markdown-it 15.0.3](../vendor/markdown-it/SOURCE.md) 离线排版。上游浏览器构件和相关许可随包分发。
- 「项目开发流程」按七曜的对话、项目权限和变更审查改写了需求澄清、规划分级与仓库规则核对。来源是 [Spec Kit 澄清规则](https://github.com/github/spec-kit/blob/f2010547121b3351e4923fe467205079e4593a32/templates/commands/clarify.md) 与 [BMad 规划分级](https://github.com/bmad-code-org/BMAD-METHOD/blob/e435a22574fe55722841086e5566420178b98df3/docs/plan/choose-a-planning-path.md)，MIT 许可随 [Spec Kit](coding/Spec-Kit-LICENSE.txt) 和 [BMad](coding/BMad-LICENSE.txt) 附带。
- 规格校验与归档通过随包 Node 运行 [OpenSpec 2.0.0](https://github.com/Fission-AI/OpenSpec/tree/v2.0.0) 的官方 npm 包。依赖通过锁文件固定，许可随包中的 OpenSpec 和依赖分发。

- 团队周报采用 Anthropic internal-comms 的 [3P 更新指南](https://github.com/anthropics/skills/blob/e4bb5d960d87126ff3b3a8af1a104b7db67560ba/skills/internal-comms/examples/3p-updates.md)。随包保留原始指南及 Apache 2.0 许可证，运行时附加中文输出与材料范围说明。
- 表格体检在本机使用 [Papa Parse 5.5.3](https://github.com/mholt/PapaParse/tree/5.5.3) 解析 CSV 和 TSV。原始发行文件和 MIT 许可证位于 papaparse 目录。
- Cloudflare 文档连接到 [官方开源 MCP 服务](https://github.com/cloudflare/mcp-server-cloudflare)。客户端通过 Streamable HTTP 查询托管服务。
- 论文检索使用 [Crossref 公共 REST API](https://www.crossref.org/documentation/retrieve-metadata/rest-api/)，只发送用户输入的查询词。

## 内容与产品目录

- Marketing Skills（MIT），八项营销方法。固定提交与方法名见 curated/catalog.js，原文和协议位于 curated/guides 与 curated/marketing-LICENSE。[源代码](https://github.com/coreyhaines31/marketingskills)
- PM Skills（MIT），八项产品工作方法。版本与原文使用相同目录，协议为 curated/pm-LICENSE。[源代码](https://github.com/phuryn/pm-skills)
- 其他目录条目复用已随客户端分发的 agency-agents-zh 角色工作方法，来源与授权见 experts/SOURCE.txt 和 experts/LICENSE.txt。
- PowerPoint 文件由按需加载的 PptxGenJS 4.0.1 生成。MIT 协议随 pptxgenjs/LICENSE 分发。[源代码](https://github.com/gitbrent/PptxGenJS)
- 网页演示、封面和分镜导出器由七曜实现。视频工程可交给对应运行时渲染。[HyperFrames](https://github.com/heygen-com/hyperframes) · [Remotion](https://github.com/remotion-dev/remotion)

维护者可运行 python tools/sync-content.py，以目录固定的上游版本刷新随包文件。用户安装和使用这些扩展无需访问 GitHub。
