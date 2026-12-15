# 七曜 DLC SDK 0.1

这是七曜 DLC 的开发与联调工具包，支持 Node 22 及以上版本。包含 JavaScript API、TypeScript 类型、命令行工具，以及工作流与隔离页面示例。当前可校验、打包、检查及预览开发套件。正式安装、签名分发和公开工坊由七曜客户端及发布端实现。

## 独立安装和试做一个套件

维护者在本目录运行 `npm pack` 生成 SDK 压缩包。开发者可在任意 Node 项目里安装该文件。包中带有 `examples/briefing`，修改示例前先复制到自己的项目。

```powershell
npm install .\qiyao-dlc-sdk-0.1.0.tgz
Copy-Item -Recurse .\node_modules\@qiyao\dlc-sdk\examples\briefing .\my-briefing
npx --no-install qiyao-dlc validate .\my-briefing
npx --no-install qiyao-dlc pack .\my-briefing .\briefing.qydlc
npx --no-install qiyao-dlc inspect .\briefing.qydlc
npx --no-install qiyao-dlc preview .\briefing.qydlc
```

在浏览器打开预览命令打印的环回地址，按 Ctrl+C 结束。带套件预览功能的七曜验收版也可从「扩展中心 → 套件预览」打开同一个 `.qydlc`，查看页面正文、内容和权限，并把工作流导入为草稿。应用内只读预览使用七曜样式和常见 HTML 排版元素。打开画板后可用脱敏材料试跑。旧版客户端可先提取 JSON，再从「扩展中心 → 工作流」导入。

```powershell
npx --no-install qiyao-dlc extract-workflow .\briefing.qydlc briefing .\briefing.json
```

套件根目录的 `qiyao.dlc.json` 声明版本、入口、兼容性、依赖和权限。入口引用清单里的 `page` 或 `workflow` ID，文件用相对路径声明，`tool` 项只写已登记工具 ID。权限逐项声明 `action`、`resource`、`scope`、`execution`、`destination`。`compatibility.sdkMajor: 1` 表示清单使用第一版 SDK 接口。参考示例清单可配置数据迁移、固定依赖版本及能力需求。打包只读取声明过的普通文件。`.qydlc` 包中保存清单、文件内容及 SHA-256，整包也会输出摘要以供版本审核。签名认证由发布端处理。

## Node 运行协议联调

在七曜源码中运行 `node --test tests/DlcSdkChecks.mjs`，它启动临时环回服务并实测各操作。安装 Python Playwright 和 Chrome 后，可用 `python tests/DlcSdkUiChecks.py` 验证工作流导入与画板试跑。从 SDK 包中也可启动 `node node_modules/@qiyao/dlc-sdk/examples/runtime-fixture.mjs`，终端将给出临时地址、访问凭证和测试工作区 `demo`。这是内存测试服务，使用脱敏结果。服务端配对、长时持久化和模型接入由实际运行服务实现。

在受信任的 Node 进程使用 `RuntimeClient`，向构造函数传运行服务签发的 `token`。生产地址使用 HTTPS。仅本机测试用 `allowLoopback: true` 连接环回 HTTP。各方法接受 `AbortSignal`，暂停或改换目标时可取消请求。

| 客户端方法 | 联调端点 | 请求与响应 |
| --- | --- | --- |
| `capabilities` | `GET /v1/capabilities` | 返回 `instanceId`、`protocolMajors`、`capabilities`。 |
| `openWorkspace` | `POST /v1/workspaces/{workspaceId}/sessions` | 空对象请求，返回配对服务同源的 `url`，页面打开凭证短时且限用一次。 |
| `startRun` | `POST /v1/workspaces/{workspaceId}/runs` | 提交 `packageId`、`packageVersion`、`workflowId`、`requestKey`、`inputs`。返回快照。 |
| `getRun`、`events` | `GET {run}`、`GET {run}/events?after={sequence}` | 返回当前快照，或用 `text/event-stream` 推送同一结构的快照。 |
| `stopRun` | `POST {run}/stop` | 空对象请求，返回最新停止状态。 |
| `listArtifacts`、`readArtifact` | `GET {run}/artifacts`、`GET {run}/artifacts/{artifactId}` | 前者返回 `{artifacts}`，各项含 `id`、`name`、`mimeType`、`runId`。后者返回原始文件流。 |
| `decideApproval` | `POST {run}/approvals/{approvalId}` | 提交 `decision`（`approve` 或 `deny`）和先前收到的 `digest`，返回记录的决定。 |

`{run}` 是 `/v1/workspaces/{workspaceId}/runs/{runId}`。端点接受 `Authorization: Bearer <token>`。快照至少包含 `runId`、`state`、`sequence` 和 `at`。需要确认时附 `approval`，含 `id`、`action`、`target`、`summary`、`digest`、`expiresAt`。`sequence` 在同一运行内递增。客户端持久保存已消费序号，重连时传给 `events` 的 `after`。服务返回 `410` 时先取快照，再按新游标订阅。客户端会跳过重复或较旧的事件。

常用错误为 `unauthorized`（401）、`forbidden`（403）、`not_found`（404）、`conflict`（409）、`cursor_expired`（410）、`incompatible`（426）。请求失败后，读操作可以重试。重复启动时复用原 `requestKey`，审批重发使用同一个决定和摘要。

与实际 Node 桌面联调时，先核对配对鉴权、端点、能力清单以及状态映射。若实际服务使用不同路由，由双方确认适配方式和版本。SDK 当前使用上表的联调协议。
