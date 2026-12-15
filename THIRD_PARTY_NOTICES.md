# 第三方组件与素材

本仓库的根许可证适用于项目自有内容。下列组件、素材和改编所用的上游内容保留各自的许可和版权声明。再分发时请保留相关文件。表中路径以源码根目录为准。

| 范围 | 来源和随附声明 |
| --- | --- |
| Windows 宿主 | WebView2 SDK 随附三个 DLL、[Microsoft 许可](vendor/webview2/LICENSE.txt)和[第三方声明](vendor/webview2/NOTICE.txt)。构建脚本按 SHA-256 校验这三个文件。WebView2 Runtime 由使用者另行安装。 |
| 角色与头像 | [agency-agents-zh](web/experts/SOURCE.txt) 的[MIT 许可](web/experts/LICENSE.txt)。[头像和图标来源](web/experts/portraits/SOURCE.txt)列明 Avatarly 原版缩略图的 [CC BY 4.0](web/experts/portraits/LICENSE.md) 归属和 Phosphor 调整版图标的 [MIT 许可](web/experts/portraits/PHOSPHOR-LICENSE.txt)。 |
| 技能与扩展 | [扩展来源](web/extensions/SOURCES.md)列出原文、适配方式、版本和许可位置。其中 Anthropic internal-comms 仅包含 3P 更新指南及其 [Apache-2.0 原文](web/extensions/internal-comms/LICENSE.txt)。Microsoft Fluent Emoji [插图许可](web/extensions/art/LICENSE)、[Papa Parse](web/extensions/papaparse/LICENSE)、[PptxGenJS](web/extensions/pptxgenjs/LICENSE) 和 [PptxGenJS 依赖](web/extensions/pptxgenjs/THIRD-PARTY.txt)随包保留。 |
| 工作流、模型与排版 | [工作流代码运行器](web/vendor/flow-code/)附 QuickJS、Skulpt、Nunjucks 和 JSBI 等许可。另见 [Pi](web/vendor/pi/LICENSE)、[TypeBox](web/vendor/pi/THIRD_PARTY_NOTICES/typebox-LICENSE)、[Superpowers](web/vendor/superpowers/LICENSE)、[js-yaml](web/vendor/js-yaml/LICENSE) 与 [markdown-it](web/vendor/markdown-it/SOURCE.md)。 |
| Office 编辑 | [组件和重新打包方式](web/vendor/office-editor/SOURCES.md)说明 EigenPal DOCX Editor、Office Kit 和 HarfBuzz 的来源。[许可与声明原文](web/vendor/office-editor/THIRD-PARTY.txt)包括 React、字体排版引擎和依赖。 |
| 文件预览和生成 | 见 [Word 预览](web/vendor/word-preview/SOURCES.md)、[Word 导出](web/vendor/word-export/SOURCES.md)、[PowerPoint 预览](web/vendor/slide-preview/SOURCES.md)。JSZip 按 MIT 选项使用。 |
| 自动化与构建 | [自动化依赖](tools/automation/package-lock.json)、[PDF.js](tools/pdf-reader/package-lock.json) 和 [OpenSpec](tools/openspec/package-lock.json)由构建脚本依锁文件安装。另见 [Node.js 声明](tools/automation/NODE-LICENSE.txt)与 [Readability 许可](tools/automation/READABILITY-APACHE-LICENSE.txt)。构建产物中的第三方依赖保留各自随附许可。 |

OpenConnector 等独立部署的外部服务依各自条款运行。桌面端通过协议调用服务，源码包不包含这些服务的凭据或托管权限。
