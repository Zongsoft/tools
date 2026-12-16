---
name: zongsoft-tools-deployer
description: 修改或审查 Zongsoft tools/deployer 的 .deploy 描述语法、变量与过滤表达式、路径/NuGet/delete 解析器、目录调节、目标框架就近选择、覆盖策略、部署命令或双语文档时使用；不用于 framework/upgrading 的进程外升级部署器。
---

# Zongsoft Tools Deployer

先阅读 [AGENTS.md](AGENTS.md)、[README.zh-Hans.md](README.zh-Hans.md) 和任务涉及的解析器、路径适配及命令入口。

## 处理流程

1. 从 `Program.cs`、`Deployer.Command.cs` 确认参数如何进入变量集以及默认 `.deploy` 的处理。
2. 从 `Deployer.cs`、`DeploymentContext.cs` 跟踪章节目标、条目执行顺序、计数和错误输出。
3. 语法或解析问题读取 `DeploymentEntry.cs`、`DeploymentResolverManager.cs` 和对应 resolver；不要只修 README 示例。
4. 路径选择问题读取 `DeploymentUtility.GetFiles`、`NugetAssets.ResolveLibraryPath/GetPackageFiles`和 共享 `Utility.cs`。
5. NuGet 问题读取 `NugetResolver.cs`、`NugetUtility.cs`、`NugetGraph.cs`、`NugetAssets.cs`、`NugetRuntime.cs`，分别检查编排、包访问、版本求解、资产选择和 RID 回退。它们是独立类型；Graph 每次求解新建实例，资产展开用显式栈保持先根后依赖顺序。

工具通过共享 Utility 显式启用 TemplateEvaluatorOptions.Fallback；同一命名空间按来源顺序查询，全部未找到才逐级进入父命名空间及全局；没有额外的命令描述符默认值层。原始值读取、递归模板和指令参数评估使用同一设置。Profile 变量视图不自行展开模板。

## 必守语义

- 条目省略解析器名时直接使用 `path` 进行本地路径解析，解析器名不区分大小写；`nuget` 下载并解析包；`delete`/`remove` 删除目标文件且不接受目标路径部分。
- 源路径支持 `*`、`?`、`**`，目标路径由章节目录和条目目标共同决定。
- 显式 NuGet 缓存路径由 NugetAssets.ResolveLibraryPath 调整 lib 框架目录，路径内框架优先于 Framework 变量，保留后续路径和通配符后缀；仅检查缓存根以内的路径，根外或无匹配时保留原路径。普通包资产已选择框架，枚举时使用 resolveLibrary: false，内容中的 lib 子目录按普通目录处理。
- `DeploymentEntry.Get` 在首个模板之前识别解析器前缀，`${...}` 中的命名空间冒号不作为解析器分隔符；没有冒号时名称为 `path`。GetResolver 对 null、空字符串和纯空白名称返回默认路径解析器，这是功能约定；未知名称返回 null。Windows 字面绝对路径使用 `path:D:/...` 或 `path:D:/dir/files.ext`，也可用变量/相对路径，不要把盘符误当解析器。
- 条目过滤支持变量存在、否定、候选值、`&`/`|` 组合以及目标框架版本比较。
- 变量支持 `${name}`，名称按 Core 标识符规则解析，配置及命令选项查询不区分大小写，系统环境通过 `Variables.Environments()` 实时读取且按平台规则比较；每一级命名空间按命令选项、`appsettings.json`、source 直属 `.env`（含显式导入）、环境变量顺序查询，首个命中即生效，JSON null 也会阻止回退。共享 Utility 使用 Profile.Load 读取直属 `.env`，章节层级以点号连接为命名空间，条目名中的点号和连字符改为下划线；同次命令所有清单共用变量，不搜索子目录。
- 变量值按需递归展开，循环、缺失及超过 64 层失败；`output` 先用全部命令选项、环境变量及 `.env` 定位，再加载目标配置，不受选项遍历顺序影响。
- 所有变量（包括 `framework`）统一遵循首个命中生效：null、空字符串、false 和 0 都不会触发下层回退。只有未提供该值时才继续查找；需要有效值的业务操作负责校验并在无法继续时报告错误。
- 未指定 NuGet 包内路径时优先处理根 `.deploy`；否则先统一求解普通根包依赖闭包，再选择目标 RID/TFM 的托管、原生和内容资产。默认/自定义依赖忽略前缀不区分大小写，明确根请求不受过滤。
- 普通 NuGet 根请求在一次命令内统一求解，根版本固定，依赖选择满足全部范围的最低可用版本；无解与循环失败。同目标同内容的包资产去重，不同内容报冲突；显式 delete 保留顺序。该求解不等于完整 MSBuild restore。用最终文件版本和宿主首次调用验证。
- `overwrite` 支持 `alway`（始终覆盖）、`never`（仅复制目标不存在的文件）、`newest`（普通文件按源修改时间判断，模板按生成内容判断），默认值为 `newest`。
- 普通路径、`path:` 和命令行入口清单默认可选。缺失的文件和清单计入跳过并输出警告，quiet 模式也输出，报告保留诊断。覆盖默认 `.deploy`、目录参数及包内清单引用的可选文件。NuGet 包缺失、无效变量或语法、失效链接、访问错误及计划生成后的源变化仍须失败。
- 解析器选项统一由 `DeploymentEntry` 解析，`resolver(option1,option2):argument` 只接受无值选项。名称不区分大小写。按名称选择解析器，解析器在展开文件、访问包源或登记操作前校验 `Options`。验证空项、未知选项、INI 等号误用、命名空间冒号和含括号的普通路径。
- `path(required):` 只在清单内对过滤命中的路径条目生效，命令行入口不解析该语法。必需路径至少选中一个可部署文件或清单，检查目录通配加固定文件名时的部分匹配、零匹配和排除项。子清单内的声明及 `#@import` 规则独立。

## 安全验证

检查 Cake 还原、编译和测试使用同一 `Configuration`（来自 `--compilation`）；测试项目只从 `test/*.csproj` 收集，避免执行构建输出中的副本。测试项目通过主项目获得 Core 依赖，不单独引用本地 Release DLL。

创建独立临时源目录和目标目录，确保目标解析后的绝对路径仍位于临时根下，再覆盖：

- 普通文件、目录和通配符复制；
- 变量替换与真假过滤分支；
- 三种覆盖策略和 `delete`；
- 本地可控 NuGet 包、依赖忽略和多目标框架选择；
- 缺失文件、无效语法、下载失败和路径冲突。
- 在有效复制、覆盖和删除之后分别声明缺失的必需文件、清单和通配模式。预演和实际执行都要核对退出码、控制台与报告中的缺项位置、`Succeeded` 以及目标目录和已有文件保持不变。

先构建 `Zongsoft.Tools.Deployer.slnx`，测试项目为 `test/Zongsoft.Tools.Deployer.Tests.csproj`，覆盖 net10.0/net11.0。使用可重复的隔离测试；不要以真实应用部署代替测试。不要使用真实私有源凭据或运行发布推包。

命令支持管道与重定向，输出使用 TextWriter。失败返回非零退出码；预检查失败时不写目标，执行阶段失败停止后续操作。默认覆盖为 newest，正常跳过/删除单独统计。

部署会话持有计划和活动清单栈；包缓存以变量上下文隔离，每次会话重置。目标写入须位于 output 内，拒绝链接路径；本地读取源可以位于根外。嵌套 .deploy 和 #@import 均检测循环。

布尔开关由 `Deployer.Switches` 集中列出，先展开再用 `Zongsoft.Common.Convert.TryConvertValue<bool>` 校验。覆盖裸开关、模板取值、非法值阻止写入与删除，`overwrite` 仍为枚举。dry-run/offline/explain/report、lockFile/locked、previous/prune 的行为见双语 README。只在用户指定 prune 且有前次成功报告时清理未修改的自有文件；Duplicate 是无操作记录，Copy→Delete 的最后有效操作会撤销所有权。dry-run 不写目标，但显式报告可写，在线解析可写缓存。日志、错误原因和报告保留原文，不执行脱敏替换；主命令的 explain/detail 输出操作及其来源。

真实宿主验证需要用户明确指定样例与操作范围；部署、Cake 构建和打包分别验证，记录实际执行范围与结果。

## 实现与代码约定

类型的 XML 注释说明主要功能与职责边界；流程注释重点解释回溯、状态隔离、执行顺序和所有权等不直观约定。访问级别遵循最小可见性，类内实现保持 private，跨类型生产协作才使用相应入口，不为测试扩大访问范围。

实现细节见 [中文](docs/implementation.zh-Hans.md) / [English](docs/implementation.md)。优先复用 Core 与 NuGet API。Core Profile.Directives 默认登记 ImportDirective，ProfileReader.Session 管理递归状态，ProfileReader 仅解析单个来源，ProfileOptions.Directives 按名称配置 ProfileDirectiveOptions；ImportOptions.MaximumDepth=0 使用默认 64，根文件计一层，循环检查独立。Loading/Loaded 文件回调覆盖根及子文件；Directives.Processing/Directives.Processed 指令回调支持 Argument 改写及 Handled 接管，原始注释仍用于保存。deployer 在 Loading 中仅对 Referer 非 null 的来源记录哈希，根描述文件单独记录，并在 Directives.Processing 中求值指令参数；采用默认导入行为允许缺失文件。根读取固定集合、选项及委托快照，异常终止并清理。合并按读取顺序替换有效引用并保留声明，deployer 不调用保存入口。

RID 资源使用 src/Resources/ 中固定的 dotnet/runtime v10.0.0 图谱，禁止从 MSBuildToolsPath 或运行机器 SDK 目录取图谱。图谱及许可证等第三方文件保留上游原始字节，不转换换行、编码或缩进；.gitattributes 的 -text 防止 Git 自动转换。更新快照时同步双语实现文档的版本/哈希及上游许可证，核对上游原件哈希并验证竞争候选顺序。通用包版本在仓库根 Directory.Packages.props 维护，NuGet.* 专用依赖在本项目通过 VersionOverride 维护。

非测试手写 C# 文件包含既有 /* */ 版权头，使用 Tab/CRLF。沿用中文 #region 分区，按字段、构造、属性、方法或职责组织；展开一行多语句并在方法阶段之间留空行，不使用 using 类型别名；#endregion 前不留空行。DeploymentPlan.Operation 和 DeploymentPlan.Package 嵌套于所属计划，分别保存在 DeploymentPlan.Operation.cs、DeploymentPlan.Package.cs；DeploymentSession 独立维护，NugetRuntime 专管 RID 适配。README 引用 docs 的中英文实现文档，文档及图谱许可证随工具包分发。
资源维护：中性 Resources.resx 使用 ResXFileCodeGenerator 生成 Resources.Designer.cs；修改中性/中文资源后在 Visual Studio 运行自定义工具。调用处直接使用 Properties.Resources 的生成属性，使用 string.Format 格式化模板。卫星资源不生成第二套同名访问类。dotnet build 不自动触发该 IDE 自定义工具，提交生成输出时只允许空白规范化，不手写属性。

## 本地搜索

本地通配搜索统一调用 Core Searcher.Search，以 Searcher.Target 指定 Files、Directories 或 Both（默认），链接以逻辑名称匹配，内容取实际目标。独立选中的目录链接可展开，载荷内部目录链接跳过，文件链接保留名称并读取目标。INI/.deploy 按逻辑来源解析相对路径。详细规则见[本地搜索与源链接](docs/implementation.zh-Hans.md#本地搜索与源链接)。

代码规范采用 `Zongsoft.CodeAnalysis`，版本由仓库根 `Directory.Packages.props` 管理，检查方法与 SDK 要求见 [仓库规范](../AGENTS.md#代码规范检查)。

## 源目录与配置模板

- 输出目录参数与上下文统一使用 outputDirectory/OutputDirectory；条目、操作及报告中的输出路径使用 Output。Deployer.Output 是诊断流，不是文件路径。

- `--source` 自身相对于调用目录，只用命令选项及系统变量定位；存在性验证后固定为本次工作源。共享 Utility 只加载该 source 的直属 `.env`（含显式导入）。
- `--output` 及命令行本地相对输入、report、lockFile、previous、NuGet 缓存/本地包源相对于 source；`.deploy` 内部及 import 引用基准保持声明文件目录。
- scheme/environment/network 是用户变量；方案导入顺序由 `.env` 的 `#@import` 和声明顺序决定，工具不得固化方案层级。其他目录的配置只通过显式 `#@import` 导入，不搜索父目录或子目录。
- `template:` 复用文件源搜索及 Core TemplateEvaluator，在计划阶段生成 UTF-8 内容；默认文件名去掉末尾 `.template`，可显式重命名。`.env` 不部署。
- 显式模板源缺失或求值失败阻止写入；普通可选路径保持跳过。newest 对 Render 比较内容，其他文件按时间。生成内容摘要参与锁比较，Render/Unchanged 纳入 previous/prune 所有权；载荷字节不写入报告。
- XML 注释按类保持公共成员完整，不能仅注释新增属性；遵循 `D:/Zongsoft/guidelines`。

输出逻辑统一复用仓库 `.shared/Utility.Output.cs`：FormatOutput/FormatError 负责格式化，WriteOutput/WriteError 负责终端与文本写入器分流，HandleFailure 负责命令异常输出和已处理标记；各工具只决定退出码和业务诊断，不另建相同的包装层。用 Core CommandOutletContent 分段保存正文和参数：警告为暗黄色正文配粗体青色参数，错误为暗红色正文配粗体紫色参数。追加内容时从 Last 节点追加。Terminals 负责颜色；重定向和调用方提供的错误写入器保留原通道及纯文本；不要把 ANSI 序列写入报告或诊断回调。

帮助语法统一使用共享 FormatHelp/HighlightSyntax，计时统一使用 MeasureOutput，不在各工具复制正则、计时器或颜色拼接。帮助入口在业务解析之前处理，返回 0 且不读取 .env、不写入产物；测试须验证重定向为纯文本、所有语法片段保留，以及耗时仅输出一次。计时文案由各工具资源提供，资源访问属性通过 ResXFileCodeGenerator 生成。

部署模板中的 `\${this...}` 留给 Packager 的绑定提取阶段；deployer 仅展开本阶段变量并保留后续表达式。示例见 [应用网络绑定](../packager/README.zh-Hans.md#application-bindings)。DeploymentPlan.Operation 与 DeploymentPlan.Package 归所属计划；调整类型归属时同步解析器、会话、锁定读取和双语实现说明，保持报告及锁文件字段语义。
