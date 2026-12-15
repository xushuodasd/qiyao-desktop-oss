# 七曜官方 DLC 与云工作台设计

调研日期为 2026 年 11 月 26 日。「云值守工作台」是官方 DLC「七曜工作台」里的第一条验证场景，面向需要长期跟踪资料、整理更新和交付简报的个人或小团队。用户能打开网页工作区，使用 Agent 和可试跑的工作流。个人、团队及政企共同的产品范围见 [七曜平台架构](七曜平台架构.md)。

当前首个联调对象是隔壁研发组正在准备的轻量 Node 桌面。本页的开源项目与部署方案供选型参考。套件、工坊及两组之间的接入以 [DLC 架构与接入协议](DLC架构与接入协议.md) 为准。 [工坊开发与维护指南](工坊开发与维护指南.md)

## 开源项目核对

VanorOS 官网公开了网页使用入口。其 PyPI 维护者说明，当前发布的是名称占位包，尚无可运行实现，许可证将随源码发布。本次未找到可复用的 VanorOS 源码和许可。 [万佑智算官网](https://wanyouzhisuan.com/) · [VanorOS PyPI 发布说明](https://pypi.org/project/vanoros/)

| 项目 | 已核实的能力 | 七曜建议用法 |
| --- | --- | --- |
| daedalOS · MIT | 浏览器桌面、可拖动和缩放的窗口、任务栏、文件浏览。生产构建可静态导出。 | 首选交互参考。借鉴桌面、任务栏和应用入口，界面采用七曜主题和自有素材。 [功能和构建说明](https://github.com/DustinBrett/daedalOS#feature-overview) · [许可证](https://github.com/DustinBrett/daedalOS/blob/main/LICENSE) |
| Dockview 核心 · MIT | 浏览器窗口的拖动、悬浮、分屏和布局恢复。有独立的 JavaScript 包。 | 首选组件级试用对象，把七曜自己的对话、任务和文件作为面板装入开源核心。企业版另有商业许可。 [组件说明](https://dockview.dev/docs/overview/introduction/) · [许可证范围](https://dockview.dev/docs/overview/licence/) |
| OS.js · BSD 2-Clause | Web 桌面、窗口管理、应用 API、文件系统抽象。有 Node 服务端。 | 参考桌面应用注册和文件系统接口。直接复用前需验证所选版本在当前 Node 上的构建与运行。 [架构说明](https://manual.os-js.org/) · [安装说明](https://manual.os-js.org/install/) · [许可证](https://github.com/os-js/OS.js/blob/master/LICENSE) |
| OpenClaw · MIT | 可在持续供电的主机上运行 Gateway。Agent 的计划、运行状态及历史在 SQLite 中持久化。 | 最接近「Node 服务＋常驻 Agent」的对照。参考常驻、任务恢复和状态订阅，七曜仍用 Pi 作为执行引擎。 [远程运行](https://docs.openclaw.ai/gateway/remote) · [定时任务机制](https://docs.openclaw.ai/automation/cron-jobs/how-it-works) · [许可证](https://github.com/openclaw/openclaw/blob/main/LICENSE) |
| 腾讯 Octop · MIT | 自托管 Agent、Web 管理台、定时任务，默认 SQLite，多入口共用同一任务处理。 | 开箱形态最接近要做的后台工作台。参考任务、Agent 和产物的关系，复用前按具体模块和依赖核对。 [架构说明](https://github.com/TencentCloud/Octop#-architecture) · [许可证](https://github.com/TencentCloud/Octop/blob/main/LICENSE) |

MIT 和 BSD 2-Clause 候选均可评估用于闭源商用分发。实际引入时按锁定版本保留相应许可、版权声明与附带声明，分别核对依赖、素材和商标。 [MIT 原文](https://github.com/DustinBrett/daedalOS/blob/main/LICENSE) · [BSD 2-Clause 原文](https://github.com/os-js/OS.js/blob/master/LICENSE)

## 首发场景 · 云值守工作台

**首个交付场景。** 用户给几个公开资料源，说「每天早上跟踪更新，新增内容整理成带链接的简报」。只要运行主机在线，Agent 在用户关闭浏览器和电脑后继续按计划运行。第二天从七曜或浏览器打开工作台，就能看到简报、来源和运行结果。用户需要发送时，再从待确认入口核对后发送。

| 位置 | 首发功能 |
| --- | --- |
| 七曜扩展中心 → 官方套件 | 一张卡片展示交付场景、需要的运行位置和权限。安装后选择运行主机与模型，完成连接后打开工作台。 |
| 浏览器桌面 | 桌面快捷入口和可并排的窗口。首版提供 Agent 对话、任务、文件与产物、运行状态四个应用。七曜客户端也可打开同一个工作台。 |
| 工作台任务页 | 立即执行、安排时间、暂停、停止、查看结果及待确认事项。连接中或主机离线时给出真实状态。 |
| 运行主机 | 首版以用户自托管的 VPS 为基线，也可验证持续在线的 NAS。一个实例服务一个独立工作区。托管方案可以在自托管闭环验证后评估。 |

### 首版技术边界

- **秒开测两项。** 静态桌面先渲染，壁纸和次要窗口按需加载。首屏可操作时间与 Node 执行器接单时间分开测。首版先用已启动的服务承接任务，冷启动和重启恢复单独记录。浏览器关闭后由运行主机继续执行。若「开 Node」指为用户新建独立 Node 项目运行环境，另行评估 E2B Runtime 的快照启动，按 Linux/KVM 和运维成本单独选型。 [静态桌面参考](https://github.com/DustinBrett/daedalOS#production) · [E2B Runtime](https://github.com/e2b-dev/runtime#why-its-fast)
- **后端只保留任务所需能力。** 单个 Node 服务负责认证、文件与产物、任务状态和流式事件。首版用 SQLite 保存任务、执行记录与待确认状态，文件进持久目录。由服务管理器负责进程重启。服务空闲时等待任务，触发时才调用模型。 [常驻调度参考](https://docs.openclaw.ai/automation/cron-jobs/how-it-works) · [重启策略参考](https://docs.docker.com/engine/containers/start-containers-automatically/)
- **沿用七曜 Pi，给服务端接独立适配。** 当前 Pi 以浏览器包形式集成，模型请求和本机权限经过 Windows 宿主。原型先验证同版本 Agent Core 在 Node 中运行，复用工具定义、执行回执和任务状态约定。服务端密钥、文件目录和连接器授权独立配置。云端只访问用户选定的工作区和已授权资源。 [Pi 打包入口](../tools/sync-pi-engine.py#L41) · [七曜执行循环](../web/pi-engine.js#L48) · [现有运行环境](../README.md#助理引擎)
- **后台执行复用平台约定。** 按任务持久化和恢复约定扩展到 Node，统一运行 ID、检查点和审批状态。已确认的工作结果复用回执。状态无法核实的外部写入进入待核对。任务运行依赖部署主机在线。 [七曜平台架构](七曜平台架构.md)

## 官方 DLC 的共同规则

1. 每个套件要能说明它替用户完成什么，交付什么。它可以组合专用工作台页面、Agent、工作流、已审核工具和模板。套件安装后用示例数据验收一条完整任务。
2. 从现有扩展中心提供「官方套件」入口。列表展示名称和用途，详情提供安装或打开。安装确认只列出必要的运行位置、数据去向、权限和依赖。权限扩大时由用户确认。
3. 官方审核后签名发布。套件清单声明版本、最低七曜版本、入口、依赖、许可、权限和数据迁移。安装验证签名与兼容性，更新提供回到上一可用版本的路径。停用时停止计划与相关后台任务，卸载时由用户选择保留或导出产物。
4. 先用云值守工作台验证套件机制。「内容制作」和「研发交付」先以同一 DLC 内的场景预设和模板设计。 [交付场景库](七曜平台交付与验收.md)

## 原型验收

1. 从扩展中心安装，用一次连接设置打开工作台。分别记录首次访问、再次打开、预热接单和主机重启后的用时。用采样设备和网络条件定义「秒开」的目标。
2. 用已配置模型跑一条有真实来源的简报任务。关闭七曜、浏览器及用户电脑，持续观察服务器 24 小时。期间验证多次计划触发、手动停止和一次服务重启。重新打开后能看到计划、结果文件和来源。
3. 在任务执行中途断开连接，再从另一终端打开工作台。正确恢复任务状态。重启前成功保存的产物只出现一份。需要确认的外部操作保留在待确认状态。
4. 在测试工作区演练套件更新、回退、停用和卸载。核对产物可保留，计划不会继续触发，权限变化与实际行为一致。
