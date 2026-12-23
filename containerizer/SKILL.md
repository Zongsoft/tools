---
name: zongsoft-tools-containerizer
description: 修改容器制作清单、服务规划、镜像与缓存、本机预演、交付协议或 Linux 原生执行器，并选择相应的隔离验证。
---

# Containerizer 开发指南

先阅读 [AGENTS.md](AGENTS.md)、[双语 README](README.zh-Hans.md)、[实现说明](docs/implementation.zh-Hans.md)、[模板参考](docs/templates.zh-Hans.md)，以及 [解决方案](Containerizer.slnx)、受影响项目和 [构建脚本](build.cake)。命名与格式遵循仓库规则及 Zongsoft guidelines。

README 面向使用者；implementation 解释当前契约和实现；本文件提供维护方法。同步中英文正式文档，只记录最终行为、能力与限制，不加入任务编号、讨论备选、临时性能测量或逐次测试计数。

## 修改入口

制作端的 `--refresh` 通过 `Options.Switch` 委托读取最终源目录的变量，核对命令行优先、裸开关、非法值及 `plan` 不写入开关、不刷新缓存。

| 需求 | 主要源码 |
| --- | --- |
| CLI、source、版本、输入选择 | src/ManifestFactory.cs、ContainerizeCommand*、ContainerManifest.cs、ContainerManifest.Component.cs |
| .settings、参数和环境 | src/ServiceDefaults.cs、ServiceSettings.cs、ServiceOptions.cs |
| 服务准备、模板、镜像规则 | src/ServicePlanner.cs、TemplateCatalog.cs、ImageReference.cs |
| 包元数据与应用入口 | src/PackageReader*、[主服务解析](../.shared/ApplicationDocument.Service.cs)、ApplicationPlanner.cs、ApplicationPlanner.Bindings.cs |
| Web 交接及资源 | src/WebPackage.cs、`WebIngress`*；核对 Packager 实际生成资产 |
| 发行版、构建底图和版本覆盖 | src/Distribution.cs、Distribution.Catalog.cs、templates/distributions/*.profile，按 Core 的空格分层语法（如 `[versions 3 release]`）核对默认版本、别名、版本覆盖及清单回放 |
| 应用镜像、运行环境缓存 | src/ApplicationImageBuilder*、RuntimeEnvironmentCache.cs |
| 引擎操作、服务镜像适配 | src/ContainerEngine.cs、ServiceImagePreparer.cs、BuildResources.cs |
| bootstrap、最终交付与发布 | src/BootstrapPackageBuilder.cs、`ContainerBundleBuilder`*、BuildStorage.cs、ComposeWriter.cs |
| 预演会话、端口和内部缓存 | src/RunCommand.cs、`RunContext`* |
| 服务绑定与端口模型 | .shared/ServicePlan.Binding.cs、.shared/ServicePlan.PortMapping.cs |
| 协议、完整性及进程 | .shared 下的模型、ContainerBundle.cs、Files.cs、IProcessRunner.cs、ProcessRunner.cs |
| 安装状态、恢复和卸载 | executor/src/InstallationManager*、InstallationStore.cs、`DockerHost`* |

制作端可用 Core；执行端保持 BCL-only。共享内容继续源码链接，不引入共享 DLL、DI 容器或通用状态机。已有 `IProcessRunner` 和 `IInstallationHost` 是生产调用边界；不为测试增加接口、回调、反射访问或包装入口。原本只需 private 的成员保持 private，覆盖不到的细节如实说明。

工具通过共享 Utility 显式启用 TemplateEvaluatorOptions.Fallback；同一命名空间按来源顺序查询，全部未找到才逐级进入父命名空间及全局，最后查询来源已声明的默认值。原始值读取、递归模板和指令参数评估使用同一设置。Profile 变量视图不自行展开模板。共享 Utility 只读取指定工作源目录直属的 `.env`，其他配置由 `#@import` 显式导入，不搜索父目录或子目录。

## 更新 Temurin JRE

在 [Java 配置](templates/runtimes/java.profile)中按 Adoptium 正式发行版的 `semver` 填写 `version`。核对 Linux HotSpot JRE 的 x64 和 aarch64 制品、官方 SHA-256 及解压一层后的 `bin/java`。Java 8 另用 `openjdk_version` 填写 `build`，以 `java -version` 的运行环境行核对，避免误用虚拟机行的版本。用可执行 JAR 验证 `plan`、`make`、完成清单回放和最终镜像入口，区分归档检查与目标架构实测。

## 添加内置服务模板

在 [templates](templates) 根目录新增以服务名命名的 `.template` 文件，按[模板参考](docs/templates.zh-Hans.md)声明镜像和运行参数。使用小写组件名，无需维护 C# 名称表。优先选择上游最新稳定版，核对官方发布记录、镜像标签和目标架构。`image` 只写仓库，用模板根字段 `tag` 声明已核实的默认镜像标签，`version` 保留给模板协议。验证显式标签与 `.settings` 覆盖、无标签时回退到 `latest` 以及草稿回放。项目特有的配置和旧版适配保留在项目模板中。

用 `plan 服务名@标签` 验证发现和参数，再用别名组件的 `template=服务名` 验证清单回放。核对构建输出与工具包的模板布局，并同步更新双语服务表。镜像运行验证使用隔离环境。

为需要连接本节点服务的参数声明 `reference`，需要容器端口时再指定 `port`。用目标别名、反向声明顺序、端口改映射和 `port=none` 验证生成的命令、环境及依赖。需要组合连接地址时，在引用参数上声明 `format`，验证引用方参数、缺失变量及无端口的情形。通过 `ContainerBundle.Open` 验证归档，再回放完成清单，确保地址不会重复拼接。

共享目录用 `data!` 声明，验证多读单写、引用顺序、路径重叠、匿名卷冲突、SELinux 标签及完成清单回放。配置文件用 `file!` 覆盖模板的同名目标，确认 Windows 只读源文件不影响制作目录清理。通过 Linux 暂存验证只读共享目录不会被当成归档文件修改权限。

## 修改时保持的契约

- CLI source 自身相对于调用目录，其余受管本地路径相对于最终 source；不要把 Linux 目标路径交给宿主平台路径规范化。
- 服务 settings 的读写统一复用 Core Settings；通过条目回调保留名称、重复项和单行值校验，不另建正则拆分或 ADO.NET 引号规则。序列化使用 Add 保留显式空值与首尾空白，回归检查 Core 读回结果及完成清单回放。
- plan 共用规划但不连接引擎，不读取 .mirrors，不写 .settings。只有组件列表完整制作成功后补缺 tag；任何清单回放不重新合并默认文件。失败保留编辑后的草稿。
- `plan` 复用安装包描述前校验内容。制作时先核对包与 TAR 配套脚本的快照，再从快照读取元数据和 Web 资源、安装镜像并记录包摘要。回归覆盖同路径换包、仅更换脚本、共用包、原件删除和清单回放。组件顺序由只读组件关联保留。
- JSON 协议版本由 `ContainerBundlePlan` 定义，字段按模型语义命名、camelCase 序列化，不增加旧字段别名或为命名调整递增协议号。修改模型时同时检查制作、消费、生成上下文和断言。
- 区分来源 tag、目标 manifest digest、index digest、image ID 和完整本地 reference。固定身份不得回退；制作导出不污染来源镜像的发行标签。 Podman 的 manifests:null 单镜像投影须在原请求拉取后核对平台及仓库摘要，再固定身份；不能把缺失 config 普遍视为已验证，也不能让固定摘要回退 tag。
- 缓存保留锁、哈希校验及代际原子切换。runtime 缓存不能收录应用或业务数据；run 缓存必须完成内部清理并停引擎后才标记干净。
- 维护状态先保存，再调用宿主；宿主先保存原重启策略再修改容器。恢复沿用原事务，失败升迁只允许显式重试，不自动恢复旧应用或重跑 SQL。
- Store 管文件操作，Manager 管清理顺序和检查点。purge 先核对归属、链接和挂载，安装注册最后删除；应用锁始终在可删除资产之外。
- 修改共享执行器时检查 `DockerHost.Executor` 和 `InstallationManager.Installation`。在断网的临时 Linux 容器内比较包内与系统命令的 `--protocol`、二进制摘要和 `executor.identity`。覆盖无版本旧命令、协议相同时的升级和防降级、同包重复安装和其他实例。把有效标记单独只读挂载，确认替换失败后旧程序和标记仍匹配。不要挂载宿主安装目录或引擎套接字。
- 修改 `DockerHost.Storage` 或 `DockerHost.DataDirectory` 时，在 Linux 临时目录运行 `StoragePathsTest`。覆盖普通卸载保留数据、purge 只解除数据目录内的断链及外部文件和目录链接、根目录或祖先及归属标记被替换、嵌套挂载与失败重试。核对外部内容和安装记录，并用 x64 原生执行器验证实际卸载命令。
- 保留现有本地化、颜色和 stdout/stderr 语义。资源在中英文 .resx 中同步修改，通过 ResXFileCodeGenerator 更新访问器。
- 不运行真实现场安装，不使用真实数据库连接，不修改全局工具或其他容器，不为适配实现重写用户样例。

## 构建与验证

使用 [仓库要求的 SDK/分析器工具链](../AGENTS.md#代码规范检查)。目标框架、工具版本和专用依赖以各项目文件为准；通用版本与构建属性由仓库根配置维护。

默认使用 Release，它从包源引用 Core；Debug 使用相邻 framework 仓库的本地 Core 输出。不要为单工具任务顺带构建其他工具或修改其依赖。

### 安装包交接回归

跨工具改动先分别严格构建 Packager 和 Containerizer。将本地构建的同一目标框架的两个制作端输出目录及[交接脚本](test/verify-packages.sh)只读挂载到断网的 Linux 测试容器，镜像须已有匹配的 .NET SDK 和本机架构的 Linux apphost 包、`sh`、`realpath` 和 `/usr/bin/true`。以下示例使用容器内的挂载路径。

```sh
sh /test/verify-packages.sh /pack/Zongsoft.Tools.Packager.dll /cz/Zongsoft.Tools.Containerizer.dll
```

脚本在临时目录生成三种安装包，核对[应用交接契约](../packager/docs/application-contract.zh-Hans.md)、多服务和实例名选择、嵌套的空 `.application` 与非 UTF-8 辅助服务的普通载荷处理、五种内置运行时的别名及运行库合并结果在草稿和回放中的规范名称、显式运行时与 ABI 约束、使用本地 SDK 离线生成的普通和单文件 apphost、宿主改名及 PATH 查找、缺少绑定程序集和挂载覆盖的拒绝行为、`dotnet exec` 的程序集选择与挂载保护、已有服务中的 BOM、动态身份与环境文件指令、Python 已有服务、制包时拦截缺失的主 DLL、JAR 和脚本、Python 模块的延迟验证、Node.js 主脚本和挂载冲突、Java 搜索路径、JVM 选项与启动 JAR 选择、主类后的 `-jar` 参数、`runtime=provided` 下 Python、Node.js 和 Java 无扩展名入口的挂载保护与普通配置挂载、ELF 架构、脚本与无效入口。正例重新规划草稿，反例检查退出码及未发布制品或草稿。

使用手工构造的安装包单独覆盖读取端的入口缺失、架构筛选和元数据拒绝。验证环境变量时检查 `PATH`、运行时主目录、`PYTHONPATH`、`PYTHONSAFEPATH`、`LD_LIBRARY_PATH`、`DOTNET_ROLL_FORWARD` 的主服务值、清单覆盖、未展开草稿和制作时求值。验证运行时版本交集时交换包和清单的声明，并覆盖锁定回放。脚本不安装产物，不执行应用或调用容器引擎。制作、归档和执行器验证仍分别进行。

ASP.NET Core 要覆盖共享框架自己的配置、冲突补丁、缓存复核和最终镜像。分别在有、无 `file!` 时检查 Python 模块搜索变量的缺值提示。用断网探测验证模块及父包的路径、链接、独立字节码、缓存、扩展模块和权限，覆盖版本化标准库 ZIP、`lib-dynload` 和 `site-packages`，确认没有导入业务模块。脚本与 ELF 的权限检查使用非特权身份。

### 托管代码

从本目录执行：

```powershell
dotnet restore Containerizer.slnx -p:Configuration=Release
dotnet build Containerizer.slnx -c Release --no-restore -p:ZongsoftCodeStyleStrict=true
dotnet test test/Zongsoft.Tools.Containerizer.Tests.csproj -c Release --no-build --no-restore -p:TestTfmsInParallel=false
dotnet test executor/test/Zongsoft.Tools.Containerizer.Executor.Tests.csproj -c Release --no-build --no-restore

$projects = @(
	'src/Zongsoft.Tools.Containerizer.csproj',
	'executor/src/Zongsoft.Tools.Containerizer.Executor.csproj',
	'test/Zongsoft.Tools.Containerizer.Tests.csproj',
	'executor/test/Zongsoft.Tools.Containerizer.Executor.Tests.csproj'
)
foreach($project in $projects)
{
	dotnet format style $project --no-restore --verify-no-changes --diagnostics IDE0049
	if($LASTEXITCODE -ne 0) { throw "Style check failed: $project" }
}
```

多目标制作项目不要加 -f，确保覆盖全部框架。预演测试会争用同一应用锁，按目标框架串行运行。先用相关既有入口测试验证修改，再完成本工具回归；不要增加只复刻实现的测试或扩大成员作用域。涉及文件行为使用临时 source/output 和本地测试包。

### 按职责选择回归

| 修改范围 | 应检查行为 |
| --- | --- |
| 输入与默认值 | source 相对路径、变量逐值求值/转义、显式空值、默认合并、包选择、组件顺序、自动 nginx、plan 无引擎、成功补缺及失败保留草稿 |
| 镜像与缓存 | 目标 digest 与 index/ID 区分、固定回放、平台拒绝、镜像源回退、缓存锁/校验/refresh 失败保留、临时资源及匿名卷清理 |
| 应用和 Web | 包格式、入口/运行时歧义、根 .bindings、publish! 覆盖和引用、绑定默认关系、通配探测名、资源归属、重复/冲突映射、Host/SNI、证书、404/5xx 与重定向 |
| 进程与预演 | stdout/stderr、退出码与取消、创建中断、失败现场保留、就绪后退出、独立清理令牌、端口占用、数据隔离和缓存复用 |
| 执行器 | 在宿主调用边界检查磁盘状态、启动前的直接依赖等待和升迁前的整体健康检查。覆盖共享依赖状态变化、取消、保存失败、部分停机失败、原事务恢复、升迁不自动重跑、普通卸载重装及 purge 中断重试 |

测试宿主应从已有生产边界观察持久状态和副作用，不以调用私有方法替代流程验证。未覆盖项与未完成的平台运行验证明确区分。

### Linux 与 Native AOT

执行器或共享进程代码改变后，在 [专属 AOT Pod](executor/build/containerizer.linux-x64.yaml) 中执行 Linux 测试及两个架构的发布。先检查当前 Pod/VM 状态及 YAML 中宿主挂载路径；已有适用环境可复用，路径不同则配置专属环境。只管理本工具资源，结束后恢复任务前的启动状态。

```powershell
podman container exists zongsoft-containerizer-musl-builder
if($LASTEXITCODE -eq 0)
{
	podman start zongsoft-containerizer-musl-builder
}
else
{
	podman kube play executor/build/containerizer.linux-x64.yaml
}
if($LASTEXITCODE -ne 0) { throw 'Unable to prepare the dedicated AOT environment.' }
podman exec zongsoft-containerizer-musl-builder sh executor/build/setup.sh
podman exec zongsoft-containerizer-musl-builder /aot/dotnet/dotnet test executor/test/Zongsoft.Tools.Containerizer.Executor.Tests.csproj -c Release --artifacts-path /aot/artifacts/containerizer-tests -p:ZongsoftGuidelinesSynchronization= -p:ZongsoftCodeStyleStrict=true
podman exec zongsoft-containerizer-musl-builder bash executor/build/publish.sh linux-x64 Release
podman exec zongsoft-containerizer-musl-builder bash executor/build/publish.sh linux-arm64 Release
```

Cake 的 `executor` 目标通过仓库 `.shared/native-aot.cake` 调用本工具独立的 Pod。Pod 和 CI 使用 Alpine x64，将仓库配置和 `.shared` 只读挂载到容器根。Linux 命令用 `-p:ZongsoftGuidelinesSynchronization=` 禁用配置同步。先用 `sh` 运行 `setup.sh`，将静态开发库列表传给仓库 `.shared/setup-alpine.sh`，安装 Bash、musl SDK 并准备 ARM64 Sysroot。`.shared/native-aot.sh` 负责架构选择、发布和通用检查。修改公共脚本后验证两个工具的双架构发布，更新 SDK 时同步核对 musl x64 归档的 SHA-512。切换 Alpine 分支时使用新容器和独立缓存卷。

`publish.sh` 的参数和交付目录保留 `linux-x64`、`linux-arm64`。核对各目录下 `logs/elf.txt` 和 `logs/dependencies.txt`，确认静态 PIE 架构正确且没有解释器、共享库或 glibc 版本依赖。x64 还检查协议和双语诊断。更新 OpenSSL 等静态库或共享源码后，重新运行 setup、两个发布命令和本地制包。升级工具链后在隔离的 Alpine 和 glibc 镜像中运行同一架构的同一文件，检查协议、归档校验、子进程和 HTTPS 证书信任。ARM64 交叉编译、模拟运行与真机验收分开记录。

真实镜像和生命周期验证使用测试配置及专属隔离容器，不操作已有部署；应用监听通过不等于业务测试通过。平台能力与证据边界同步到双语 implementation，不以测试数或一次耗时作为支持声明。

### 本地制包

Cake 任务边界：

| 任务 | 行为 |
| --- | --- |
| default / test | 恢复并运行两个测试项目，不发布 |
| executor | 准备专属 Pod 并构建两个 Linux AOT 载荷 |
| compile | 要求已有对应配置的两个载荷，构建解决方案并生成本地工具包 |
| build | executor + compile |
| pack | build 后推送 NuGet；发布才使用 |

需要制包时执行 `dotnet cake --target build --compilation Release`；已有最新载荷时可使用 compile。普通源码验证不必制包。需要验证工具安装时使用独立 tool-path，版本从项目读取：

```powershell
$toolVersion = dotnet msbuild src/Zongsoft.Tools.Containerizer.csproj -getProperty:Version -p:Configuration=Release -nologo
dotnet tool install Zongsoft.Tools.Containerizer --tool-path ./.cache/tool --version $toolVersion --source ./src/bin/Release --no-http-cache
./.cache/tool/dotnet-containerize --help
```

核对工具包中的模板及两个原生执行器。用 Linux x64 执行器验证内嵌的双语资源，排除旧卫星程序集、符号和诊断文件。普通任务不执行 pack，不更新全局工具。

## 文档与收尾

纯文档修改不构建。核对命令解析、字段、默认值、错误/状态与源码，保留用户关心的效果；细节放 implementation 或模板参考，操作步骤放本文件。

检查双语对应、相对链接及锚点、CRLF、Tab 和 Shell LF；不要格式化第三方或任务外文件。最后查看实际差异并执行：

```powershell
git -c core.whitespace=cr-at-eol diff --check
git status --short
```

保留任务开始时的未提交修改；不重置、覆盖或提交用户工作。报告本次变更、已验证范围及实际限制，不把未执行的验收写成通过。

输出逻辑统一复用仓库 `.shared/Utility.Output.cs`：FormatOutput/FormatError 负责格式化，WriteOutput/WriteError 负责终端与文本写入器分流，HandleFailure 负责命令异常输出和已处理标记；HighlightSyntax 统一帮助语法高亮，MeasureOutput 统一阶段计时，计时的本地化格式和阶段名称由调用方提供；各工具只决定退出码和业务诊断，不另建相同的包装层。用 Core CommandOutletContent 分段保存正文和参数：警告为暗黄色正文配粗体青色参数，错误为暗红色正文配粗体紫色参数。追加内容时从 Last 节点追加。Terminals 负责颜色；重定向和调用方提供的错误写入器保留原通道及纯文本；不要把 ANSI 序列写入报告或诊断回调。

绑定改动同时阅读 [Packager 文件契约](../packager/docs/implementation.zh-Hans.md#binding-document) 和 [回归矩阵](../packager/SKILL.md#binding-validation)。从包读取到 ServicePlan 的映射必须保留 owner、原始身份、别名、连接及发布决策；对每项声明明确代理、直接发布或禁用直接发布。用明确配置验证健康命令，不把指标/反射/进程检查提升为业务就绪结论。共享协议模型调整后更新 Linux 两架构的原生载荷再制工具包。
