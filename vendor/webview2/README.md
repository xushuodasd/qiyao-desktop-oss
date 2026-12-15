# WebView2 桌面依赖

这些文件从微软发布的 NuGet 包 Microsoft.Web.WebView2 1.0.4370.26 原样提取。SDK 管理程序集面向 .NET Framework 4.6.2，加载器面向 Windows x64。图形运行时由用户设备上独立更新的 Microsoft Edge WebView2 Runtime 提供。

包地址见 [NuGet 官方版本页](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4370.26)。

NUPKG 的 SHA256 为 `1c0dacac84b70109b3fd42f90c53a0ba942abc3a87590d7a4e0ccd86e4a06cf4`。构建脚本还会逐一校验三个 DLL 的 SHA256。三个 DLL 的 Authenticode 签名均由 Microsoft Corporation 签署。

| 包内路径 | 本目录文件 |
| --- | --- |
| lib/net462/Microsoft.Web.WebView2.Core.dll | Microsoft.Web.WebView2.Core.dll |
| lib/net462/Microsoft.Web.WebView2.WinForms.dll | Microsoft.Web.WebView2.WinForms.dll |
| runtimes/win-x64/native/WebView2Loader.dll | WebView2Loader.dll |
| LICENSE.txt、NOTICE.txt | LICENSE.txt、NOTICE.txt |

在包含 .NET Framework 4.8 和 Microsoft Edge WebView2 Runtime 的 Windows x64 上，从源码根目录运行 `powershell -ExecutionPolicy Bypass -File .\build.ps1`。构建使用本机 .NET Framework 编译器与上述固定版本 DLL，默认将结果写入 `dist\七曜`。

桌面端支持 `七曜.exe --smoke-test --data-dir <单独的验证目录>`。它加载真实 WebView2、打开打包的首页，并从页面调用原生桥验证往返。退出码 0 表示成功，详细结果写入验证目录下的 `desktop-smoke.json`。
