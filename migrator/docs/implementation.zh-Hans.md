# 升迁实现说明

hosting 的 `migrate.cmd` 是生成端交互包装，将工作目录固定为 hosting 根目录，产物输出到直属 `.migration/`。这个目录仅用于存放归档及外部脚本，归档内没有 `.migration/` 包装目录。packager 只按最终 Edition、版本、RID 定位产物，并显式传入安装状态目录；migrator 不负责宿主编译、插件部署或源版本回写。示例及脚本参数见 [hosting 脚本衔接](../README.zh-Hans.md#hosting-脚本衔接)。

数据库配置由 MigrationLoader.Databases 解析。[Zongsoft.Core](https://github.com/Zongsoft/framework/tree/main/Zongsoft.Core) 决定条目及导入覆盖；无导入的本地 [Zongsoft.Core](https://github.com/Zongsoft/framework/tree/main/Zongsoft.Core) 视图提供声明位置，用于还原跨库事件顺序和真正的空段；有效条目保留首次位置和最终来源。Provider.Prepare 在指纹计算前补齐建库默认值。Databases 保存管理员参数、有效设置、用户；有序 Steps 以 DatabaseIndex 引用 Databases 数组位置（从零开始），只有引用目标入计划。执行器先验证所有 SQL，再全部建库、全部建账号及映射、执行任务、追加授权。已有设置/密码不变。数据库 pending 仅保存目标和设置摘要，恢复未完成的新库配置。Amazon S3 保留既有解析执行路径，详见[数据库指南](../README.zh-Hans.md#database-configuration)。

MySQL provider 默认 `Secured=false`、`AllowPublicKeyRetrieval=true`，`Prepare` 在指纹计算前将两项补齐到计划。执行器在每次管理员/目标库连接中，将 `Secured` 映射为 `SslMode=Disabled` 或 `Required`，并将公钥获取设置传给 MySqlConnector。显式值保持不变；`AllowPublicKeyRetrieval` 仅用于 MySQL，必须为布尔值。

生成端 src 使用 [Zongsoft.Core](https://github.com/Zongsoft/framework/tree/main/Zongsoft.Core) Profile 与 Searcher 解析输入，MigrationLoader.Database 预处理 SQL 批次，AmazonS3 解析桶选项。MigrationBundle 收集完整原生产物和计划；Generator 使用 System.Formats.Tar 写 PAX，记录 Migrator（程序集名@版本）和 Runtime。项目不引用 packager。

版本解析前，共享 `Utility.CreateEvaluator` 组合命令选项、工作目录直属 `.env`（含显式导入） 和系统环境，工具启用 Fallback，默认值由 Core 在全部普通变量缺失后查询。`Utility.LoadEnvironmentProfiles` 使用 `Profile.Load`，章节层级以点号连接为命名空间，条目名中的点号和连字符改为下划线，根条目属于默认命名空间，同时保留 [Zongsoft.Core](https://github.com/Zongsoft/framework/tree/main/Zongsoft.Core) 空值和导入语义。仅跳过打开阶段的缺失文件，其余读取及解析错误传播。变量按需展开、每次调用独立，不修改进程环境；全部输入共用变量视图，不随各输入所在目录改变。

变量契约使用 `Zongsoft.Common.IVariables`。命令选项直接使用 `context.Options`，工具计算值保存在 Core `Variables` 中，`.env` 保留 `Profile.ToVariables()` 视图，系统环境直接使用 `Variables.Environments()` 实时读取，不复制、不改写名称或值。环境来源只提供默认命名空间，Windows 忽略大小写，Unix/Linux 区分大小写；参与模板的路径值使用 `/`，其余转义遵循 Core。`TemplateEvaluatorOptions.Fallback` 显式设为 true；同一命名空间按 Providers 顺序查询，全部未找到才逐级进入父命名空间及全局，最后允许来源自身已声明的默认值。首个命中即生效，包括 null。指令参数评估沿用父评估器的 Fallback、Recursive、Culture 和 MaximumDepth；不带命名空间的模板无需额外语法。默认空间用 `${name}`，具名空间用 `${io.rustfs:access_key}`；章节层级以点号连接，条目名及命令选项名中的点号和连字符转换为下划线，非法配置名称不提供变量，配置名称冲突仅在查询时失败。

命令选项集合 context.Options 只注册一次，放在配置及系统环境之前。Core VariablesExtension.TryGetValue 按每一级命名空间查询全部来源，普通查询均传入 false；全局也全部未找到后，才以全局命名空间传入 true 查询已声明的默认值。因此全局优先级为显式选项、工作目录的 .env（含显式导入）、系统环境、命令默认值。HasDefaultValue 区别未声明与显式 null，缺省不合成类型零值。工具直接读取、递归模板和指令参数评估共享 Fallback 设置；计算出的覆盖值放在最前面的 Variables 中。

制作端模板直接通过 Core `TemplateEvaluator.Evaluate` / `TryEvaluate` 求值，启用 `Recursive`，默认上限为 64（根模板和递归字符串均计层）。所有输入遵循 Core 转义；`\${name}` 输出字面引用，`\\` 输出字面反斜杠。路径优先使用相对路径，绝对路径使用 `/`，例如 `../.shared/${product}.env` 或 `D:/deploy/${scheme}`。未知变量、循环和深度超限按 Core 错误契约处理。

`.env` 的指令参数通过 `Directives.Processing` 求值，查找顺序为显式选项、当前文件已读内容（含已完成导入）、环境/默认值。不读取后文，不隐式查找导入父文件的局部变量。制作清单的回调先查本次命令的实际值，再查当前 Profile，全部未命中后才查描述符默认值。每条 import 使用完整参数导入一个文件，原始声明和条目值不被模板结果改写。Profile 只负责读取和导入，模板评估由工具显式发起。

所有变量（包括 `framework`）统一遵循首个命中生效：null、空字符串、false 和 0 都不会触发下层回退。只有未提供该值时才继续查找；需要有效值的业务操作负责校验并在无法继续时报告错误。

数据库与 Amazon S3 从声明来源向根目录逐级查找 `<输入名>.ini`，然后查找 `postgres.ini`、`postgresql.ini` 等 provider 别名文件。保持就近选择完整配置、仅合并显式导入的规则，错误将来源位置与原因分行显示，候选参数文件按查找顺序逐行列出；共享 `Utility.Indent` 使用平台换行并保留嵌套详情的缩进。参数文件和显式导入路径使用 `.ini`。通用 `.env` 变量导入不参与连接配置的跨文件合并。

`MigrateCommand.Version.cs` 的私有嵌套类型 `VersionSource` 负责解析。主流程排除环境及 `.env` 隐式提供的 version、edition，仅从命令选项取值。解析器展开版本输入并优先识别数字版本；默认或显式目录先通过 `ApplicationManifest.Load(Stream)` 读取直属 `.edition`，仅清单缺失时才通过 `ApplicationIdentifier.Load(Stream)` 读取 `.version`。显式文件名以 `.version` 结尾时忽略大小写使用标识读取器，其他名称使用清单读取器。读取和格式错误保留完整路径，不换解析器重试。

来源选择与产物 Edition 分离：显式非空 Edition 选择清单项并保留拼写；否则从 Current、唯一 Edition 或顶层版本取得版本号，不据此填入产物 Edition。多个 Edition 且无 Current 时要求选择。标识文件提供版本号，显式 Edition 可覆盖或补充其 Edition。未显式指定时产物 Edition 为 null，数字版本和具名 Current 均如此。最终版本必须非零。源文件（含 Current）从不保存。

进程入口使用 `tools/.shared/Utility.cs` 逐项保留参数边界，并转义反斜杠，保留空值与含空格的 Windows 路径。可能含变量的命令选项先作为字符串进入命令；版本来源解析后回填版本号和 Edition，并为本次命令建立独立 `MigrationOptions` 选项对象，按需递归展开其他值并在类型转换之前完成。检查同名产物前，通过 [Zongsoft.Core](https://github.com/Zongsoft/framework/tree/main/Zongsoft.Core) 的 `context.Options.Switch("overwrite", evaluator.GetOption)` 取值并严格校验。枚举使用 [Zongsoft.Core](https://github.com/Zongsoft/framework/tree/main/Zongsoft.Core) 转换，不额外检查成员定义。`--name` 独立于版本文件，输入和输出路径始终以当前目录为基准；全过程不保存版本文件。计划协议和原生执行器不参与源版本查找，只接收最终身份。命令测试覆盖版本号、文件、目录及默认来源、Edition 选择、变量展开，以及失败时源文件和已有输出保持不变。

.shared 通过 Compile Link 分别编译到生成端与 executor，不生成共享 DLL。MigrationPlan 采用 partial 和嵌套 Step/Script/Bucket/Database 及 Database.User、源码生成 JSON；Source/Content 仅在生成端扩展，参数及计划校验由共享代码负责。源码生成 JSON 的字段和指纹规则见[制作阶段的高级说明](#plan-fields-and-fingerprint)。

executor 使用显式工厂选择六种数据库或 Amazon S3，实现连接、建库、顺序提交、校验和、锁、状态及 pending。所有 SQL 每次 apply 均执行，不维护逐文件成功历史。数据库/Amazon S3 驱动只在执行器声明，TDengine 使用 WebSocket。

外部脚本与归档使用同一前缀 `<name>[-<edition>](migrate)@<version>_<RID>`，name 原样使用，无 Edition 时省略对应部分，仅扩展名不同。计划名称及默认状态目录保留既有升迁后缀规范化规则，以复用持久状态。脚本写入确切归档名、无版本状态名及计划指纹；第二参数可覆盖状态目录。check 只比较 ready；apply/status 创建临时目录，直接解压归档到该目录，调用根目录的 `migrate.sh` 或 `migrate.cmd` 入口传入动作和持久状态目录，返回执行器退出码并清理临时目录。packager 的安装脚本与 systemd drop-in 均调用这个外部入口，不理解 SQL 或计划字段。

两个产物通过 `tools/.shared/ArtifactPublisher.cs` 先写入输出目录下的私有暂存目录，再备份/替换目标；异常恢复原输出。该类也供其他工具的单文件写入和复制使用，单文件直接原子替换。`MigrationBundle` 为计划计算一次指纹，归档中的 `id` 和外部启动脚本使用同一值。归档根目录存放 `migration.json`、`id` 和内部入口。`MigrationBundle` 将所选 RID 的原生发布文件整体映射到 `.library/`，保留相对路径。Windows 的 `migrate.cmd` 从该目录启动执行器，DLL 与可执行文件位于同一目录。SQL 路径为 `.artifacts/<provider>/<序号>.sql`，相对于解压根目录。执行器以计划所在目录为根，只允许读取其 `.artifacts/` 子树中的脚本。路径参与计划指纹，生成端、启动脚本与执行器必须采用同一布局。归档中的 migration.json 权限为 0600，其他数据 0644，入口 0755。Unix 下外部归档 0600，脚本 0755。归档仍可能含普通 `Password` 或 Amazon S3 凭据，应限制访问。

Linux 需要匹配的 CPU 架构、允许执行程序的临时目录、POSIX sh、tar/gzip 和基本命令行工具。Shell 命令替换会去掉末尾换行，因此 Linux 入口先用 `wc -c` 检查字节数，再用 `cat` 读取标记并比较指纹。TLS 使用目标环境的证书信任配置。涉及 Kerberos/GSSAPI 等额外原生库的认证方式需要单独验证。Windows 需要系统 PowerShell、tar.exe 和发行目录内的原生 DLL。目标机无需 .NET。AOT 不启用 invariant globalization，保留中英文资源；原生产物位于 `executor/src/bin/<配置>/net11.0/<RID>/publish/`，同级 logs/ 和 symbols/ 分别保存日志/架构检查及符号。普通构建和独立发布通过文件链接收录到程序目录的 .migrator/<RID>/；NuGet 制包仅在 tools/.migrator/<RID>/ 保存一份，并移除包内各框架的重复副本。MigrationBundle 先检查程序目录的 .migrator/，该目录不存在时定位 tools/<TFM>/any/ 上两级的共享目录。不向源码目录写入原生产物。第三方 AOT 警告保留并审查，不屏蔽。

制作端、执行器及共享代码的中文资源均使用 `zh`，由 .NET 按当前界面区域性逐级查找。例如，`zh-TW` 经 `zh-Hant` 回退到 `zh`，`zh-CN` 经 `zh-Hans` 回退到 `zh`。

通用包版本由仓库根 Directory.Packages.props 管理；数据库驱动与 AWS SDK 在执行器项目通过 VersionOverride 维护。所有项目使用根 Directory.Packages.props 指定的 CodeAnalysis 版本，严格构建之外运行 IDE0049 verify。资源使用 ResXFileCodeGenerator；不编写本地化测试。普通构建不依赖 packager，也不启动容器。

MigrationPlan 使用 Name 保存规范升迁名称，状态文件对应 name；使用 Steps 和 Databases，Step 与 Database 的连接设置统一命名为 Settings。步骤没有 Id，执行器按数组位置设置 MigrationContext.StepNumber；Database 不再保存 Id；Step.DatabaseIndex 引用 Databases 数组位置（从零开始），执行前校验范围及 provider 一致性，Amazon S3 省略该字段。数据库初始化、步骤执行和状态使用同一索引，状态字段为 databaseIndex。去重及 pending 恢复仍使用实际目标键，与数组位置无关。格式化序列化上下文复制 Serialization.Default.Options（包括 WhenWritingNull），与紧凑指纹共用空值规则，不在成员上重复注解。SQL 中间文件序号不补零，执行以列表顺序为准。

## Native AOT 构建脚本

构建脚本位于 executor/build：

- [公共 Alpine 初始化脚本](../../.shared/setup-alpine.sh)校验 musl SDK，通过签名 APK 仓库准备 x64 构建工具和 ARM64 Sysroot。两个工具各自使用独立的 Pod 和缓存。[公共发布函数](../../.shared/native-aot.sh)将交付目录 `linux-x64`、`linux-arm64` 映射到 `linux-musl-*` 构建目标，每次使用新的中间目录并检查 ELF 文件。
- [Migrator 发布脚本](../executor/build/publish.sh)选用 SQLite 的 musl 原生库，按托管包版本和目标架构选择 [DuckDB 官方 musl 归档](https://github.com/duckdb/duckdb/releases)，校验 SHA-256 后解压。Full 包自带的 Linux 二进制文件面向 glibc，不进入升迁包。
- 每份 Linux 归档自带 `ld-musl`、C++ 运行库、zlib、OpenSSL、ICU 库及完整数据，第三方许可文件随包放入 `.library/licenses/`。发布时检查程序解释器、每个 ELF 文件的架构及各库的直接依赖是否齐备。libc 由加载器自身提供，符号文件单独存放。
- 制作端检查加载器和执行器的 ELF 头，两者的权限均为 0755。内部 `migrate.sh` 将 `ICU_DATA` 和 `ld-musl` 的 `--library-path` 都指向解压目录下的 `.library/`，在 glibc 和 musl 主机上均保留数据库驱动的区域性支持。运行时应保留完整目录，通过脚本启动。随包运行库更新后需重新构建并交付。
- `publish.ps1`：在 Windows 本机使用 SDK 默认 publish/ 目录发布 win-x64 执行器，检查 PE 架构并分离符号文件。

这些脚本只服务于构建，不随升迁包在目标机执行。

## Native AOT 验证

原生发布后检查 ELF/PE 架构、依赖文件、全球化资源及 Linux 执行权限。Linux x64 构建在 `C` 和 `zh_CN.UTF-8` 两种环境中无参数启动原生执行器，要求两次都返回 2 并以对应语言输出用法。使用无 .NET 和系统 ICU 的隔离 Linux 目标验证 SQLite/DuckDB 的 apply/status/check、重复执行、失败重试、锁、临时目录清理及跨版本状态。ARM64 的交叉编译、QEMU 模拟运行和真机验证分开记录。

Native AOT 的裁剪和动态代码警告涉及 SqlClient、ConfigurationManager、DuckDB 和 Zongsoft.Core 的反射调用。完整日志位于 `executor/src/bin/<Configuration>/net11.0/<RID>/logs/publish.log`。保留并逐项审查警告；普通构建成功或原生文件生成成功均不能证明驱动高级功能可用。网络认证、复杂数据类型及真实 Amazon S3 服务需按实际使用场景验证。

生成端回归覆盖输入、SQL 批次、命名、覆盖恢复和进程交接；执行器回归覆盖计划校验、数据库执行、状态、Amazon S3 pending 及 TDengine 会话。命令见 [README](../README.zh-Hans.md#build-and-test)。

MigrationPrivileges 将 20 项统一能力规范化，并在指纹之前将 Permission 展开为计划中的有效权限数组。驱动合并原生权限并补齐连接、schema、序列依赖，新增授权限定目标数据库。MySQL 检查角色 SHOW GRANTS；PostgreSQL 通过 pg_shdepend 验证角色范围，并检查 DDL 对象所有权；SQL Server 直接授予数据库、schema、对象权限。执行器仅对内部构造的 MigrationPrivilegeException 输出安全的能力上下文，服务端异常仍只输出类型。未来对象和原生粒度限制见[数据库配置参考](../README.zh-Hans.md#database-configuration)。

`MigrationProfile` 使用 `ProfileOptions.Loading` 校验根文件和每个实际导入的文件，使用 `Loaded` 校验解析结果；两类回调都包含根文件。来源栈在读取前入栈、成功完成后出栈，使失败诊断保留实际来源。导入使用内置默认行为，缺失文件跳过，最大深度为 64（包含根文件）。

终端警告使用暗黄色正文和粗体青色参数；错误使用暗红色正文和粗体紫色参数；成功提示使用绿色正文。异常类型以紫色标示，异常消息保留原文。四个工具共用仓库 `.shared/Utility.Output.cs`：`FormatOutput` 和 `FormatError` 构造 Core `CommandOutletContent`；`WriteOutput` 和 `WriteError` 统一终端与文本写入器的输出；使用命令执行器的工具通过 `HandleFailure` 输出异常并标记已处理，退出码由各工具决定。颜色由 Terminals 渲染。重定向的输出以及调用方提供的错误写入器保留纯文本和原通道。

帮助入口在解析业务命令之前匹配独立的 `--help`/`-h`，通过共享 `FormatHelp` 和 `HighlightSyntax` 组织显示；不会加载变量文件或进入文件处理流程。总耗时通过共享 `MeasureOutput` 统计，由工具提供本地化 `Output.Elapsed` 资源及输出回调，首次释放时输出一次；退出码和成功/失败判断仍由业务流程决定。

## 数据库计划的用户模型

数据库用户由 `MigrationPlan.Database.User` 表达，并保存在 `Database.Users`。例如数据库项声明 `Name=orders`，其 Users 包含 `Name=reader`、`Permission=readonly`，则 reader 的权限随 orders 数据库执行；Host、Privileges、Roles 与初始密码也属于这个用户声明。共享模型、权限校验和执行器使用同一嵌套类型。

MySQL 执行器用 `SHOW GLOBAL VARIABLES WHERE Variable_name = 'partial_revokes'` 精确查询开关。MySQL 5.7 返回空集，与开关关闭时一样，生成库级授权时转义库名中的反斜杠、`_` 和 `%`。开关开启时直接引用库名。查询出错会中止授权。

### 两阶段求值与执行状态

`MigrationLoader` 通过默认指示符 `$` 的 `TemplateEvaluator` 读取参数。段名用于定位配置，数据库和用户段的可选 `Name` 映射到计划中的实际名称。计划中的字符串保留 `@{...}` 的大小写和位置。制作和加载计划时校验结构、参数名、静态值和引用关系，延后依赖运行时值的转换、派生默认值和校验。例如 TDengine 的 `Keep` 含运行时变量时，未指定的 `Duration` 要等确定保留天数后才能计算。

每次 `apply` 都通过计划的源生成 JSON 契约创建执行副本。`MigrationPlan.ResolveParameters` 在副本中对含 `@{` 的参数调用 `TemplateEvaluator`，设置 `Sigil = '@'`，只注册 `Variables.Environments()`，关闭递归。已在制作时完成的普通字符串不再解码。环境值中的模板和反斜杠保留原文。角色与权限列表在求值后拆分，桶选项在制作时分词，标签值中的逗号不会产生新选项。

执行副本按照实际值重新检查端口、路径、目标唯一性、跨库账号密码一致性、权限和桶参数。求值失败只报告计划字段和错误码。全部参数通过校验后才获取状态锁，随后校验所有 SQL，再按原顺序初始化及执行。驱动只接收副本，退出时恢复原数据库列表。序列化、指纹及 `ready` 始终使用原始计划。`status` 和 `check` 不读取目标环境变量。

<a id="plan-fields-and-fingerprint"></a>

## 高级升迁包细节


Steps 以数组位置标识，不保存独立 Id：数组位置决定执行顺序，日志和状态使用从 1 开始的步骤序号。Database 同样不保存 Id：Step.DatabaseIndex 为可空整数，引用 Databases 数组位置（从零开始）。SQL 步骤必须填写范围内且 provider 匹配的索引，Amazon S3 必须省略；索引 0 仍写入 JSON。不同服务器上的同名数据库分别占用独立数组项。SQL 文件名使用不补零的十进制序号（1.sql、2.sql、…、10.sql），每次 Load 按 provider 从 1 编号；执行依据 Steps 和 Scripts 数组，不按文件名排序。源码生成 JSON 统一忽略值为 null 的模型成员，格式化计划与紧凑指纹序列化共享规则；false、空字符串、空集合仍保留。Source/Content 和计算键继续使用无条件 JsonIgnore。状态记录 phase（validation/databases/users/steps/permissions/complete）、step（从 1 开始，非步骤阶段为 null）、databaseIndex（从零开始的目标数组索引，无目标时为 null）。

`migration.json` 是升迁制作工具生成、migrator 读取的 UTF-8 JSON 对象。它保存已解析的执行输入，字段名按下表输出；运行器读取属性名时忽略大小写。

| 字段 | 类型 | 含义 |
| --- | --- | --- |
| `Name` | 字符串 | 规范升迁名称，包含自动补全的升迁后缀及 Edition（如有），例如 `zongsoft-migrate` 或 `zongsoft-migrate-enterprise`。 |
| `Version` | 字符串 | 制作升迁产物时指定的版本。 |
| `Runtime` | string | 目标 RID：`linux-x64`、`linux-arm64` 或 `win-x64`，参与指纹并在执行前校验 |
| `Title` / `Summary` / `Description` | string? | 可选展示文本；未设置时不输出，参与指纹 |
| `Steps` | 数组 | 按有效声明和来源顺序执行的 SQL/Amazon S3 任务，在建库及创建用户之后执行。 |
| `Steps[].Provider` | 字符串 | 规范升迁器名称：`mssql`、`mysql`、`sqlite`、`duckdb`、`postgres`、`tdengine`、`amazon.s3`。 |
| `Steps[].Settings` | 字符串键值对象 | Amazon S3 连接参数；数据库任务为空对象，数据库参数保存于 Databases。 |
| `Steps[].DatabaseIndex` | 整数? | Databases 数组索引（从零开始）；SQL 步骤必填并校验范围及 provider，Amazon S3 省略。 |
| `Databases` | 数组 | 仅包含被引用并去重的数据库初始化描述。 |
| `Databases[].Provider` / `Name` | 字符串 | 规范 provider 名与实际目标库名；初始化描述通过数组位置引用。 |
| `Databases[].Settings` | 字符串键值对象 | 填充默认值的管理员连接设置，网络数据库的 `Password` 可含运行时模板。 |
| `Databases[].Options` | 字符串键值对象 | 有效建库设置和命令超时。 |
| `Databases[].Users` | 数组 | 此引用数据库下声明的全部用户。 |
| `Databases[].Users[].Name` / `Password` / `Permission` | 字符串 | 账号名、初始密码、权限配置，可含运行时模板。 |
| `Databases[].Users[].Privileges` / `Roles` | 字符串数组 | 权限与角色列表。含模板的列表以未拆分的字符串保存，求值后合并 Permission 预设并规范化。 |
| `Databases[].Users[].Host` | 字符串? | MySQL 账号主机，默认 `%`；其他 provider 省略。 |
| `Steps[].Scripts` | 数组 | 数据库任务的有序批次列表；Amazon S3 任务为 `[]`。 |
| `Steps[].Scripts[].Path` | 字符串 | 相对于升迁归档解压根目录的批次路径，例如 `.artifacts/mysql/1.sql`。同类任务共享目录和连续编号。 |
| `Steps[].Scripts[].Checksum` | 字符串 | 包内批次实际 UTF-8 字节的 SHA-256，使用大写十六进制。执行器在执行前按流读取文件并校验。 |
| `Steps[].Buckets` | 数组 | Amazon S3 任务的桶描述列表；数据库任务为 `[]`。 |
| `Steps[].Buckets[].Name` | 字符串 | Bucket 名称，例如 hosting 的 `attachments`。 |
| `Steps[].Buckets[].Public` | 布尔值 | `true` 表示配置公共读取策略；`false` 表示私有桶。 |
| `Steps[].Buckets[].Access` | 字符串，可省略 | 仅在访问模式为模板时保存，执行时转换为 `Public`。 |
| `Steps[].Buckets[].Encryption` | 对象，可省略 | 默认加密配置，包含 `Mode` 和可选 `Key`。 |
| `Steps[].Buckets[].Encryption.Mode` | 字符串 | `sse-s3` 或 `sse-kms`。 |
| `Steps[].Buckets[].Encryption.Key` | 字符串，可省略 | SSE-KMS 使用的已有密钥标识；仅适用于 `sse-kms`。 |
| `Steps[].Buckets[].Versioning` | 字符串，可省略 | `enabled` 或 `suspended`。 |
| `Steps[].Buckets[].Tags` | 字符串键值对象，可省略 | 桶标签，键名区分大小写；不是 INI 中带 `tag.` 前缀的原始选项名。 |

省略的桶配置不发送对应配置请求。`Script.Source` 和 `Script.Content` 只供升迁生成端使用，不写入 JSON；原始 INI/ENV 路径和本机 SQL 源路径也不作为协议字段保存。连接参数可能包含密码或密钥，文件权限为 `0600`。

计划指纹不保存在 JSON 内：升迁制作工具对模型的无缩进 JSON UTF-8 字节计算 SHA-256，将大写十六进制结果写入 `id`；运行器全部执行成功后写入状态目录的 `ready`。它不是对带缩进的 `migration.json` 文件直接计算摘要。有效数据库设置及用户、参数、脚本路径、校验和、桶配置以及数组顺序均参与指纹；缩进和文件换行不参与。指纹用于当前安装计划的完成判断，不是签名或逐脚本执行历史。
