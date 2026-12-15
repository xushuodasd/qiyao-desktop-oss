# 七曜编程模式 Agent 审计

2026-11-30 · 源码基线 `9739aff` · 已核对远端 `origin/main` 为 `cbd9876`

[六项已复现问题的修复和验证](开发记录.md#2026-11-30-编程模式-agent-审计问题修复)

七曜已有一条完整的 Windows 本地代码交付链。主任务和编码子任务分别在独立工作树执行，子任务结果可逐文件审查和应用，合入前会在候选提交上运行真实 Git Hooks 和项目检查。当前最紧急的问题在交付末端。**配置 `trunk` 为默认分支时，七曜可返回成功并更新 `main`，同时把候选改动写进 `trunk` 检出的文件和索引。** 对话也能在需求仍待回答时发起合入。插话和恢复的缺陷会让更正在下一轮消失，或让尚未发出的写入被误记成结果未知。 [候选校验和发布](../host/CodingTaskGit.cs#L377) · [子任务使用说明](../README.md#编程模式)

对标以 Codex 的对话控制和工作树为主，采用 Claude Code 的项目指令、恢复与子代理、Cursor 的对话交互，以及 GitHub Copilot 云端 Agent 的交付权限作补充。结论依据七曜源码、可重复的本机用例和同类产品公开的行为契约。跨产品、跨模型任务成功率仍待同条件跑测。

## 已复现的问题

| 优先级 | 现象和影响 | 修复验收 |
| --- | --- | --- |
| **P0** | **默认分支、审批、Git 引用和实际检出不一致。** 宿主接受 `GitDefaults.MainRef` 对应检出，发布事务却更新 `refs/heads/main`。隔离用例让 `trunk` 与 `main` 共用起点，在 `trunk` 检出下交付一份普通文本。结果 `trunk` 引用未动，`main` 等于成功回执的提交，`trunk` 索引显示 `M  note.txt`。目标未检出时，临时工作树也硬编码为 `main`。审批和回执固定显示 `main`。 [检出识别](../host/CodingTaskGit.cs#L55) · [临时工作树](../host/CodingTaskGit.cs#L347) · [发布事务](../host/CodingTaskPublication.cs#L48) · [审批](../host/CodingTaskBridge.cs#L347) · [回执](../web/task-access.js#L69) | 任务登记、审批、候选、引用事务和最终回执使用同一目标 ref。覆盖目标已检出、未检出、`main` 不存在或同起点、生成审批后改设置。每例核对实际引用、索引和文件，未授权分支零更新。 |
| **P1** | **执行中提问会触发交付并结束当前任务。** 浏览器用模拟模型先修改文件，再询问是否更新文档。界面先显示检查合入审批。审批等待时输入 `Do not merge yet.` 保持原审批，插话队列为空。回复「取消」后才出现模型问题，原检查点已清除。 [模型结束判定](../web/pi-engine.js#L274) · [自动发起交付](../web/app.js#L2662) · [清除检查点](../web/app.js#L1681) | 增加可持久化的「等待回答」状态和可关联到当前任务的答复。该状态暂停依赖回答的操作及合入，允许继续独立只读工作。回答后从同一任务恢复，覆盖重启、拒绝和多子任务情形。 |
| **P1** | **插话修改的需求在成功完成后无法稳定传给下一轮。** 当前 Pi 回合可以读到更正，界面也会留痕。历史打包显式跳过该消息，完成时删除运行检查点。用「红色」开工、本轮更正为「蓝色」、模型仅答「已改好」模拟，下一轮历史只含「红色」和「已改好」。 [插话记录](../web/app.js#L2311) · [历史构建](../web/agent-harness.js#L97) · [任务成功收尾](../web/app.js#L1683) | 向下一轮提交当前回合已接受的原要求及按序修订。待处理、撤回和已取消的输入有各自的状态，引用跟随归属。同模型再问、重启后再问、上下文压缩后三个用例均保留最后的更正。 |
| **P1** | **停止时，零次写入也能留下未确认回执。** 工具意图先保存，此后检查取消标记。模拟在保存期间停止，写工具执行次数为零，恢复时却显示「没有收到执行回执」，并阻塞后续写入。 [写前检查点和取消边界](../web/pi-engine.js#L167) | 分别验证「取消发生在桥接派发前」「已派发但结果未知」「宿主已执行并有回执」。第一种允许继续执行，第二种先读回确认，第三种复用准确回执。每例核对宿主调用次数和文件状态。 |
| **P1** | **Git Hook 生成的修改可绕开审批文件清单。** 隔离仓库用普通 pre-commit hook 更新并暂存 `manifest.txt`。审批快照仅列 `note.txt`，最终提交包含两份文件。当前守卫能拒绝审批后、提交前的外部变化，也允许 Hook 修改候选树。 [审批快照](../host/CodingTaskGit.cs#L306) · [提交和候选检查](../host/CodingTaskGit.cs#L383) | 保留格式化和生成文件的 Hook。验证候选相对已审差异中新增文件或内容变化时，让用户看到实际 Diff。最终放行绑定经过检查的候选提交。 |
| **P1** | **对话内指定项目的复杂任务断线后无法继续。** 浏览器模拟从未绑定的对话输入带空格的绝对路径并新增模块，需求卡以「对话沙箱」确认。授权绑定实际项目后写入，再模拟断线，继续入口拒绝并要求恢复原项目目录。批准的项目转换已经记入运行检查点，需求卡仍保留之前的沙箱范围。 [需求确认](../web/app.js#L2518) · [工作树准备](../web/app.js#L1749) · [恢复校验](../web/app.js#L1560) | 在需求确认前读取真实项目证据，或在首次授权后校验并确认新范围。测试对话指定路径、工作树转换、断线和重启，拒绝中途切换到未经授权的项目。 |

## 插话、打断和审批

| 七曜现状 | 对标和可验收的改进 |
| --- | --- |
| **一个发送动作承担两种含义。** Pi 能接收本轮补充时进入当前任务，单次模型请求或既有队列时等到下一轮。已有消息 ID、顺序、撤回、草稿恢复及独立停止按钮。用户很难在发送前选定语义。部分官方模型只走单次对话，能调用工具的官方模型也可走 Pi。 [输入路由](../web/app.js#L2212) · [官方模型工具分流](../web/app.js#L2608) | 发送时明确提供「插入本轮」「排入下一轮」「停止」。回执显示已排队、已交付本轮及已撤回，产品对不能在当前轮插入的模型提前展示原因。自动化覆盖改模型、切对话、重启，以及过期任务 ID。Codex 桌面支持选默认方式并编辑队列，App Server 用预期回合 ID 拒绝过期插话。 [Codex 桌面对话](https://learn.chatgpt.com/docs/prompting#steering-and-queuing) · [Codex 回合接口](https://learn.chatgpt.com/docs/app-server#steer-an-active-turn) · [Cursor 投递事件](https://cursor.com/docs/agent-sdk/reference/sessions#track-which-follow-up-reached-the-agent) |
| **生效边界是整个工具批次。** 模拟模型在同一批次声明 A 和 B，A 执行时用户提出跳过 B，观测顺序为 A、B、插话。可写子任务批次又通过 `Promise.all` 等待全部子任务，每个子任务可执行多个窗口，当前没有父任务实时修订的输入通道。 [Pi 调度](../web/pi-engine.js#L260) · [批次执行](../web/vendor/pi/pi-core.js#L3546) · [父级等待](../web/coding-work.js#L97) | 普通插话保留安全边界。针对「暂停后续写入」「暂停合入」提供明确动作，验证收到后阻止下一条尚未派发的副作用。已派发的操作给出最终回执。父级暂停可传递至各子任务，界面区分等待生效、已暂停和已完成。Claude Code CLI 同样有工具批次边界，Cursor 文档按产品入口区分安全边界与中断。 [Claude Code 队列](https://code.claude.com/docs/en/interactive-mode#queue-messages-while-claude-works) · [Cursor 即时插话](https://cursor.com/docs/agent/overview#steer-a-running-agent) |
| **等待审批时，输入框优先消费审批答复。** 用户输入「先别合入，只跑测试」会收到只能回复同意或取消的提示。运行期间的暂缓合入还有一套特定词形规则，`hold off on merging` 不会设置宿主侧保护标记。 [审批答复](../web/app.js#L2820) · [发送路由](../web/app.js#L2361) · [暂缓合入判定](../web/app.js#L1693) | 在审批卡提供「暂停这项操作」以及「修改要求」，从普通输入区继续交谈。合入批准绑定具体动作、任务、目标提交、检查命令和批准 ID。高影响操作用明确确认，测试覆盖旧审批晚到、切换对话、用户改变范围。 [Codex 中断与审批接口](https://learn.chatgpt.com/docs/app-server) |
| **文件恢复和运行恢复各有入口。** 项目 Diff 支持文件及整批回退，子任务有结果与续跑入口。现有入口难以回答「回到某条消息前，哪些文件会回退」。本轮停止也有父子差异，父任务可保留继续入口，显式停止的子任务保留差异供审查。 [项目 Diff 操作](../README.md#编程模式) · [子任务状态](../web/coding-work.js#L76) · [续跑条件](../host/CodingWork.cs#L143) | 明确「暂停」「停止」「继续」「回退文件」「从此处分叉」的影响范围，显示会保留哪些修改和批准。Claude Code 的回退分别支持对话、文件或两者，Cursor 的检查点回退文件并保留对话。此项可以排在正确停止与恢复之后。 [Claude Code 检查点](https://code.claude.com/docs/en/checkpointing) · [Cursor 检查点](https://cursor.com/docs/agent/overview#checkpoints) |

## Skill、项目规则和对话判断

| 优先级 | 审查结果 | 对标和验收 |
| --- | --- | --- |
| **P1** | **仓库规则依赖模型临时发现。** 需求卡目前只把根目录的规则文件名交给模型。执行提示要求遵守项目约定，同时泛用提示把文件正文视为不可信数据。可写子任务收到任务描述与文件范围，缺少受控的仓库规则正文和适用路径。根规则、目录级规则及父子传递都需要确定性的加载入口。 [根目录扫描](../web/coding-workflow.js#L47) · [编程提示](../web/coding-profile.js#L13) · [文件信任提示](../web/app.js#L2643) · [编码子任务提示](../web/coding-work.js#L43) | 经用户信任的项目规则按适用目录建立优先级，记录来源、范围与版本。主 Agent 与子任务在首个相关写动作前能读取同一份有效规则。测试根规则和子目录覆盖、两个并行工作树、拒绝越界规则读取，以及仓库文本不能改变宿主权限。 [Codex AGENTS.md](https://learn.chatgpt.com/docs/agent-configuration/agents-md) |
| **P1** | **任务分流对关键词及句式敏感。** 直接调用分类器验证，「请分析这里是否需要重构，先别动代码」归入架构确认，「给所有旧订单补默认税率并重新写入」直接进入常规路径。常规编程运行仍向模型提供编辑、委派与合入工具，能否执行由各工具现有权限决定。 [分流规则](../web/coding-workflow.js#L17) · [编程工具注入](../web/app.js#L2640) | 提供明确可选的「只读问答／规划／执行」，默认自然输入仍按任务推断。显式只读和规划由工具权限约束。用复合意图、中英文同义句及真正需要澄清的任务验证。低优先级再加独立侧问，避免把「你做到哪了」误当任务变更。 [Cursor Plan Mode](https://cursor.com/docs/agent/plan-mode) · [Claude Code 侧问](https://code.claude.com/docs/en/interactive-mode#side-questions-with-btw) |
| **P1** | **已有 Skill 可读，部分步骤无法照做。** `read_coding_skill` 按需提供六个 Superpowers 指南，编码子任务的工具表没有它。调试指南引用的 `root-cause-tracing.md`、审查指南引用的 `code-reviewer.md` 未随内置文件提供，计划指南要求调用的 `executing-plans` 未进入可读目录，审查指南要求的 `general-purpose` 也不在七曜的审查角色中。 [供应的指南](../web/vendor/superpowers/skills.js#L3) · [内置技能目录和工具](../web/coding-profile.js#L3) · [子任务工具](../web/coding-work.js#L43) · [审查角色](../web/coding-subagents.js#L4) | 先补齐支持的依赖和角色映射。以真实工具表验证六个指南中适用于七曜的引用、技能和角色都能解析，并跟随锁定的上游版本。 |
| **P2** | **Skill 缺少可扩展的项目入口。** 扩展中心和编程内置 Skill 有独立入口。项目或用户 `SKILL.md`、明确点名、附属资源按需载入及所用版本的运行记录仍待建立。 [内置技能](../web/coding-profile.js#L3) · [扩展使用方式](../README.md#编程模式) | 共用一份可追溯的技能发现入口，保留内置指导的轻量体验。支持用户显式调用、模型自动选择、仅手动触发和父子按范围继承。验收显式命中、自动选择、错误绑定、未匹配任务和附属资源按需读取。 [Agent Skills 规范](https://agentskills.io/specification#progressive-disclosure) · [Claude Code 技能触发控制](https://code.claude.com/docs/en/skills#control-who-invokes-a-skill) · [OpenAI 技能评测](https://developers.openai.com/blog/eval-skills) |

## 工具权限、长任务和交付

- **工作树隔离与进程权限需要分别验收。** 七曜的文件工具核对路径和授权，命令有审批、超时及 Windows Job Object。审批文案也明确说明项目检查和 Git Hooks 按当前 Windows 账号运行，可访问本机文件及网络。Job Object 负责进程收尾。默认工作区沙箱、显式跨目录或联网升级、批准命令与实际进程约束的一致性，仍是 Windows 日常使用的 P1 能力差距。后续添加 Agent Hooks 时，先设计来源信任、作用范围和前置拒绝。 [路径与授权](../host/LocalOperations.cs#L93) · [进程启动](../host/ProjectCommand.cs#L68) · [审批权限说明](../host/CodingTaskBridge.cs#L354) · [Codex Windows 沙箱](https://learn.chatgpt.com/docs/windows/windows-sandbox) · [Codex Hooks](https://learn.chatgpt.com/docs/hooks) · [GitHub Copilot Hooks](https://docs.github.com/en/copilot/concepts/customizations/hooks)
- **交付保留七曜已有的优势。** 主任务和子任务的工作树隔离、审批快照、真实 Git Hooks、候选检查失败保护、子任务差异审核都可保留。确认过的必改文档目前只在答复生成时核对，合入可发生在核对前。交付证据应包含用户要求、候选 Diff、实际命令、目标分支、候选提交、退出码及验收项结果。验收项未完成时保留继续和审查入口。远端推送、合并及发布仍按仓库明确授权。 [文档核对](../web/app.js#L1657) · [自动交付时点](../web/app.js#L2662) · [交付实现](../host/CodingTaskGit.cs#L306) · [原生回归](../tests/CodingTaskGitChecks.cs#L655) · [仓库交付约定](../AGENTS.md) · [Codex 工作树](https://learn.chatgpt.com/docs/environments/git-worktrees) · [GitHub Copilot 云端权限](https://docs.github.com/en/copilot/concepts/security-governance-and-network-settings/risks-and-mitigations)
- **长任务需要可判断的结束条件。** 七曜主任务每阶段 16 轮，编码子任务 10 轮，有新结果时最多再跑两个阶段，并能从持久化进度恢复。计划进度、实际完成标准、用量以及暂停原因可以共用明确状态。完成要有实际产物和验收回执，预算耗尽进入暂停。子任务后续可增加等待依赖、定向补充和单独暂停，保持现有隔离与审查。 [主任务轮次](../web/app.js#L1593) · [子任务轮次](../web/coding-work.js#L57) · [Codex Goals](https://developers.openai.com/cookbook/examples/codex/using_goals_in_codex) · [Claude Code 子代理](https://code.claude.com/docs/en/sub-agents)
- **把常用的仓库证据做成低开销工具。** 目前文件查找按名称、文本读取分页、局部编辑要求原片段唯一，Agent 的 Git 检查工具返回状态。优先评估项目内正文搜索、带行号读取、差异读取和可核对的多文件补丁。验收跨文件找调用方、改名、冲突拒绝及失败后的原子性，并记录模型轮次是否下降。 [文件检索和编辑](../web/task-access.js#L421) · [Git 状态工具](../web/app.js#L1824) · [Cursor Agent 工具](https://cursor.com/docs/agent/overview#tools)

## 开发顺序

1. **先守住 Git 交付。** 固定一次交付的目标 ref，沿用现有候选检查和事务。用真实临时仓库锁住自定义分支和旧审批的行为，再修复界面、操作和回执的分支一致性。涉及历史配置时，检查默认 `main` 及旧任务能否继续。
2. **让用户的输入与执行结果可核对。** 统一对话、任务、回合、输入和工具回执的归属。由任务状态驱动发送、审批、子任务与重启恢复。第一批先修复已接受插话丢失和派发前取消，随后补独立插话／排队／暂停语义与子任务传播。
3. **统一仓库规则与 Skill 的装载。** 主 Agent 与各子任务共享经过作用域解析的来源记录。把项目指令、按需 Skill 和普通文件输出的权限职责落实在各自模块，保留宿主对实际动作的最终检查。并行推进 Windows 命令的权限隔离。
4. **做同题评测，再扩充交互。** 固定仓库起点、任务、权限和预算，先用模拟模型验证状态机，再用现有 BYOK 工具模型、支持工具的官方模型及纯对话模型验证能力分流。与外部产品对照时注明模型和版本，记录成功率、用户确认数、纠偏生效时间、额外写入次数、实际检查、恢复后重复副作用、时间和成本。分批覆盖只读问答、小改动、歧义需求、仓库规则冲突、子任务协作、审批中插话、工具前后断电、三次压缩和主分支并发漂移。仓库规则命中、未授权引用更新和重复副作用用确定性断言。 [Cursor Composer 评测设计](https://cursor.com/resources/Composer2.pdf#page=8) · [OpenAI 技能评测](https://developers.openai.com/blog/eval-skills)

## 验证记录

- 源码审计基线包含生成中补充与审批展示的本地提交。用临时 Git 仓库、模拟工具及本机模拟模型复现。历史的真实 DeepSeek 与 Qwen 验收覆盖两子任务、暂停、重启、检查失败及重试，当前基线的真实模型长任务和正式安装包仍待复验。 [既有验收](开发记录.md#2026-11-29-第二模型与桌面-os-契约联调) · [本地验收限制](开发记录.md#2026-11-30-生成中补充与-agent-续跑)
- JavaScript 与浏览器回归通过。编程路由首次并行运行在恢复场景的界面断言超时，单独以默认断言超时重跑通过。 [Pi](../tests/PiEngineChecks.js) · [对话历史](../tests/AgentHarnessChecks.js) · [输入与停止](../tests/AppUiChecks.py) · [编程路由](../tests/CodingTaskRoutingUiChecks.py) · [Skill、断线与预览](../tests/CodingProfileChecks.py) · [需求流程](../tests/CodingWorkflowChecks.py) · [子任务界面](../tests/CodingWorkUiChecks.py) · [官方模型](../tests/OfficialModelsUiChecks.py) · [OpenSpec](../tests/OpenSpecChecks.js)
- 用当前源码构建的 Windows x64 包通过 WebView2 启动自检和原生工作区回归，也通过本机模拟模型的需求流程、对话交付和子任务重启续跑。对话交付沿用开发记录中的 20 秒 Playwright 断言超时。 [原生工作区](../tests/Test-Workspace.ps1) · [需求流程](../tests/CodingWorkflowChecks.py) · [原生对话交付](../tests/CodingDialogDesktopChecks.py) · [原生子任务恢复](../tests/CodingWorkDesktopResumeChecks.py)
- 网络回归原命令受本机代理配置影响，回环请求失败。只为临时测试进程禁用 .NET 默认代理后通过。 [网络回归](../tests/NetworkChecks.py)
