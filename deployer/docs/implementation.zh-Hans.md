# 实现细节

[English](implementation.md) | [简体中文](implementation.zh-Hans.md)

本文说明源码的职责、处理顺序和维护约束。使用语法与选项见 [README](../README.zh-Hans.md)。

## 入口与职责

`Program.Main` 使用 Zongsoft.Core 的 `CommandLine` 解析命令，建立取消令牌，并调用 `Deployer.CreateEvaluator` 与 `DeployManyAsync`。没有参数时读取source 直属的 `.deploy`。正常结果退出 0，失败退出 1，取消退出 130。执行不依赖交互控制台句柄，日志输出到 `TextWriter`。

| 文件/类型 | 职责 |
| --- | --- |
| `Deployer.Command.cs` | 组合变量，定位目标应用配置。 |
| `tools/.shared` 链接源码 | `Utility.cs` 与本项目的 `partial Utility` 合并编译，组合 Core 变量来源并提供命令辅助方法；`ArtifactPublisher` 统一管理暂存与发布，部署复制和报告写入使用其单文件原子替换。单独指定的开关直接启用。计划开始前，八个布尔选项先展开再通过 `Zongsoft.Common.Convert.TryConvertValue<bool>` 严格校验。枚举使用 Core 转换。 |
| `Deployer.cs` | 管理一次调用、遍历清单、收集请求及预检查错误。 |
| `DeploymentSession.cs` | 持有本次计数、活动清单栈、包请求、选中版本和展开暂存列表。 |
| `DeploymentPlan.cs`、`DeploymentPlan.Operation.cs`、`DeploymentPlan.Package.cs` | 保存计划、操作来源、包版本与哈希；操作及包选择嵌套于 DeploymentPlan，使用对应的分部文件。 |
| `Deployer.Execution.cs` | 验证目标冲突、锁与历史记录，然后执行操作。 |
| `DeploymentResolverBase`、`DeploymentResolverManager`、`NugetResolver` | 将本地文件、delete/remove 和 NuGet 条目转换为计划。 |
| `DeploymentPath` | 验证目标边界、拒绝写入链接路径，并提供部署清单路径标识。 |
| `NugetUtility` | 包源、元数据、版本、下载、缓存路径及包摘要。 |
| `NugetGraph` | 一次依赖求解的根请求、约束、候选回溯及循环诊断。 |
| `NugetAssets` | 显式缓存路径适配及 TFM/RID/内容资产选择。 |
| `NugetRuntime` | 固定 RID 图谱、平台/架构别名及回退链。 |

`Deployer` 对同一实例的并发调用报错；顺序调用创建新会话并重置该变量上下文的包缓存。`DeploymentCounter` 分别记录复制成功、跳过、删除和失败。预演不把计划文件计为实际复制。

## 复用现有库

Release 引用 Zongsoft.Core NuGet 包，Debug 配置引用本地 Core 程序集；NuGet.* 版本在本工具项目中通过 VersionOverride 维护；Core、测试和分析器版本由仓库根 Directory.Packages.props 统一管理。

| 能力 | 复用接口与本工具保留部分 |
| --- | --- |
| 命令行 | Core `CommandLine.Parse/Get`；工具只组织选项、退出码和取消。 |
| 变量来源与评估 | Core `Variables` 保存原始值，`Profile.ToVariables()` 提供配置视图，`TemplateEvaluator.Providers` 表达优先级。 |
| INI 清单 | Core `Profile`、`ProfileOptions`、`ProfileContext` 及章节/条目集合负责 INI 解析。 |
| 本地化 | `ResXFileCodeGenerator` 生成 `Properties.Resources` 强类型属性；调用处直接取属性并使用 `string.Format` 格式化；日志和报告保留原始消息。 |
| 包元数据和内容规则 | NuGet `NuspecReader`、`PackageIdentity`、`VersionRange`；`GetContentFiles` 在每次包资产展开时读取一次规则。 |
| TFM | NuGetFramework 表达框架身份，其框架/平台版本使用 System.Version；NuGetVersion 和 VersionRange 表达包版本与约束。包括 ^ 在内的显式框架过滤规则与资产的最近兼容组选择分别处理。 |
| RID | NuGet `JsonRuntimeFormat.ReadRuntimeGraph` 加载图谱，`RuntimeGraph.ExpandRuntime` 提供回退候选。 |

Core 通过 Profile.Directives 全局登记指令实现，ProfileReader 解析单个来源，ProfileReader.Session 调度指令并提供循环和深度检查。ProfileOptions 提供按名称索引的 Directives 及文件回调 Loading/Loaded；集合提供 Processing/Processed 和指回所属 ProfileOptions 的 Options。deployer 在 Loading 的 Referer 非 null 时登记导入文件哈希，根描述文件单独登记。appsettings 点号键、目标边界、链接拒绝和文件所有权由部署工具处理。

## 从清单到执行

1. **准备变量与会话。** 验证覆盖策略和布尔选项，确定目标根；locked 模式先读取锁文件。
2. **解析全部输入。** 展开章节与条目，收集文件、删除项和普通 NuGet 根请求。先检查过滤条件，再替换有效分支中的变量。
3. **求解包依赖。** 统一处理同次命令中的普通根包，选出满足约束的依赖闭包。
4. **展开包资产。** 将包占位操作替换为实际文件操作，保留原清单顺序和来源。
5. **验证计划。** 检查路径、源文件哈希、重复/冲突目标、报告路径、版本锁和旧文件所有权。任一预检查失败都不进入目标文件执行。
6. **执行或预演。** 正常执行前再次检查目标路径与源哈希；预演只保留计划。完成或失败均可写显式报告。

解析和在线求解阶段可能下载到 NuGet 缓存，因此 dry-run 不表示完全不写磁盘。`offline=true` 使用已解压且有有效 nuspec 的本地缓存；缺包失败。

### 必需输入与可选输入

清单条目先检查过滤条件，再由 `DeploymentEntry.Get` 将解析器前缀拆为 `Name` 和 `Options`。选项用逗号分隔，去除两端空白后保存为不区分大小写的只读集合。解析器按名称查找，`IDeploymentResolver.ResolveAsync` 通过条目接收选项。文件源解析器在构造时声明支持的选项，枚举或访问包源之前校验。删除解析器登记操作前也执行校验。默认路径解析器的同一个实例处理 `path:` 和 `path(required):`。

`DeployManyAsync` 将入口清单作为可选路径传给 `PlanManifestAsync`，目录参数仍选择直属的 `.deploy`。`required` 仅作用于当前条目。选中子清单后，该子清单本身必须可读，其中的条目独立声明是否必需。Profile 导入规则保持不变。

`PlanSourcesAsync` 在同一次枚举中判定整条路径是否匹配。目录通配符后接固定文件名时，`GetFiles` 可能为多个目录返回不存在的候选路径。必需项忽略这些候选，排除 `.env` 和空的 `_._` 后至少要找到一个文件。子清单自身算作匹配，即使没有产生复制操作。空路径在搜索前报错，避免把声明目录当成输入。

`DeploymentPath.IsMissing` 区分普通缺失、访问错误与失效链接。缺失的可选文件或清单计入 `Skipped`，警告写入输出和 `Diagnostics`，quiet 模式也显示。缺失的必需项计入 `Failures`，清单条目错误包含声明文件、从 1 开始的行号以及展开后的路径或模式。预演和实际部署使用同一失败判断，跳过执行并保留失败报告。显式模板缺失、包解析失败、无效输入和计划生成后的源变化仍然失败。

## 变量、清单与路径

`DeploymentEntry.Get` 在模板表达式之前识别解析器前缀，`${...}` 内的命名空间冒号不作为解析器分隔符。没有冒号的条目直接使用 `path` 名称。`DeploymentResolverManager.GetResolver` 将 null、空字符串及纯空白名称解析为默认路径解析器；`path`、`template`、`nuget` 和 `delete`/`remove` 按不区分大小写的方式匹配，未知名称返回 null。空名称选择默认路径解析器是其功能约定。默认路径解析器自身的 Name 为空字符串，`path` 是选择该实例的解析器名。Windows 字面绝对源路径使用 `path:D:/dir/files.ext`，避免盘符被解析为解析器名；相对路径可以省略前缀或显式使用 `path:`。

变量遵循 Core 模板标识符与命名空间规则，配置及命令选项查询不区分大小写，系统环境遵循平台规则；覆盖顺序为环境变量、source 直属 `.env`（含显式导入）、目标应用 `appsettings.json`、命令选项。先用环境变量、`.env` 及全部命令选项递归展开 `output`，定位目标目录后加载其配置；最终变量保留原始值并按需递归展开，不受选项遍历顺序影响。缺失、循环或超过 64 层的已引用变量失败，未使用的变量不提前解析。先展开布尔、枚举等选项值再转换；`expansion` 按实际布尔值工作，无法转换的 `verbosity` 会报错。枚举选项沿用 Core 的转换规则，不额外检查枚举成员是否已定义；调用方应提供有效枚举项。JSON 支持注释和尾随逗号；嵌套对象和数组生成 `Database_Name`、`Items_0_Name` 等键。

共享 `Utility.LoadEnvironmentProfiles` 只用 `Profile.Load` 加载 source 直属 `.env`，其他文件由 `#@import` 显式导入，不搜索父目录或子目录。根条目属于默认命名空间，章节层级以点号连接为命名空间，条目名中的点号和连字符改为下划线，保留 Core 解析、空值和导入语义。仅跳过打开阶段的缺失文件；读取、权限及解析异常直接传播。每次调用独立加载，嵌套清单不重新加载，不修改进程环境变量。

变量契约使用 `Zongsoft.Common.IVariables`。显式命令选项及工具计算值保存在 Core `Variables` 中，`.env` 保留 `Profile.ToVariables()` 视图，系统环境直接使用 `Variables.Environments()` 实时读取，不复制、不改写名称或值。环境来源只提供默认命名空间，Windows 忽略大小写，Unix/Linux 区分大小写；参与模板的路径值使用 `/`，其余转义遵循 Core。`TemplateEvaluatorOptions.Fallback` 显式设为 true；同一命名空间按 Providers 顺序查询，全部未找到才逐级进入父命名空间及全局，最后允许来源自身已声明的默认值。首个命中即生效，包括 null。AppSettingsUtility 将对象与数组展开为变量名时保留显式 JSON null。指令参数评估沿用父评估器的 Fallback、Recursive、Culture 和 MaximumDepth；不带命名空间的模板无需额外语法。默认空间用 `${name}`，具名空间用 `${io.rustfs:access_key}`；章节层级以点号连接，条目名及命令选项名中的点号和连字符转换为下划线，非法配置名称不提供变量，配置名称冲突仅在查询时失败。

模板直接通过 Core `TemplateEvaluator.Evaluate` / `TryEvaluate` 求值，启用 `Recursive`，默认上限为 64（根模板和递归字符串均计层）。所有输入遵循 Core 转义；`\${name}` 输出字面引用，`\\` 输出字面反斜杠。路径优先使用相对路径，绝对路径使用 `/`，例如 `../.shared/${product}.env` 或 `D:/deploy/${scheme}`。未知变量、循环和深度超限按 Core 错误契约处理。

`.env` 的指令参数通过 `Directives.Processing` 求值，查找顺序为显式选项、当前文件已读内容（含已完成导入）、环境/默认值。不读取后文，不隐式查找导入父文件的局部变量。制作清单的回调先查本次命令的实际值，再查当前 Profile，全部未命中后才查描述符默认值。每条 import 使用完整参数导入一个文件，原始声明和条目值不被模板结果改写。Profile 只负责读取和导入，模板评估由工具显式发起。

所有变量（包括 `framework`）统一遵循首个命中生效：null、空字符串、false 和 0 都不会触发下层回退。只有未提供该值时才继续查找；需要有效值的业务操作负责校验并在无法继续时报告错误。

Core `TemplateEvaluator` 处理 `${name}`，保留 URL 中的斜线。部署路径展开发现未定义变量时报错；被过滤掉的分支无需提供变量。过滤组合保持从左到右求值，源过滤与目标过滤都必须满足。

通用过滤解析、存在/否定、逗号候选值匹配及逻辑组合由 [.shared/FilterExpression.cs](../../.shared/FilterExpression.cs) 提供，并与 Packager binding 筛选共享。Utility.Requisition 继续提供 deployer 变量/选项查询和 framework 专用比较；不把 NuGet 框架比较带入通用过滤器。所有条件均求值，& 与 | 没有独立优先级；既有 .deploy 外层过滤语法不变。

`NugetAssets.ResolveLibraryPath` 集中处理显式缓存路径的框架适配：只解析相对 NuGet_Packages 根的路径，识别 lib 目录；路径内的框架优先于 Framework 变量，通过官方 NuGetFrameworkUtility.GetNearest 选择最近框架并保留后续子路径。根外、未指定目标框架或无适用目录时返回原路径。

`DeploymentUtility.GetFiles` 先展开包目录并适配框架，再用 Core Searcher 搜索目录及文件，捕获信息用于保留目录后缀。`GetPackageFiles` 的资产目录已完成 RID/TFM 选择，传入 resolveLibrary: false 直接枚举，避免重复框架匹配；content 中名为 lib 的子目录不会被重新解释为框架入口或产生额外文件。

glob 的 `**` 匹配零层或多层目录，`?` 匹配目录名中的单字符；展开时保留目标相对结构，并跳过目录链接遍历。Core Searcher 返回逻辑路径及通配捕获，部署适配层据此生成目标后缀。

目标路径先绝对化，再以相对路径验证其位于 output 内；写路径及其祖先拒绝 reparse point，包括悬空链接。源文件可以位于目标根外。清单源路径通过解析链接取得标识，活动栈检测直接/间接循环，最大深度为 64；重复清单在前一次展开完成后可用于另一个目标目录。`#@import` 有独立活动集合，并将实际读取的导入文件纳入哈希。Core 跳过缺失的可选 import。

## 包版本与资产

NugetUtility、NugetGraph、NugetAssets、NugetRuntime 和 NugetResolver 各自承担独立职责。每次求解创建私有 NugetGraph 实例；回溯分支复制选择表，有序活动链用于循环诊断。NugetResolver 使用显式栈展开已求解的依赖，保留先根后依赖的深度优先顺序，并在资产枚举中检查取消。托管与原生资产共用 RID 遍历，但各自独立选择回退组。

类型的 XML 注释说明职责，关键流程注释记录顺序与状态边界。构造、搜索、约束收集、框架匹配及缓存细节保持私有；内部入口仅用于生产组件协作，不为单元测试扩大可见性。测试通过实际部署与包访问入口验证行为。

NugetUtility 管理以本次评估器实例为作用域的包访问缓存；键同时包含包源、绝对缓存根、离线与预发布模式，切换这些配置不会复用其它上下文的结果。依赖回归通过实际部署入口检查计划和输出文件。

普通根包版本固定；依赖按所有已知版本范围筛选，优先选最低可用版本，并回溯解决后续冲突。无解、循环或搜索上限触发错误。当前上限为 10,000 次搜索、512 个选中包；不同 TFM 的约束均参与检查。

默认忽略 `System.`、`Microsoft.Extensions.`、`Zongsoft.` 传递依赖，自定义前缀追加并忽略大小写；明确写出的根请求不被忽略。未固定版本默认不选预发布，`prerelease=true` 或依赖明确要求预发布下限时允许预发布候选。

这个求解器处理部署文件集合，不执行 MSBuild/buildTransitive，也不实现完整 restore 的全部冲突消解规则。插件目录不同不等于程序集加载隔离；需要独立版本时应先确认宿主契约，再拆分调用。

包根 `.deploy` 优先于普通资产展开；显式包内路径只请求指定文件。普通包选择策略如下：

- 托管资产按 RID 回退寻找有兼容 TFM 的 `runtimes/{rid}/lib/{tfm}` 组，选中后替代整个普通 `lib/{tfm}` 组；找不到时使用普通 lib。
- 原生资产独立选择首个存在的 `runtimes/{rid}/native` 组，不强制与托管资产来自同一层 RID。
- `contentFiles/any/{tfm}` 应用 nuspec 的 include/exclude、copyToOutput 和 flatten；无复制规则的内容不输出。`content` 目录递归复制。
- 同目标、同内容的包资产保留 Duplicate 来源记录，实际只复制一次；不同内容报冲突。显式 delete 结束此前去重范围。
- 不跨插件目录移动公共 DLL；lib 中的 XML 文档继续保留。

## 固定 RID 图谱

图谱在仓库的 `src/Resources/PortableRuntimeIdentifierGraph.json` 中，以逻辑名 `Deployer.RuntimeGraph.json` 嵌入程序集。构建不读取 `$(MSBuildToolsPath)` 下的图谱；运行不查询 SDK 目录，也不下载图谱。三种目标框架使用同一快照。

来源为 [dotnet/runtime v10.0.0 的 PortableRuntimeIdentifierGraph.json](https://github.com/dotnet/runtime/blob/v10.0.0/src/libraries/Microsoft.NETCore.Platforms/src/PortableRuntimeIdentifierGraph.json)。图谱与许可证保留上游原始字节及格式（当前为 LF 换行），不做换行、编码或缩进转换；.gitattributes 对这两个文件设置 `-text`，避免 Git 自动转换。仓库图谱与上游原件的 SHA-256 均为 `2057797FE984CF7BEB26911F3BF7EB58B6854B403563AA661196A2FD16A77BE9`。上游 MIT 许可证保存在 `src/Resources/dotnet-runtime-LICENSE.txt`，工具包带有 `licenses/dotnet-runtime-LICENSE.txt`。

NuGet 的图谱扩展按先近后远的顺序返回候选。工具只在查询前规范化 `windows→win`、`mac/macos→osx`、`x32→x86` 别名；例如 linux-musl-x64 通过图谱回退，而不是用字符串截断猜测。未知 RID 没有自动补造的回退关系。

内嵌图谱决定 RID 回退规则，与本机安装的 SDK 无关。图谱版本、哈希与许可证共同标识所有目标框架使用的资源。

## 报告、锁与清理

计划记录清单哈希、包版本/引入者、包内容哈希及每个操作的源、目标、状态和文件哈希。包内容哈希包含排序后的相对路径和文件哈希，排除 nupkg、nupkg.sha512、.nupkg.metadata，拒绝将缓存元数据变化误当内容变化。

锁定模式从锁中选择根包与传递依赖版本，并核验清单、计划和包内容；锁与源清单路径绑定，不是跨机器可任意搬移的 restore 锁。report 和 lockFile 不允许同路径，失败报告也不能覆盖锁。报告写入失败会将最终结果标为失败。

previous 只接受同一目标根的成功报告。按目标路径取最后有效操作，Duplicate 不撤销所有权；只有末次 Copy/Copied 的文件才有资格自动清理。prune 还要求本次不再选择且当前哈希未改变，执行删除前再次核验。用户修改、原已存在但跳过的文件、显式删除后重建的文件均不据旧复制记录清理。

执行阶段 I/O 失败停止后续操作，但已完成写入不回滚；路径检查也不是对并发恶意修改文件系统的原子事务。验证资产文件集合不等同宿主实际加载通过。

清单错误将来源位置与原因分行显示，依赖约束和循环引用路径逐行列出。共享 `Utility.Indent` 使用平台换行并保留嵌套详情的缩进。

## 开发约定与验证

Cake 的 `--compilation` 同时控制还原、编译和测试，`restore` 显式传递 MSBuild 的 `Configuration`，确保 Debug 本地 Core DLL 与 Release Core NuGet 包的条件依赖正确。测试项目引用主项目；Debug 下因直接使用 Core 的异常类型，另显式引用与主项目相同的本地 Core 输出。Release 的 Core 包依赖仍由主项目传递。Cake 仅收集 `test/*.csproj`，不扫描构建输出中的副本。`dotnet cake --compilation Release` 执行清理、还原、构建及三个框架的测试；构建生成本地工具包，只有显式 `pack` 目标会推送 NuGet。

非测试手写 C# 文件使用工具现有 `/* */` MIT 版权头；使用 Tab、CRLF，并以常量、字段、构造、属性、公共/内部/私有方法或实际职责组织 `#region`。方法按处理阶段留空行，不合并多条语句到一行，不使用 using 类型别名。`#endregion` 紧接分区内容，前面不留空行。自动生成 Designer 保持生成器管理。

```powershell
dotnet restore Zongsoft.Tools.Deployer.slnx --source https://api.nuget.org/v3/index.json -p:GeneratePackageOnBuild=false
dotnet build Zongsoft.Tools.Deployer.slnx -f net10.0 --no-restore -p:GeneratePackageOnBuild=false
dotnet test test/Zongsoft.Tools.Deployer.Tests.csproj -f net10.0 --no-restore -p:GeneratePackageOnBuild=false
dotnet test test/Zongsoft.Tools.Deployer.Tests.csproj -f net11.0 --no-restore -p:GeneratePackageOnBuild=false
```

测试使用临时目标和合成本地包；RID 回退顺序验证最终文件内容，本地化验证 en/zh-Hans 模板与参数。宿主集成验证检查目标平台上的程序集加载与原生首次调用。本页及英文版随工具包放入 docs，README 提供入口。

### 资源生成与调用

在 Visual Studio 中，将中性资源 `src/Properties/Resources.resx` 的“自定义工具”设为 `ResXFileCodeGenerator`，运行“运行自定义工具”生成同目录的 `Resources.Designer.cs`。项目已保留 Generator、LastGenOutput、AutoGen 和 DependentUpon 元数据。不要对 zh-Hans 资源生成另一份同名访问类；它是由同一个资源访问类定位的卫星资源。

中英文 resx 使用一致的键和格式参数，由自定义工具生成代码；例如 `Review.Missing` 对应生成属性 `Properties.Resources.Review_Missing`。调用方式为 `string.Format(Properties.Resources.Review_Missing, path)`。生成类按 CurrentUICulture 选择语言，并提供标准 Culture 覆盖属性。dotnet build 不自动执行 Visual Studio 自定义工具。

Designer 的属性和注释由生成器维护；仅清理生成空白行中的尾随空格和保持 CRLF，不手写资源属性。回归使用现有 en/zh-Hans 完整模板与路径参数测试。

## Profile 导入回调

ImportDirective 从本次设置快照获取导入选项。ProfileDirectiveOptions.Import() 的 MaximumDepth=0 使用默认上限 64，正数指定上限，负数拒绝；根文件计一层。Loading 在打开和递归检查后、解析前触发；Loaded 在解析和合并后触发，根文件也通知。deployer 过滤根通知，因为根哈希单独登记。可选缺失导入跳过，其它失败传播；递归读取共享本次设置快照。

deployer 只订阅 `Loading`；哈希按路径另行读取，并非解析字节的严格快照。

Core 由 ProfileReader 逐行解析，ImportDirective 解释路径和可选/严格打开失败，ProfileReader.Session 管理活动链、流及文件通知。Profile.Load 保留转发入口；子文件解析成功后由父 Profile.Import 合并有效引用及登记关系，然后通知 Loaded，最后清理活动状态。

Loading/Loaded 使用 Action<ProfileContext>：FilePath 是来源绝对路径，Depth 是活动深度，Referer 是直接引用者（根配置为 null），Profile 在解析前为 null、完成后为解析结果。文件前后通知分别创建上下文。会话在根入口先固定全局注册表，再复制加载选项；复制后的集合指向复制后的 ProfileOptions。ProfileDirectiveContext 继承 ProfileContext，其中 Profile 为声明配置，Referer 为其直接引用者。Directives.Processing/Directives.Processed 围绕每条指令，可改写 Argument 或通过 Handled 接管，保存保留原始注释。导入的 None 采用允许缺失文件的内置行为，Strict 要求文件存在，Ignore 仅保留注释，Suppress 在指令回调前拒绝。deployer 采用导入默认设置，在 Loading 中记录子文件哈希，并在 Directives.Processing 中求值指令参数。回调异常终止整个加载。

## Core Profile 声明与保存

Core 将本地有序声明与合并后的有效视图区分，导入覆盖替换引用，条目来源指向实际声明文件；同文件重复键仍报错，本地与导入按读取顺序覆盖。ProfileReader.Session 管理读取过程，ProfileReader 解析声明，ProfileWriter 管理保存。

Core 的无显式目标 Save() 仅将自身及导入子树中修改的声明写回各自来源；显式路径、Stream、TextWriter 只输出当前文件声明。未修改文件不重写。多文件输出先全部准备、再逐个提交，不是跨文件事务。deployer 只读取描述文件并使用 Loading 记录哈希，不调用这些保存入口。

## hosting 调用边界

hosting 的 deploy.cmd 负责构建和插件部署，pack.cmd 独立制作安装包。根目录 `deploy.cmd` 和 `pack.cmd` 选择宿主源目录；填写框架覆盖值时，deploy.cmd 将其传给 Cake 和 deployer，pack.cmd 须另行输入同一值；留空时 Cake 使用 `build.cake` 默认值，工具从各自变量来源读取；deployer 按自身加载顺序从变量来源取得框架，`appsettings.json` 参与最终合并。构建值须与部署、打包值一致。框架用于 output 表达式时须在输出目录预解析阶段可用，不能靠随后加载的目标配置反推 output。部署器不负责同步 Cake 参数，也不调用 packager 或 migrator。操作示例见 [README](../README.zh-Hans.md#源目录导入与-hosting)。

## 本地搜索与源链接

Core Searcher 处理本地模式及递归匹配。搜索结果保留逻辑名称，读取实际目标。选中目录链接作为载荷根时允许展开，内部目录链接跳过，文件链接按原名称读取目标内容。递归模式不穿过目录链接匹配后续段。选中链接悬空或循环会在输出写入前失败；每次写入均校验目标路径。

链接 INI 和 .deploy 的相对引用以逻辑配置目录为基准。单模式结果按逻辑相对路径执行 Ordinal 排序，多参数顺序不变。参见 [Core 本地搜索](../../../framework/Zongsoft.Core/docs/searcher.zh-Hans.md)。

部署操作 Source 保留逻辑路径，链接源另记 ResolvedSource。复制和摘要读取实际目标；锁定比较包含目标路径，执行前重新核对解析结果，因此改指向等内容文件也会失败。NuGet 框架适配及 expansion 后缀由部署适配层负责。

`Searcher.Search` 通过 `Searcher.Target` 选择文件、目录或两者（默认 Both）；`Match.Origin` 提供逻辑固定目录前缀，用于计算相对输出路径。

## 源目录与模板操作

输出命名与命令选项一致：目录参数为 `outputDirectory`，上下文属性为 `OutputDirectory`，条目与操作路径为 `Output`；报告和锁文件中的操作路径字段同样为 `Output`。`Deployer.Output` 表示诊断用的 `TextWriter`，由调用方持有。

`CreateEvaluator` 先用命令选项和系统变量相对于调用目录定位 source，再通过共享 Utility 加载其直属 `.env`（含显式导入），相对于 source 定位 output，最后加载输出目录的 appsettings。report、lockFile、previous、本地包缓存和本地包源也基于 source；`.deploy` 和 import 引用仍基于声明文件。scheme 只出现在用户表达式和导入中。

`TemplateResolver` 复用 `DeploymentResolverBase` 的源枚举与准备扩展点，执行前对输入快照求值，生成的 UTF-8 字节仅保存在内存。`SourceHash` 标识源字节，`ContentHash` 标识生成字节并参与锁比较，`Hash` 记录最终输出。报告和锁文件不序列化载荷字节；写入前再次检查源身份及哈希。

Core Formatting 事件提供显式 xml/json 格式，finally 中取消订阅；评估器不得跨并发部署共享。XML 转义包含属性空白；JSON 序列化实际类型，不推测字符串的类型。没有另建模板解析器或文档合并逻辑。

Render 操作通过共享 ArtifactPublisher 原子替换单个文件。默认 newest 比较生成内容，never 保留已有目标，alway 强制写入。Rendered 与 Unchanged 保留 previous/prune 所有权；never 跳过的既有文件不建立所有权。显式模板缺失时报错，未匹配的通配搜索不生成操作。源枚举排除 `.env`；Profile 章节名是目录层级，不支持模板表达式；只拼接文件系统路径，不再对生成的路径求值，因此平台分隔符不会进入模板解析器。

终端警告使用暗黄色正文和粗体青色参数；错误使用暗红色正文和粗体紫色参数；成功提示使用绿色正文。异常类型以紫色标示，异常消息保留原文。四个工具共用仓库 `.shared/Utility.Output.cs`：`FormatOutput` 和 `FormatError` 构造 Core `CommandOutletContent`；`WriteOutput` 和 `WriteError` 统一终端与文本写入器的输出；使用命令执行器的工具通过 `HandleFailure` 输出异常并标记已处理，退出码由各工具决定。颜色由 Terminals 渲染。重定向的输出以及调用方提供的错误写入器保留纯文本和原通道。

帮助入口在解析业务命令之前匹配独立的 `--help`/`-h`，通过共享 `FormatHelp` 和 `HighlightSyntax` 组织显示；不会加载变量文件或进入文件处理流程。总耗时通过共享 `MeasureOutput` 统计，由工具提供本地化 `Output.Elapsed` 资源及输出回调，首次释放时输出一次；退出码和成功/失败判断仍由业务流程决定。 计时仅由 CLI 入口添加，不改变 `Deployer` API、诊断回调或 JSON 报告；`--verbosity:quiet` 仍显示统计摘要和总耗时。
