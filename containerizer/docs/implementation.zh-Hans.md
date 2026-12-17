[English](implementation.md) | [简体中文](implementation.zh-Hans.md)

# Containerizer 实现说明

本文描述当前源码的职责、数据契约与生命周期。命令和配置用法见 [README](../README.zh-Hans.md)，模板字段见 [模板参考](templates.zh-Hans.md)，开发操作见 [SKILL](../SKILL.md)。

## 架构边界

Containerizer 管理单节点交付。Packager 负责应用安装包，Migrator 负责升迁归档；Containerizer 消费这些产物及配套入口，不引用它们的可执行项目，不协调远端节点。

| 范围 | 入口与职责 |
| --- | --- |
| 制作输入 | `ManifestFactory` 整理命令上下文、变量、路径、版本冲突和输入选择；`ContainerManifest` 保存模型、读取 Profile、补全依赖并校验自身 |
| 服务规划 | `ServicePlanner` 为 plan/make 准备服务，报告缺值，调用 Web 规划并检查依赖和端口 |
| 应用与模板 | `ApplicationPlanner` 处理安装包入口或已有镜像、环境和健康检查。`TemplateCatalog` 读取基础设施和入口模板 |
| 制作协调 | `ContainerBundleBuilder` 管理工作区、镜像阶段、bootstrap、升迁收集、校验与发布；`ServiceBuildContext` 保存创建时确定的只读组件关联 |
| 引擎与镜像 | `ContainerEngine` 执行实际引擎操作；`ImageReference` 管理仓库/tag/digest 规则；`ServiceImagePreparer` 适配健康检查、Redis/Valkey 认证和数据账号 |
| 应用镜像 | `ApplicationImageBuilder` 安装应用包并生成最终镜像；`RuntimeEnvironmentCache` 管理可复用的系统与运行时文件系统 |
| 本机预演 | `RunContext` 管理一个完整会话，其私有 `Endpoint`、`ImageCache` 负责转发与内部镜像存储 |
| 现场执行 | `InstallationManager` 控制安装事务；`DockerHost` 操作系统和 Docker；`InstallationStore` 保存状态、历史、资产及锁 |
| 共享源码 | `.shared/Containerization.props` 直接链接协议模型、文件校验与进程辅助源码；不生成共享 DLL |

制作端使用 Core Profile、Settings 和仓库 `.shared` 变量流程。现场执行器只有 BCL 依赖，消费 JSON 和已生成资产，不解析 `.container`、Profile 或 YAML。生成的 `compose.yaml` 使用 JSON 语法，交由 Compose 消费。

会话、锁、资源生命周期和安装事务各有完整的协调边界；纯规则用无状态类型，副作用通过现有引擎/宿主/进程边界执行。可见性取决于生产调用：私有成员不因测试改成 internal/public，也不增加仅供测试使用的入口。

## 容器包与服务模型

`ContainerBundle` 表示已打开并通过校验的容器包，负责归档提取、资产校验和临时目录释放；其 `Plan` 属性为 `ContainerBundlePlan`，对应 `containerizer.json`。制作端由 `ContainerBundleBuilder` 生成完整容器包。`ServicePlan.PackageInfo` 只描述输入的应用安装包，保存在 `ServicePlan.Package` 中。

容器包计划将目标系统约束、文件条目和升迁条目定义为嵌套类型。`BootstrapPlan` 和 `ServicePlan` 各有独立的构建和校验流程。

```text
ContainerBundlePlan
├─ Target: TargetSystem
├─ Bootstrap: BootstrapPlan
│  └─ Packages: Package
├─ Files: FileEntry
├─ Migrations: Migration
└─ Services: ServicePlan
   ├─ Package: PackageInfo
   ├─ Mounts: Mount
   ├─ Health: HealthCheck
   ├─ Web: WebSite
   │  └─ Bindings: BindingInfo
   ├─ Ports: PortMapping
   │  └─ Bindings: BindingReference
   └─ Bindings: Binding
      ├─ Endpoints: Endpoint
      └─ Connections: Connection
```

`ServicePlan.PortMapping` 保存在 `ServicePlan.PortMapping.cs` 中，描述宿主地址、宿主端口、容器端口和传输协议。例如 `Address=127.0.0.1`、`Host=18080`、`Container=8080`、`Protocol=tcp` 表示将宿主回环地址的 TCP 18080 映射到该服务容器的 TCP 8080。其 `BindingReference` 记录来源应用、绑定和端点的身份；共享同一物理映射的多个声明可保留各自引用。

`ServicePlan.Binding` 保存在 `ServicePlan.Binding.cs` 中，记录应用安装包声明的绑定（归属 application 或 nginx）与发布策略；其 `Endpoint` 保存声明的监听端点，`Connection` 保存代理路由的原始端点、选定连接端点和连接参数。这些模型使用可变引用类型，缺失对象及集合由容器包校验统一拒绝。制作端和执行器按宿主端口、传输协议与地址族分组检查端口冲突。通配地址占用整组，其他地址仅在解析为相同 IP 时冲突。交付包校验按标识查找服务，按应用与绑定标识查找发布记录。

类型嵌套不增加 JSON 层级：服务仍使用 `ports`、`bindings` 集合，端点和连接仍使用 `endpoints`、`connections` 集合。

## 制作数据流

```text
命令上下文 + 本地输入
  → ManifestFactory / ContainerManifest
  → ServicePlanner
      ├─ plan：保存草稿
      └─ make：ContainerBundleBuilder
          → 解析固定镜像 → 制作应用 / 导出镜像 → 服务镜像适配
          → bootstrap / 配置 / 升迁 / Compose
          → 完成清单 / JSON / 校验和 → 压缩 → 发布
```

组件按声明顺序保留，依赖补入的 nginx 追加到列表。上下文直接关联组件，后续构建不依赖平行列表下标。镜像身份在写出前确定；序列化只读取模型。

plan 和 make 共用服务准备，但 plan 不连接引擎、不读取 `.mirrors`、不收集系统依赖。缺少必填设置时，plan 输出待填诊断并保存草稿；其他无效结构仍报错。运行时解析保留在应用镜像构建入口，不把 make 阶段的检查提前变成 plan 的外部操作。

### Profile、变量与路径

`.container` 接受固定根字段及组件字段，拒绝未知字段、重复组件/字段与嵌套组件。Profile 导入复用 Core 机制；导入文件参与声明检查，source 相对于实际声明文件解析。`.settings` 和模板读取禁止导入。

`TemplateCatalog` 首次查找内置服务时，优先使用程序目录下的 `templates`，该目录不存在时使用 NuGet 工具包的 `tools/templates`。只枚举直属的 `*.template` 文件，跳过隐藏文件、系统文件、链接和不符合组件命名规则的文件。进程内缓存从服务名到实际路径的索引，名称忽略大小写，重名时报错。模板内容仅在选用时解析。工作源目录不参与内置服务发现。

`ServiceDefaults` 接受 tag、repository、template 和 settings。按组件列表输入时，ManifestFactory 在规范化及依赖校验前应用默认值。组件未指定模板时采用默认模板，并立即通过清单评估器求值路径；显式组件模板保持原值。自动添加的 nginx 组件使用相同的默认值合并及入口兼容性校验。自定义模板路径相对于最终 `source`，配套文件相对于模板目录。选定模板写入生成清单；清单输入使用空默认值对象，回放不读取或合并 `.settings`。

`ServiceDefaults.Apply` 只补充项目已声明的默认值，保留未指定的标签。`TemplateCatalog` 对选定模板的根字段 `tag` 执行镜像标签校验，即使已有覆盖值也校验。它将合并后的组件标签、模板标签、字面值 `latest` 中首个已指定的值写入 `ImagePlan.SourceTag`。`ServicePlanner` 将同一仓库和标签写入组件，草稿、镜像解析和成功制作后的默认值补全使用相同的选择。

服务参数的解析和序列化统一复用 Core `Settings`，引号和反斜杠转义遵循其语法。私有派生类通过 `OnEntryChanged` 校验参数名称，在 Core 覆盖旧值之前拒绝重复声明。空值或 null 参数保留为显式空字符串，缺失参数仍表示未提供；格式化使用 `ISettings.Add` 保留空值及首尾空白。原文或解码后的 CR/LF 在清单发布前拒绝。

共享 Utility 组合命令选项、source 直属 `.env` 及其显式导入和系统环境，Core 在它们全部未命中后查询描述符默认值，章节层级以点号连接为命名空间。最终根字段通过 `Variables.Wrap(result.Root)` 直接作为实时变量视图放在最前面，后续字典修改立即可见；source/output 保存为 `/` 分隔的绝对路径。求值不整份导出环境，也不修改进程环境；仅名称相同不会自动建立绑定。输入选择和根路径需要立即求值；服务 settings/environment 在 plan 保留引用，make 按值求值。完成清单以字面值回放；由完成清单重新 plan 时转义字面引用，避免再次展开。

变量契约使用 `Zongsoft.Common.IVariables`。命令选项直接使用 `context.Options`，工具计算值保存在 Core `Variables` 中，`.env` 保留 `Profile.ToVariables()` 视图，系统环境直接使用 `Variables.Environments()` 实时读取，不复制、不改写名称或值。环境来源只提供默认命名空间，Windows 忽略大小写，Unix/Linux 区分大小写；参与模板的路径值使用 `/`，其余转义遵循 Core。`TemplateEvaluatorOptions.Fallback` 显式设为 true；同一命名空间按 Providers 顺序查询，全部未找到才逐级进入父命名空间及全局，最后允许来源自身已声明的默认值。首个命中即生效，包括 null。指令参数评估沿用父评估器的 Fallback、Recursive、Culture 和 MaximumDepth；不带命名空间的模板无需额外语法。默认空间用 `${name}`，具名空间用 `${io.rustfs:access_key}`；章节层级以点号连接，条目名及命令选项名中的点号和连字符转换为下划线，非法配置名称不提供变量，配置名称冲突仅在查询时失败。

命令选项集合 context.Options 只注册一次，放在配置及系统环境之前。Core VariablesExtension.TryGetValue 按每一级命名空间查询全部来源，普通查询均传入 false；全局也全部未找到后，才以全局命名空间传入 true 查询已声明的默认值。因此全局优先级为显式选项、source 直属 .env（含显式导入）、系统环境、命令默认值。HasDefaultValue 区别未声明与显式 null，缺省不合成类型零值。工具直接读取、递归模板和指令参数评估共享 Fallback 设置；计算出的覆盖值放在最前面的 Variables 中。

模板直接通过 Core `TemplateEvaluator.Evaluate` / `TryEvaluate` 求值，启用 `Recursive`，默认上限为 64（根模板和递归字符串均计层）。所有输入遵循 Core 转义；`\${name}` 输出字面引用，`\\` 输出字面反斜杠。路径优先使用相对路径，绝对路径使用 `/`，例如 `../.shared/${product}.env` 或 `D:/deploy/${scheme}`。未知变量、循环和深度超限按 Core 错误契约处理。

`.env` 的指令参数通过 `Directives.Processing` 求值，查找顺序为显式选项、当前文件已读内容（含已完成导入）、环境/默认值。不读取后文，不隐式查找导入父文件的局部变量。制作清单的回调先查本次命令的实际值，再查当前 Profile，全部未命中后才查描述符默认值。每条 import 使用完整参数导入一个文件，原始声明和条目值不被模板结果改写。Profile 只负责读取和导入，模板评估由工具显式发起。


source 的 CLI 值相对于调用目录；其他受管本地路径相对于最终 source。模板配置文件相对于模板所在目录，Linux 容器路径使用独立校验，不受制作主机路径规则影响。生成清单把 source 写成相对于输出目录的路径，output 和本地组件输入写成相对于 source 的路径。写出的本地路径统一使用 `/` 分隔符，确保保存的草稿在 make 再次求值时仍可读取。

交付名称是 `name[-tag]@version-architecture`。版本使用 Core 数字版本规则：2–4 段、每段最多 65535、非零；自动版本使用年取模 1000、月、日，同名冲突递增第四段。显式版本冲突报错。自己的输入草稿可在成功制作后原位补全，但已有归档不可覆盖。

### 包和升迁输入

`PackageReader.Select` 返回路径与已读描述；同一次准备复用该描述，组件包路径变更后重新读取。Web 资源提取仍重新读取包，容器包文件仍做完整性校验，不建立跨命令包元数据缓存。

支持 Packager 的 tar + 同名 Shell、deb 和 rpm；读取包身份、架构、安装目录、服务文件、`runtimeconfig` 与 Web 元数据。三格式均从 InstallPath 下读取普通 JSON .bindings 文件，限长 1 MiB 并通过共享模型校验，保存在 Descriptor.Bindings。目录候选按当前目录、`.packages` 顺序查找，各层先按 upstream 选择 DEB 或 RPM，省略时两者同级，再查找 tar；只对目标架构和名称前缀匹配项进行选择，候选项多于一个时交互选择，绝不按文件日期选择版本。

通过 `package` 声明的应用要求唯一且可解析的服务定义、`ExecStart` 和 `WorkingDirectory`。入口为前台参数数组；有歧义的 Shell 包装或复杂命令应在上游修正。应用配置随原包安装进镜像，不按文件扩展名拆成现场配置挂载。

升迁输入只识别明确选择的 `<前缀>(migrate)@<version>_linux-<architecture>.tar.gz` 与配套 `.sh`。CLI 目录候选可多选；清单按正整数 migration# 序号读取，校验版本升序、唯一与架构。没有选择项就没有升迁，不从应用包或默认目录补取。制作不解析业务 SQL、不连接数据库；记录归档和入口的组合哈希并原样交付。独立 `hosting/containerize.cmd` 包装脚本只负责菜单、文件选择与命令调用，工具不依赖这些脚本，也不读取其默认目录约定。

### 发布与输出

制作临时文件位于独立系统工作区；输出目录只接收完成清单、容器包归档及需要补缺的 `.settings`。默认完整制作不先写草稿。只有按组件列表完整制作成功才把缺失的服务 tag 补入 `.settings`；plan、失败制作和清单回放都不重新合并或写入该文件。

发布由输出锁与 `ArtifactPublisher` 协调，核对输入哈希，防止构建期间编辑被覆盖。外部清单与归档内副本字节一致；失败清理本次临时资源并保留既有输入。多个最终文件不能由一次文件系统操作原子提交，不宣称断电时具有跨文件事务保证。归档使用 gzip Fastest。

## 镜像身份与缓存

服务镜像的仓库、来源 tag、目标平台 manifest digest、多架构 index digest 和本地 image ID 是不同信息。`ImagePlan.Reference` 是现场使用的完整本地引用；`SourceTag`、`SourceReference` 记录来源，`Digest` 固定目标 manifest，`Id` 用于导入后的内容检查。操作系统固定 Linux，架构来自清单根字段。

先复用有身份与平台证据的本地镜像，证据不足时解析或拉取。固定 digest 的回放不得退回 tag、换平台或把索引摘要/image ID 当作目标 manifest。可用时记录创建时间和引擎报告大小，未知则省略；不为展示信息额外联网。

Podman 的 manifest inspect 若把已知 OCI/Docker 单镜像投影为 manifests:null 且省略 config，制作端先拉取原请求，再核对 Linux 架构、仓库关联及实际 manifest digest，随后只使用固定摘要。原请求已有摘要时始终按该摘要拉取；已有 config 时仍核对配置身份，未知媒体类型、损坏列表和不匹配的平台或仓库均拒绝。

清单 identity 关联 repository、tag、Linux 和 architecture；修改这些值会使旧 digest、timestamp、size 失效。只修改交付版本、标签或宿主发行版不改变基础服务镜像身份。

制作端通过 image ID 导出基础服务，不在缓存镜像上附加发行专属标签。应用构建、账号探针及辅助构建器使用本次唯一资源名。清理删除本次容器及匿名卷、临时镜像和构建器；保留有用的来源镜像和工具镜像，不执行全局 prune。

| 缓存层 | 身份与内容 | 失效及更新 |
| --- | --- | --- |
| 引擎镜像 | 来源镜像、平台、摘要及已验证关联 | 内容/平台证据不匹配时重新解析；基础服务 tag 不受 --refresh 控制 |
| 应用公共运行环境 | 按引擎、upstream、架构、运行时家族及主次版本分组；系统文件、curl/CA 和运行时，不含应用 | 签名包含底图 digest、平台与安装配方；校验归档哈希、长度、环境及运行时要求 |
| bootstrap | 用户缓存中按规范化 source 哈希、目标发行版、架构、收集脚本、底图、软件源标识和系统匹配条件隔离的系统包集合 | 显式导入优先，其次缓存；不受 --refresh 控制 |
| run 底图 | 外层引擎中的 systemd/转发工具底图，以配方和架构标识 | 校验归属；不包含任何已安装应用状态 |
| run 镜像存储 | 按应用隔离的内部 Docker 存储卷 | 仅在完整清理、环境匹配及干净标记成立时复用 |

文件缓存根为 Windows `%LOCALAPPDATA%/Zongsoft/containerizer`；Linux 使用绝对 `XDG_CACHE_HOME`，否则 `~/.cache`，再追加 `Zongsoft/containerizer`。公共运行环境位于 `runtime/<engine>/<profile>/`。

制作命令确定源目录后，通过 `context.Options.Switch("refresh", manifest.Evaluator.GetOption)` 展开并校验刷新开关。`plan` 只校验开关，不刷新缓存。开关不写入清单。

公共运行环境用单项锁协调。同一次制作同一环境最多 refresh 一次；refresh 也重新解析所需系统底图。新一代归档完整生成并校验后，原子替换 `environment.json` 指针；失败保留旧代。读取者持锁复制所选代，再清理过期归档。没有按时间自动过期的策略；缓存不包含应用配置、业务数据或数据库初始化结果。

手动清理前停止使用该缓存的制作/预演，只删除明确识别的缓存项。不要在活动进程持锁时删除 locks 目录，不要用全局镜像/卷 prune 代替定向清理；交付历史和现场升迁状态不属于这些可再生缓存。

### 镜像源

`RegistryMirrorSettings` 从指定目录读 Core Profile；共享 `RegistryMirrors` 处理精确 registry 匹配、来源顺序和取消。配置拒绝段落、重复仓库条目和空的候选地址。镜像源只改变获取路径，不改变逻辑仓库、固定摘要或平台。没有固定摘要时，第一个可用来源可解析 tag；身份确定后，其他来源必须匹配。

Podman 构建使用已验证的本地镜像并禁止拉取；Docker 使用独立 BuildKit builder 与临时配置，完成后清除 builder 及其缓存。run 将镜像源规则通过容器包资产之外的临时 JSON 交给内部在线拉取流程。`.mirrors` 和实际镜像源地址不进入完成清单或交付 JSON；不修改全局引擎配置、软件包源或凭据。

调用 Docker 或 Podman 构建前，`ContainerEngine.BuildAsync` 将制作进程明确设置的 HTTP/HTTPS/FTP/ALL/NO 代理环境变量（大写和小写）传入 `--build-arg`，远程引擎同样适用。未设置的变量不传递，显式空值原样传递；代理值不进入清单、Compose 环境或 Dockerfile 的 `ENV` 指令。

## 应用、Web 与服务准备

### 运行时与应用健康

`ApplicationPlanner` 从入口 DLL 的 `runtimeconfig` 选择 .NET/ASP.NET Core 运行时；显式 runtime-* 依赖必须匹配。自包含入口不额外安装框架运行时，但仍准备探测依赖。构建安装同主次版本的当前可用补丁，校验不低于包要求的最低补丁，并记录最终镜像实际报告的版本。`runtime=system` 使用底图已有的软件源。`ubuntu/版本` 在安装 .NET 9 及以上运行时时启用 `ppa:dotnet/backports`。其他显式配置的软件源使用对应的 Microsoft 仓库。底图是否提供指定版本取决于其架构和可用的软件源。

应用包在构建环境执行原安装流程，服务启动被构建适配控制；最终镜像只保留运行所需文件和前台入口，不把现场执行器作为应用启动器。

### 直接交付应用镜像

`package` 与 `image` 互斥。两种来源都生成 `Kind=application`，使用相同的维护、升迁、健康检查和恢复流程。只有安装包进入 `PackageReader`、绑定与 Web 规划、运行时解析和 `ApplicationImageBuilder`。已有镜像的 `ServicePlan.Package` 为空，Compose 省略 `entrypoint`、`command`、`working_dir` 和 `user`，保留镜像默认值。

规划时 `ImageReference` 解析名称、标签、仓库摘要或完整本地 ID。制作时先按原引用检查本地引擎与目标 Linux 架构。名称在本地不存在时走已有仓库和镜像源解析流程。能够确认仓库及目标平台清单摘要时，完成清单写入 `image=仓库@摘要`。仅有本地镜像时写入 `image=镜像ID`。指定 ID 必须在本地匹配，指定的仓库摘要也不能降级为标签或本地 ID。两种路径都按确认的 ID 导出镜像，复用现有离线应用协议。

镜像应用、基础服务和托管 nginx 的 `file!` 共用文件校验与收集逻辑，拒绝链接、缺失文件、非法容器路径及重叠挂载。清单可以按精确目标路径替换模板的 `[configuration]` 项。配置正文不求值，现场从已核验的发行目录只读挂载。显式 `health` 写入 Compose。省略时，制作端检查 Docker 的 `Config.Healthcheck` 或 Podman 的顶层 `Healthcheck`，让引擎执行镜像自带的检查。没有可用命令时拒绝制作。

### 应用绑定与健康检查

安装包应用的入口和环境值保留包内配置，Containerizer 不注入或改写 --urls。默认健康命令为 ["CMD-SHELL","kill -0 1"]；应用组件可以用 health 提供以 CMD 或 CMD-SHELL 开头的 JSON 命令数组。只执行明确声明的检查；指标、OTLP 导出及 gRPC 反射均不自动视为业务健康检查。

`ApplicationPlanner.ConfigureBindings` 读取安装根目录中已校验的 `.bindings`。每项 ServicePlan.Bindings 保存 owner、身份、别名、原始端点、直接发布模式和选定的代理连接。publish!<binding-id-or-alias> 接受 auto、none 或分号分隔的 transport://字面主机:端口。选择器必须唯一指向一个应用绑定；同时通过 ID 和别名重复覆盖会失败。auto 对已代理绑定只保留内部访问，其余绑定默认按原端口发布到 127.0.0.1。none 取消直接发布但保留代理路由。显式地址必须使用已声明的 TCP/UDP 传输并指向唯一容器端口；包含多个目标端口的绑定需要拆成明确声明。

生成的容器网络使用 IPv4。跨容器连接和直接映射因此要求存在 0.0.0.0 声明；同一绑定中符合条件的替代端点可以承担连接。选择保留 scheme、路径及路由选定协议。回环、固定 IP、DNS 和仅 IPv6 的声明不能证明在该网络中可达，需要连接或发布时失败。none 可保留仅内部使用的声明，但不能使经代理的回环后端可达。宿主发布地址可独立使用字面 IPv4 或 IPv6。工具不修改应用配置中的地址。

ServicePlan.PortMapping 保存地址、传输、宿主/容器端口及按应用限定的 binding/endpoint 引用。同一应用内相同物理映射合并引用，矛盾映射失败。socket 冲突按传输、地址族、地址和宿主端口判断，TCP/UDP 可同号。ContainerBundle 通过仅依赖 BCL 的模型校验身份、端点引用、选定连接和发布关系；执行器不依赖 Core。

### nginx 交接与渲染

WebPackage 要求安装根 JSON .bindings，以及 .web/nginx/<包名>.conf 和对应 .template。sites 引用 nginx 所属监听端点和 application 所属路由目标。空 sites 不要求 Web 资产，非空 sites 要求完整交接。工具不从任意 nginx 指令反向推断元数据。

WebIngress 将 {{zongsoft:binding:B:E}} 替换为选定的应用 DNS authority。两个身份必须属于已声明路由，每个被引用的路由目标都必须出现在模板中。TLS 名称和 HTTP Host 策略保持原样。RPM 原生宿主的系统 CA bundle 路径适配为 nginx 镜像内的系统 CA bundle；显式信任文件走受管文件标记。

{{zongsoft:file:BASE64}} 编码的 UTF-8 路径替换为受管资源路径。包内相对资源以应用根为基准且必须是普通文件；外部绝对路径要求在 nginx 组件中用 file! 显式提供。链接、非法路径、目标重叠和未知标记均失败。

nginx 主配置按应用 ID 排序 include；资产以只读方式挂载到 config/nginx 下，用户输出仍按组件顺序。监听按传输、地址和端口识别；唯一显式默认站点优先，否则取实际 include/声明顺序中的第一个站点。共享监听校验主机名归属及实际探测路由。

nginx settings 沿用 port=80:18080,443:none。覆盖同时作用于该容器端口的各项已声明传输，因此 TCP 和 QUIC/UDP 可同号。发布要求 IPv4 通配监听，可选 IPv6 通配监听须有一致的站点/默认关系；显式 none 记录在源绑定上。仅通配主机名的 TCP Web 入口需要具体探测名。UDP 保留在 Compose 和交付协议中，不冒充通过 TCP/HTTP 探测。Caddy/haproxy 不消费这套交接资产。
### 基础服务

`TemplateCatalog` 在读取参数时保留服务名，并用 `ServiceBuildContext.Reference` 记录目标模板、端口名称、依赖状态、原始 `format`、环境变量名和命令参数位置。`ServicePlanner` 在所有服务完成解析后按服务 ID 查找目标，核对模板并读取对应的容器端口。它只替换运行环境与指定参数位置的值，清单保留原服务名。多个引用共享同一条依赖，随后与静态依赖一起检查循环和安装阶段。草稿中含变量的服务名在制作时解析。

`ServicePlanner` 为使用 `format` 的引用方组件按需创建独立的 Core `TemplateEvaluator`。它使用固定文化区域，关闭命名空间回退和递归求值。唯一的变量来源包含引用方已解析的 `settings` 和本次引用的 `host`、`address`。选择端口时提供数值型 `port`，下一条引用省略端口时移除该变量。引用方的其他引用参数仍以服务名参与求值，结果与参数声明顺序无关。求值失败时报告组件、参数及 Core 错误位置，不输出格式文本或参数值。

规划阶段保留未发布端口的容器端口号。生成交付配置前，制作端移除宿主端口为零的映射，使 `containerizer.json` 与 Compose 记录相同的宿主发布。引用产生的依赖、环境和启动参数参与配置哈希。

`ServiceOptions` 管理环境合并、参数、端口、存储及 Redis/Valkey 持久化/认证命令。`ServiceImagePreparer` 在镜像固定后确认具有模板健康检查或镜像自带健康检查，设置认证环境并解析数字 UID/GID；`ContainerEngine` 保留实际引擎操作。

[Consul Server 模板](../templates/consul-server.template)使用 `-bootstrap-expect=1`，通过 `consul operator raft list-peers` 等待选出 Leader，未启用过期读取。[Client 模板](../templates/consul-client.template)将引用的服务名传给 `-retry-join`，不附加 HTTP 端口。Client 通过本机代理执行 `consul catalog nodes` 检查服务目录是否可查询。单查本机成员列表时，尚未连接 Server 的 Client 也能列出自己。

[RocketMQ Broker 模板](../templates/rocketmq-broker.template)检查 Broker 监听端口和内嵌 Proxy 的 Remoting、gRPC 端口。三个端口都可连接时，NameServer 可能还没有路由。健康检查会重试查询，直到 `mqadmin clusterList` 列出本机 Broker 地址。首次成功后在容器私有的 `/dev/shm` 里写入标记，后续只检查端口。只有比 `/proc/1` 更新的标记才有效，即使引擎在重启时保留共享内存，也会重新查询注册状态。健康状态不保证注册持续有效或特定主题能够收发消息。

[Dashboard 模板](../templates/rocketmq-dashboard.template)使用 NameServer 的默认端口和 Broker 的 `remoting` 命名端口，将两个内部地址分别写入环境变量。HTTP 健康检查只验证控制台首页可访问。验证集群连接时，可另行查询 `/cluster/list.query`，检查结果中是否包含预期的 Broker。

data-owner 可指定数字 UID:GID 或固定镜像中的账号/组；镜像以 root 入口再降权时仍可明确指定数据账号。持久目录启动前设置归属，同时保留清理标记。私有绑定挂载请求 SELinux 标签 `Z`，共享目录的写入方和读取方均请求共享标签 `z`。匿名卷不设置标签。目标发行版配置的根字段 `relabel=false` 可省略这些标签，内置 Debian 和 Ubuntu 配置使用此设置。未指定目标时仍请求标签。

`ServiceBuildContext.ApplyData` 将 `data!` 声明转换为 `ServicePlan.Mount`。每个共享目录使用 `<DataRoot>/.shared/<服务名>/<目录名>`，不会改变现有私有数据路径。`Mount.ValidateShares` 在制作和打开归档时核对唯一写入方与所有只读引用。执行器只为写入方创建目录并处理文件归属。读取方使用同一个绝对路径，Compose 禁止自动创建宿主目录。挂载关系参与配置哈希，运行时数据不打入归档，也不参与配置文件校验或权限调整。共享关系不会加入服务调度图。

临时数据使用匿名卷；基础设施启动使用 no-recreate，应用/入口重建时更新相应匿名卷。普通卸载移除本应用容器和临时卷，持久目录另按归属记录管理。

## 发行版配置

`Distribution.Catalog` 从[内置目录](../templates/distributions)和 `source/.containerizer/distributions/<名称>.profile` 读取配置。文件名提供主名称，根字段 `aliases` 提供别名。名称和别名忽略大小写，优先解析内置名称。首次查找项目配置时建立本清单的索引，拒绝名称冲突。`versions` 是必填的逗号分隔列表，按声明顺序取首项为默认版本。显式版本必须在列表内。制作端按规范化的 `名称@版本` 复用结果，现场执行器只消费 JSON。

直接使用 Core Profile 读取文件，禁用导入。节名以空格分层，镜像引用等值中的斜杠保持原义。先应用公共字段，再按键覆盖所选版本的根字段、`release` 和 `bootstrap`。例如 `[versions 10 release]` 可单独替换 `ID`。覆盖节必须对应已声明的版本，不能改写 `aliases` 或 `versions`。每个版本独立使用 Core `TemplateEvaluator`，仅提供 `${version}`，不读取清单、命令行、`.env` 或环境变量。

- `distribution` 约束目标主机并选择引擎依赖。只有 `bootstrap=existing` 可以省略，此时跳过系统版本检查，仍检查 Linux、root、架构、磁盘、端口与所需引擎能力。`[release]` 的键直接使用 `os-release` 的字段名，区分大小写，保留原有大写拼写。其他节的键由 Containerizer 定义。`[release]` 至少包含 `ID` 和 `VERSION_ID`。所有字段逐项匹配，只有 `VERSION_ID` 允许末尾 `.*`，例如 `9.*` 匹配 9 和 9.x。读取 `/etc/os-release`，不存在时读取 `/usr/lib/os-release`。
- `upstream` 只影响应用包。应用节优先于根级，缺省时按包格式选择。必填字段为 `image`、`format` 和 `manager`。允许的组合是 `deb/apt` 与 `rpm/dnf`。`name` 是可选说明。`runtime=system` 默认使用底图软件源，也可用 `debian/版本`、`ubuntu/版本` 或 `rhel/版本` 选择对应的 .NET 运行时安装流程。
- `[bootstrap]` 默认 `collection=import`，`engine` 为逗号分隔的候选包名，默认 `docker-ce`，`compose` 默认 `docker-compose-plugin`。集合必须含一个引擎和一个插件，RPM 根依赖也须同时声明两者。`collection=automatic` 使用这两个默认包名，必须提供 Docker 软件源标识 `repository`。收集前在隔离容器中核对底图的系统字段。已有流程无法满足要求时，使用预收集的集合。

## bootstrap 与交付协议

`ManifestFactory` 在清单根字段和命令选项求值后确定 `bootstrap`。未指定模式时，有 `distribution` 则取 `offline`，否则取 `existing`。`upstream`、`imaging` 和制作端引擎均不参与此选择。显式模式优先，缺少 `distribution` 时拒绝 `offline` 和 `online`。计划清单和完成清单都会写入实际模式，回放时沿用该值。

当 `bootstrap=existing` 时，制作端记录 `mode`，仅在指定目标发行版时记录 `profile`，包和根依赖列表为空。此模式跳过导入、缓存和收集。执行器依次检查 Docker 命令、服务版本、Compose 版本和 `docker compose up --help`。任一步失败即停止，不能转入软件包安装。预演创建空白系统，因此在连接外层引擎前拒绝这种容器包。

`alinux@3` 匹配 `ID=alinux`、`VERSION_ID=3`、`ALINUX_MINOR_ID=2104` 和 `PLATFORM_ID=platform:al8`。`anolis@8` 匹配 `ID=anolis` 且 `VERSION_ID` 为 `8` 或以 `8.` 开头的系统。两个配置都通过版本节覆盖与默认版本不同的字段。

`alinux@4` 对应 Alibaba Cloud Linux 4.0.x RPM 版。现场读取 `/etc/os-release`，要求 `ID=alinux`、`VERSION_ID=4`、`ALINUX_MINOR_ID=0` 和 `PLATFORM_ID=platform:alnx4` 同时成立。更新号不参与匹配。目标系统预演使用阿里云的 `alinux4/alinux4` 底图。只有显式选择该 upstream 的应用才使用此底图及其已启用的软件源。

在 `offline` 和 `online` 模式下，bootstrap 为目标发行版和架构准备 Docker、Compose 及依赖，记录包名、版本、架构、来源 HTTPS URL、依赖、哈希和长度。[内置发行版表](../README.zh-Hans.md#内置发行版)列出各配置的收集方式。DEB 收集脚本按发行版代号选择软件源。`BootstrapPackageBuilder` 给两种自动收集脚本传入同一份根依赖列表，包含引擎、Compose、`ca-certificates`、`tar`、`gzip`、`coreutils` 和提供 `findmnt` 的 `util-linux`。传递依赖由 APT 或 DNF 解析。缓存键包含收集命令，列表变更后旧缓存自动失效。需要导入的配置不会尝试其他发行版的软件源。RPM 集合另含 `requirements.txt` 和 `createrepo_c` 生成的 `repodata/`；计划通过 `requirements` 记录根依赖包名，通过 `repository` 记录仓库元数据的相对目录。

显式集合位置为 `source/.containerizer/bootstrap/<distribution>_<architecture>/`，包含 `bootstrap.lock.json` 和 packages。`build/Import-Bootstrap.ps1` 用 Collection、Profile、BaseImageReference、Destination 参数从带 `metadata.tsv` 的集合生成此结构；BaseImageReference 必须是精确 `repository@sha256:...`。导入和缓存均在消费时校验，不因存在锁文件就跳过文件检查。

按发行版配置匹配导入集合中的引擎包名。例如 Amazon Linux 可使用 `docker`，TencentOS Server 可使用 `moby`，openEuler 可使用 `docker-engine`。三者仍须包含 `docker-compose-plugin`。以下以 Alibaba Cloud Linux 为例，使用 `alinux@4_x64` 或 `alinux@4_arm64`，没有匹配的导入时直接失败。原始集合根目录存放 RPM 文件和以下内容。

- `metadata.tsv` 每行六列，依次为文件名、包名、版本、架构、HTTPS 来源地址和依赖描述。列之间用制表符分隔，无标题行。
- `requirements.txt` 每行一个根包名。集合与根依赖均须包含 `docker-compose-plugin` 以及 `moby`、`docker`、`docker-ce` 三者之一。例如可将 `moby` 和 `docker-compose-plugin` 分两行列出。
- 对集合目录运行 `createrepo_c` 生成 `repodata/repomd.xml` 和配套索引。导入脚本将根依赖写入锁文件，将包文件、元数据和索引放入 `packages/`。

offline 携带包文件；online 保留同样的锁与元数据，在现场按记录下载并校验，再禁用在线软件源执行本地安装事务。RPM 元数据在两种模式中均随包携带，并纳入容器包完整性校验。执行器将已校验的 RPM 与元数据放入私有缓存仓库，禁用其他仓库，只将根依赖作为 `包名 >= 0` 能力要求交给 DNF；依赖集合是可选候选，不强制逐包安装，已有兼容提供者（如 `coreutils-single`）可继续满足要求。本地仓库不启用 GPG 检查；执行前验证容器包和包文件的 SHA-256 完整性，不启用强制删除或跳过依赖。已有 Docker 时，当前实现检查 daemon、Compose 和命令能力后复用，不按锁逐包重装或自动升级已有引擎。

交付根布局如下；只包含实际需要的可选目录：

```text
containerizer                  内嵌英文和简体中文资源的原生执行器
install.sh / uninstall.sh       薄启动入口
README.md / README.zh-Hans.md   该容器包的操作说明
name[-tag]@version-arch.container
containerizer.json             执行计划
checksums.sha256                完整文件校验
compose.yaml                   已生成运行配置，无 build
images/                        离线镜像归档
packages/                      bootstrap 元数据与离线包
config/                        只读运行资产
migration/                     原始升迁归档及入口
```

制作端和执行器统一使用 JSON 协议 1。匹配条件、包管理器和预演镜像保存在 `target`，未限定主机时省略 `distribution`、`target` 和 `bootstrap.profile`。属性按模型 camelCase 输出，拒绝未知成员，不保留旧字段别名。包描述和 bootstrap 的完整底图引用叫 `baseImageReference`，布尔属性如 `isInMaintenance`、`isReinstall`、`isExplicitDefault` 直接体现模型语义。

`containerizer.json` 的哈希是发行内容身份；版本字符串本身不能替代内容身份。Files 列出其他资产的路径、长度、SHA-256；`checksums.sha256` 另包含 JSON 自身的哈希。`SourceHash` 指向内含完成清单。交付打开时检查协议、资产完整性、额外文件、路径、镜像平台、服务身份、Web 依赖关联及挂载约束。校验和用于一致性检测，不是数字签名或来源认证。

Compose 项目名来自规范化 name 加 name 哈希，不包含 tag 或版本。资产固定 image、platform、pull_policy=never、归属标签、日志轮转和只读/可写挂载。启动不构建或隐式拉取镜像；依赖顺序由 Manager 维护，单服务启动不连带重建依赖。

## 安装事务与恢复

安装使用应用锁；短时主机锁保护共享执行器、注册和目录归属。锁位于 `/run/containerizer`，独立于可被 purge 的资产；主机锁与应用锁文件名分开。

| 阶段 | 行为 |
| --- | --- |
| 校验与登记 | 校验交付、Linux/root/发行版/架构、磁盘与端口；检查共享执行器归属/协议能力，持久保存并复验资产，登记原事务 |
| `PrepareBootstrap` / `PrepareImages` | 准备引擎；离线导入或在线获取固定镜像，核对 ID/平台并设置现场引用 |
| 维护屏障 | 准备受管目录，先保存 `IsInMaintenance`，再停应用与入口 |
| `StartInfrastructure` | 首装或普通卸载后重装时按依赖顺序启动基础服务，每个服务启动前等待其直接依赖健康。升级跳过启动操作 |
| `CheckLocalInfrastructure` | 普通升迁前检查全部基础服务。显式编排时逐个检查升迁依赖，最后复查全部基础服务 |
| `ApplyMigration` | 保存尝试记录，调用原升迁入口，成功后再次 check |
| `ReadyToStart` | --no-start 或既有维护状态下停在此处 |
| `StartApplications` / `StartIngress` / `CheckHealth` | 依次启动应用、入口并检查健康 |
| `CommitRelease` | 恢复重启策略、写成功历史及当前发行指针，清除 pending |

制作端和归档读取端共用 `ContainerBundlePlan.Schedule`。它先登记 `provides` 对应的唯一升迁，再遍历服务依赖和按版本排列的升迁。普通服务依赖继承目标最早可启动的位置，`initialized` 还要求提供状态的升迁已经成功。一个服务有多个依赖时取最晚的位置。升迁依赖自身的初始化目标健康，并等待所有更早的升迁。若未声明 `dependencies` 和 `provides`，该升迁隐式依赖全部基础服务。循环依赖诊断列出涉及的服务和升迁序号。

首次安装和重装时，执行器依次启动当前可运行的服务、检查升迁依赖、执行升迁，成功后再启动下一组服务。升级复用已运行的基础服务。恢复时，成功的升迁只复核本地标记，失败的升迁仍须显式重试。执行器不单独保存 `initialized` 标志。

基础服务只能依赖基础服务。`image` 应用的 `dependencies` 复用 `ServicePlan.Dependencies`，可要求基础服务或其他应用健康。只有基础服务可以作为 `initialized` 的目标，状态由升迁提供。制作端与归档读取端都拒绝缺项、循环和跨阶段的无效依赖。安装包的 `dependences` 仍由运行时与 nginx 规划处理。

执行器按 `Schedule.Services` 的依赖顺序启动应用。每个应用在全部升迁和基础服务检查完成后才可启动，启动后须等自身健康才轮到下一个应用。基础服务只在下游需要或阶段检查时等待。Compose 使用 `--no-deps`，依赖等待由执行器负责。

每次启动或重启基础服务和镜像应用前，执行器重新检查各个直接依赖的健康状态，同一目标在本次检查中只等待一次。安装事务已执行或复核升迁。对当前发行执行 `start` 或 `restart` 时，执行器先按提供者去重，复核直接依赖要求的升迁成功记录和本地 `check`。单独重启一个组件时，检查失败会保留该组件的运行状态。

`DockerHost.WaitForHealthAsync` 要求容器正在运行且健康状态为 `healthy`，沿用各服务的启动宽限期、检查间隔、重试次数和超时。等待失败会中止当前阶段，阻止后续升迁和应用启动。`recover` 使用原事务重新检查。

prepare 在镜像准备后返回 `Prepared`；可能已安装共享执行器及系统依赖，不是纯只读检查。它不进入停机/升迁阶段。再次安装同一已成功发行会检查镜像与健康，不重新执行 SQL。

升级比较 name、distribution、architecture、project、dataRoot、包管理器及已记录的系统匹配条件，不能在应用升级时切换到或离开 `existing` 模式。基础设施 ID、image ID/digest、有效配置哈希、bootstrap 包名/版本/哈希集合及根依赖集合必须一致。有效配置涵盖环境、参数、端口、挂载、模板产生的运行字段与配置文件内容。普通卸载再安装也不能绕过这些检查。

### 维护和失败

`EnterMaintenanceAsync` 是统一停机入口。Manager 先保存维护标志；`DockerHost` 在修改容器前保存原重启策略，再设置 restart=no 并停机。一次停机内只校验、物化一次历史发行计划，按归属标记识别应用/入口容器；基础设施不会被 stop 命令关闭。保存失败时不越过持久化屏障；部分停机失败保留已写状态供后续处理。

阶段开始、成功、失败及升迁尝试均持久化。失败保持原事务和诊断，已产生的系统/数据变化不回滚，不自动启动旧应用。recover 校验原事务资产和 ID，继续该事务并保持 `ReadyToStart`；不能借恢复换包或清除已有失败记录。start 只接受可启动状态；维护或 pending 时拒绝 restart。

升迁按自身版本保存状态，成功记录须经原入口 check 核验后复用；相同版本的新归档也不能靠版本字符串跳过 check。Started、Failed、`Interrupted`、Unknown 均要求显式 retry-migration，且只接受当前事务对应版本。执行前保存尝试，apply 后 check 成功才记 `Succeeded`。日志记录版本、操作和退出码，不把任意脚本输出或 SQL 全文持久化到 Containerizer 日志。

### 资产保存与清理

`InstallationStore` 管理 `apps/<name>/installation.json`、`releases/<id>/assets`、成功历史及升迁目录。受管资产复制并校验后，运行挂载与恢复均使用稳定路径，原始解压目录不参与后续依赖。全局执行器通过归属哈希及协议范围检查复用或替换，未识别的同名文件报冲突；不按应用版本号更换执行器。

普通卸载保留注册、发行资产、升迁记录、日志、持久目录及镜像，删除本应用容器、匿名卷和网络。重装恢复基础设施容器并继续核验既有状态，不重新初始化已保留数据。

purge 顺序为：保存 `Uninstalling` → 维护/宿主资源清理 → 保存资源完成检查点 → 删除发行资产 → 完成目录/日志等清理 → 最后删除安装注册。失败保存 `CleanupFailed` 和残留原因；重试跳过已完成的资源阶段。Manager 保持顺序和断点，Store 承担历史、发行资产和最终注册的文件操作。

删除前核对实际所有权、目录标记、父子关系、链接和挂载边界；缺少证据不能视为清理成功。删除本应用镜像引用时保留其他容器或部署仍使用的内容。共享执行器、引擎、其他应用、原始交付介质和远端数据库不清理；不执行逆向升迁或全局 prune。

## 预演会话与进程执行

run 先由共享 `ContainerBundle` 验证归档，再创建带会话及应用归属标签的特权 systemd 容器，不挂载外层引擎 socket。外层原生架构必须匹配交付；内部 Docker 使用 overlay2 和独立存储，containerd 使用会话匿名卷。

安装状态与业务数据每次新建。内部 `ImageCache` 清除容器、业务卷、自定义网络、应用/旧镜像及多余标签，只保留当前基础设施/入口 image ID；停止内部引擎后才写干净标记。纯应用交付不保留空镜像存储。复用检查归属、挂载占用、环境、干净标记及镜像身份；清理失败则丢弃本次缓存，未知归属或仍被占用的卷报错。

TCP 转发通过内部 socat 接到实际宿主发布端口，外层读取真实端口映射；端口冲突有界重试。Web 探测连接本机 IPv4，保持请求域名、Host、SNI，禁用代理及自动重定向，使用系统证书验证。HTTP 5xx 失败，其他响应包括 404 可证明入口响应；不同于容器内只判断监听存活的检查。没有 Web 语义的普通 TCP 入口只测连接；UDP、集群通告地址和应用层回调不会自动改写。

应用直接发布的 TCP 输出由 `ReportEndpoint` 按 `PortMapping.Bindings` 中的应用及绑定身份查找所属服务的 application 绑定。每项绑定选取一个别名：优先选择未被同服务其他 application 绑定使用的别名（忽略大小写比较），再按长度、Ordinal 字典序选择。配置路径作为已有别名参与选择，没有独立的主别名字段；全部别名都重名时仍按长度及字典序选择。标签按 Ordinal 去重、排序后，以括号追加到实际本机地址后；无别名的绑定不贡献标签，基础服务和 Web 站点保持既有格式。不根据端口号推断标签，不增加协议字段。

`RunContext` 保持前台会话，建立后的失败现场保留到取消；清理使用独立时限，不沿用已经取消的工作令牌。退出码区分就绪后退出、启动取消和原始失败：就绪后正常退出为 0，启动期取消为 130，保留的失败沿用原退出码；清理失败不报告成功。应用锁与引擎标签分别防止并发会话和误删强制退出后遗留现场。

`IProcessRunner` 同时提供捕获输出 `RunAsync` 和实例流式 `StreamAsync`；引擎、预演安装与现场 logs 均通过注入的 runner。参数通过 `ArgumentList` 传递，UTF-8 stdout/stderr 分别处理；捕获模式持续排空双管道并限制诊断缓冲，流式模式逐行转发并返回原退出码。取消终止进程树。制作输出使用现有本地化回调和颜色，不通过测试包装入口改变行为。

## 平台与验证边界

| 层次 | 当前可据以判断的范围 |
| --- | --- |
| 源码实现 | 制作端 Windows/Linux 路径处理；Docker/Podman 制作与预演分支；目标 Linux x64/ARM64；发行版接受范围见 README |
| 自动化验证 | 制作端全部项目目标框架严格构建；两个测试项目；执行器 Linux 测试；配置、缓存、Web、进程取消、安装状态与清理失败路径 |
| 静态执行器 | 在 Alpine、Debian、Ubuntu、Rocky Linux、Alibaba Cloud Linux 3 和 4、Anolis OS 8 的 x64 镜像中用同一文件验证归档校验、子进程、`prepare`、`list` 和 `status`，Docker 与 Compose 使用命令替身。在 Alpine 和 Debian 中另验证 DNS、HTTPS 下载和不受信任证书的拒绝 |
| ARM64 模拟运行 | 在 Alpine 和 Debian 文件系统中用 QEMU 验证协议、双语诊断和归档校验。使用 QEMU 启动子进程，配合引擎和包管理器命令替身，验证 `prepare`、`list`、`status` 和 HTTPS 证书信任。尚未进行真机验收 |
| 发行版镜像 | 在[内置发行版](../README.zh-Hans.md#内置发行版)的 x64 镜像中核对包管理器、`os-release` 和 `existing` 包目标条件，运行原生执行器的 `--protocol`、`list` 和中文错误诊断。发行版矩阵的 ARM64 检查限于镜像架构清单和制作计划。引擎安装、应用运行时安装和完整生命周期仍需逐平台验收 |
| 隔离实际运行 | Windows + rootful Podman 下，Debian 13 x64 的 tar/deb 与 Rocky 9 x64 的 rpm 制作/预演；包含 daemon、Web、离线 bootstrap、隔离 MySQL/对象存储升迁、HTTP/指标访问、端口避让、会话数据隔离及清理 |
| Consul | 在隔离的 x64 Podman 网络中验证 Leader 选举、Client 加入、服务注册与发现、注销、键值读写，以及重启和重建后的恢复。ARM64 仅核对镜像元数据和清单规划 |
| RocketMQ | 在隔离的 x64 Podman 网络中验证向 NameServer 注册、查询路由、通过 Remoting 和 gRPC 发送消息，复用数据卷重建 Broker 后读回两条消息。Dashboard 使用默认端口 8082 和自定义容器端口 9191 时均能查询到 Broker 和测试主题。ARM64 仅核对镜像元数据和清单规划 |
| Canal 与 XXL-JOB | 在隔离的 x64 MySQL 上验证 Canal 的 Binlog Dump 连接、事件指标、表结构历史文件及 XXL-JOB Admin 的数据库连接、控制台和健康接口。未执行实际调度任务 |
| Elastic 日志链路 | 在 x64 Podman 隔离网络内验证 Filebeat 只读采集、Logstash 转发及 Filebeat 直连两种路径、Elasticsearch HTTPS 证书校验和入库、Kibana 可用状态。另核验制作归档的共享目录与 SELinux 配置，尚未在启用 SELinux 的目标机上验收 |
| Zipkin | 在 x64 容器中验证健康接口、提交和按 ID 查询追踪数据。以上新增服务的 ARM64 验证限于镜像元数据和规划，XXL-JOB Admin 仅提供 x64 |
| Alibaba Cloud Linux 4.0.x RPM | x64 发行版镜像中验证系统标识、无 ICU 时的原生执行器协议入口、中英文错误诊断及 Moby 客户端和 Compose 插件命令。验证 `existing`、`offline` 制包及禁用网络的包内仓库 DNF 测试事务。未执行引擎安装或服务启停 |
| 旧版系统 | 在 Alibaba Cloud Linux 3.2104 和 Anolis OS 8.8、8.10 的 x64 镜像中验证原生执行器协议入口、`list` 和中英文诊断 |
| 尚无完整目标验收 | 外层 Docker、rootless、其他发行版组合、真实 ARM64、域名 HTTPS 完整应用、独立生产主机及真实业务升迁 |

[构建环境](../executor/build/setup.sh)使用[公共 Alpine x64 初始化脚本](../../.shared/setup-alpine.sh)和 [Native AOT 发布函数](../../.shared/native-aot.sh)。构建机直接编译 x64 执行器，通过 Alpine 签名仓库准备 ARM64 系统库和头文件。SDK 根据目标 `os-release` 选择 Alpine 工具链，[CMake 配置](../executor/build/openssl.cmake)让 OpenSSL 适配库和最终链接使用同一架构的静态库。ARM64 静态 OpenSSL 交叉编译依赖这项配置，升级 SDK 时须重新验证。

[发布脚本](../executor/build/publish.sh)将 `linux-x64`、`linux-arm64` 映射到对应的 `linux-musl-*` 构建目标。每次发布都使用新的中间目录。脚本检查 ELF 位数、架构和 PIE 标志，发现程序解释器、共享库依赖或 `GLIBC_*` 版本要求时停止交付。工具包为每个架构保留一个执行文件。OpenSSL 等静态库更新后，需要重新构建并交付执行器。HTTPS 仍使用目标环境的证书信任配置。

内置模板的架构列表是输入能力声明，不是每个镜像 tag 的兼容保证。现场执行器采用 .NET 固定区域性模式，独立于系统 ICU。Linux x64 构建会分别在英文和简体中文环境下启动执行器，核对错误退出码和本地化输出。CI 还在 Debian 精简镜像中对同一文件执行 `--protocol` 和 `list`。按 `LC_ALL`、`LC_MESSAGES`、`LANG` 的顺序读取首个非空区域设置，为简体中文选择 `zh-CN` 资源，其他情况使用英文。应用与升迁程序仍有各自的运行依赖。用专属隔离环境验证软件包事务和生命周期，不把单元测试、交叉编译或共享内核预演描述为生产环境验收。

退出码由当前入口保留：0 成功；2 输入；3 平台/能力；4 获取、完整性或执行；5 bootstrap 事务；6 健康；7 升迁、恢复或执行器取消；8 现场锁冲突；9 卸载清理；制作/预演启动取消为 130。具体命令的阶段诊断与残留状态应和退出码一起判断。

终端警告使用暗黄色正文和粗体青色参数；错误使用暗红色正文和粗体紫色参数；成功提示使用绿色正文。异常类型以紫色标示，异常消息保留原文。四个工具共用仓库 `.shared/Utility.Output.cs`：`FormatOutput` 和 `FormatError` 构造 Core `CommandOutletContent`；`WriteOutput` 和 `WriteError` 统一终端与文本写入器的输出；使用命令执行器的工具通过 `HandleFailure` 输出异常并标记已处理，退出码由各工具决定。颜色由 Terminals 渲染。重定向的输出以及调用方提供的错误写入器保留纯文本和原通道。 同一共享文件还提供帮助文本高亮 `HighlightSyntax` 和阶段计时 `MeasureOutput`。计时由调用方提供本地化格式与阶段名称，在首次释放时输出，阶段失败时也保留耗时信息。

### 模型的所有者与序列化

`ServicePlan.PackageInfo`、`Mount`、`HealthCheck`、`WebSite` 只描述所属服务的输入包、挂载、健康检查和站点；站点的 `BindingInfo` 保存入口监听与源 binding/endpoint 引用。`ContainerBundlePlan.FileEntry` 保存包内相对路径、长度与哈希，`Migration` 保存本包携带的升迁归档、脚本、版本及组合身份。它们在所有者的分部文件中维护，嵌套关系不增加 JSON 层级或修改字段名称。

`ImagePlan` 也用于引擎解析及运行环境缓存，`BootstrapPlan` 可作为独立缓存/导入文档，因此保留独立类型。计划只保存声明；归档读取和释放由 `ContainerBundle` 负责，制作过程由 `ContainerBundleBuilder` 负责。

绑定文档的字段、身份算法和完整数据来源示例统一见 [Packager 实现说明](../../packager/docs/implementation.zh-Hans.md#binding-document)。例如 Web 的 `0.0.0.0:8069` 是源监听，代理连接 `demo-app:8069` 来自容器服务名，宿主的 `127.0.0.1:18080` 来自发布覆盖；三者分别保存在端点、连接及端口映射中。`none` 只取消直接发布，不能改变代理连接的可达性。

校验 `ports[].bindings` 与源应用、绑定、端点的归属，校验 `bindings[].connections` 的源端点和可连接替代端点，按 owner、地址族、IP、transport、宿主/容器端口检查冲突。`8443/tcp` 与 `8443/udp` 可并存；IPv4 与 IPv6 不互相补全。HTTP/3 发布需要 UDP，不能以 TCP 探测替代。默认进程检查仅表示 PID 1 存活；指标抓取、反射成功和业务处理成功有不同含义。ZeroMQ 发现、OPC 注册和公网 Endpoint 仍由组件运行配置负责，发布覆盖不改写这些协议字段。
