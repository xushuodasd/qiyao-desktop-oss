# 离线 Office 编辑器

- Word 编辑界面使用 [EigenPal DOCX Editor](https://github.com/eigenpal/docx-editor) 2.40.0 的 Apache-2.0 React、Core 和 i18n 包。使用简体中文目录和本地 HarfBuzz 排版模块。
- PowerPoint 编辑界面使用 [Office Kit](https://github.com/office-kit/pptx) 的 MIT 编辑器 0.3.2、核心 0.30.0 和预览引擎 0.23.0。
- 随组件分发的许可原文、版权及第三方声明汇总在 `THIRD-PARTY.txt`。七曜用 esbuild 0.28.2 重新打包了 npm 发行文件，加入本地保存入口和隔离视图。依赖版本及完整性记录在 `tools/office-editor/package-lock.json`。

修改入口后，可以在依赖目录运行 `npm ci --ignore-scripts`，把两个 `*-entry.js` 复制到该目录并用 esbuild 编译。Word 入口以 `--bundle --minify --format=esm --loader:.woff2=dataurl --loader:.woff=dataurl --loader:.ttf=dataurl --loader:.wasm=dataurl --entry-names=word` 生成 `word.js` 和 `word.css`，并复制同版本 Core 发行文件中的 `dist/harfbuzz.wasm`。PPT 入口以 `--bundle --minify --format=esm --entry-names=slides` 生成 `slides.js`。两个入口都使用生产环境的 JavaScript 构建配置。
