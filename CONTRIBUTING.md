# 贡献指南

先用一个 Issue 说明希望解决的问题、复现步骤和期望行为。小修正可以直接发起 Pull Request。涉及隐私或安全的内容请走[私密反馈渠道](SECURITY.md)。

1. 从当前 `main` 创建分支。每个 Pull Request 尽量只解决一个问题。
2. 修改行为时补充回归测试和使用说明。在 Windows x64 运行 `.\build.ps1` 和 `node --test tests/DlcSdkChecks.mjs`。涉及本机连接或会话时，按[桌面回归说明](README.md#源码与验证)运行对应测试。
3. 在 Pull Request 里说明变更、运行环境、已执行的检查和仍未验证的部分。请使用合成样例，检查提交中没有真实配置、账号数据、访问令牌或构建输出。

提交前请确认有权按[项目许可证](LICENSE)提供自己的贡献。引入第三方内容时，请标注来源、版本和许可，并更新[第三方声明](THIRD_PARTY_NOTICES.md)。
