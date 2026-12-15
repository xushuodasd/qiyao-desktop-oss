# PowerPoint 预览来源

- [@office-kit/pptx 0.30.0](https://www.npmjs.com/package/@office-kit/pptx/v/0.30.0)，MIT，见 `LICENSE-pptx`。
- [@office-kit/pptx-preview 0.23.0](https://www.npmjs.com/package/@office-kit/pptx-preview/v/0.23.0)，MIT，见 `LICENSE-pptx-preview`。
- [fflate 0.8.3](https://www.npmjs.com/package/fflate/v/0.8.3)，MIT，见 `LICENSE-fflate`。

这三个固定版本先用 npm 注册表的 SHA-512 校验，再通过 esbuild 0.28.2 打包。入口从 `@office-kit/pptx` 导出 `loadPresentation` 和 `getSlides`，并从 `@office-kit/pptx-preview` 导出 `renderSlideToSvg`。编译参数为 `--bundle --format=iife --global-name=QySlideEngine --platform=browser --target=chrome120 --minify --legal-comments=inline`。

`office-kit.bundle.js` 的 SHA-256 为 `dd9deeb9838eef2a0cc830757b9f16b9924e9f81a11dc407c0c1b327be8226a8`。

七曜的 `viewer.html` 和 `viewer.js` 在独立 WebView2 中运行。渲染结果作为图片显示，查看演示稿时不会联网加载资源。
