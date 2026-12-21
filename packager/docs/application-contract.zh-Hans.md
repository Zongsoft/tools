# 应用运行要求与安装包交接契约

[English](application-contract.md) | [简体中文](application-contract.zh-Hans.md)

[Packager](../README.zh-Hans.md) 记录主服务和应用运行要求。[Containerizer](../../containerizer/README.zh-Hans.md) 在规划与制作时核对安装载荷、包内声明和容器清单。

## 声明与职责

| 输入 | 负责的工具 | 含义 |
|---|---|---|
| `--runtime:java@21` | Packager | 声明应用所需的语言运行时和可选版本约束。 |
| `--libraries:libstdc++;openssl@3` | Packager | 声明额外原生运行库及可选 ABI，适用于插件和延迟加载。 |
| `--dependencies` | Packager | 声明目标系统包管理器的软件包关系。 |
| `runtime`、`libraries` | Containerizer | 在安装包约束内选择运行时，补充运行库，并按发行版准备与验证镜像。 |
| `dependencies` | Containerizer | 表示组件之间的启动顺序与就绪条件。 |

Packager 离线校验启动命令、最终安装路径、运行时类别、框架元数据和 ELF 架构，交付运行要求。主机安装由目标环境满足这些要求。不同发行版及独立归档的供应方式不同，因此声明 Java 不会自动写入某个发行版的 JRE 软件包依赖。制品下载、摘要、缓存、系统库映射及最终版本探测由 Containerizer 管理。

## 文件与身份

三种格式的服务包都在安装根交付普通 UTF-8 JSON 文件 `.application`，权限为 `0644`。该文件独立于 [`.bindings`](implementation.zh-Hans.md#binding-document)，两者的大小上限均为 1 MiB，深度上限为 32。拒绝同名载荷、链接、重复字段、未知版本或字段以及显式 `null`。

```json
{
  "version": 1,
  "service": "example@worker.service",
  "directory": "bin",
  "command": ["java", "-jar", "/opt/zongsoft/server/bin/server.jar"],
  "runtime": "java@21",
  "libraries": ["zlib"]
}
```

- 生成服务和已有服务共用同一模型。服务存在时写入文件，无服务时省略文件并拒绝仅供服务使用的运行要求。
- `service` 是安装根内主服务的相对路径。主服务文件使用 UTF-8 编码，可带 BOM。Packager 原样收录已有服务文件，两个工具读取服务声明时均跳过开头的 BOM。示例中的 `@` 是 systemd 实例标识的一部分。包身份来自包元数据，容器组件身份来自清单节名。三者独立校验，不互相推导。其他辅助服务不会参与主入口选择。
- `directory` 是相对于安装根的规范路径，根目录用 `.`。禁止越界和链接逃逸。`command` 是按共享规则解析的完整参数数组，保留参数顺序。消费者核对选中服务的 `WorkingDirectory` 与 `ExecStart`，不一致时拒绝。账号、环境及停止信号仍取自该服务和清单。
- `runtime` 和 `libraries` 可省略。写入规范名称与显式版本约束，不写制作机版本、默认制品、环境变量值、凭据或下载地址。`file!` 不能覆盖交接文件。

必填字段为 `version`（整数 `1`）、`service`、`directory` 和 `command`。可选的 `runtime` 为字符串，`libraries` 为非空字符串数组。写入前统一别名，合并可兼容的重复运行库声明并按名称排序。主服务的 `[Service]` 段须包含唯一的工作目录和前台启动命令。缺少此文件的旧包需要重新制包后才能作为 `package` 应用使用。

用户、用户组、环境变量和停止信号只保存在主服务文件中。两个工具使用同一个[服务解析器](../../.shared/ApplicationDocument.Service.cs)。Packager 原样交付已有服务，Containerizer 在规划时检查服务的运行身份和环境声明能否用于容器。`.application` 的字段集合不随这些指令变化。

主服务可以指定具体实例，例如 `worker@east.service`，不能使用未实例化的 `worker@.service`。解析器先将行末未转义的反斜杠替换为空格，跳过中间以 `#` 或 `;` 开头的注释，再按逻辑行读取指令。续行中的 `ExecStart=`、`User=` 等文本属于前一条指令。文件末尾未完成的续行会被拒绝。容器环境赋值仍限单行。

Packager 生成 `.application` 时，对需要检查的安装条目逐一固定内容，校验和归档编码共用同一份快照。已有主服务保留原始字节，包括 BOM 和换行符。RPM 文件摘要与 CPIO 载荷使用相同字节。快照仅在一次制包期间有效，文档中不增加快照字段。

运行时和运行库各有独立的[名称与别名表](../../.shared/ApplicationDocument.Requirements.cs)。制包、读包和清单规划均按同一张表解析各自的名称，忽略大小写。写入 `.application` 和草稿时使用规范名称。例如 `JRE@21` 对应 `java@21`，`cpp` 和 `stdc++` 合并为 `libstdc++`。`provided` 表示运行环境由应用或底图提供，不接受版本号。启动程序名、ELF 共享库文件名和发行版软件包名不参与别名转换。

`command[0]` 和主服务 `ExecStart` 的首项必须相同，且为绝对路径或不含 `/` 的程序名。`WorkingDirectory` 不参与程序路径补全。使用 `--daemon-command` 生成服务时，Packager 先展开 `./worker`，再将绝对路径写入两处。已有服务原样收录，`python ./app.py` 中的 `./app.py` 是参数，可以保留。 程序路径以 `/` 或 `/.` 结尾时在规范化之前拒绝。

主服务通过路径直接启动包内程序时，Packager 按[文件权限规则](../README.zh-Hans.md#文件权限)为该安装条目补充执行位。已有服务和生成服务遵循同一规则。权限记录在安装包条目中，`.application` 不另存权限。

Linux 包内直接启动的入口须为有可执行入口地址的 ELF，或具有有效 `#!` 行的脚本。明确的文件路径不能指向安装根或目录，也不能以 `/` 或 `/.` 结尾。校验内置解释器位置时规范化绝对路径，原服务的参数数组保持原样。

对不含 `/` 的程序名，两端按 Linux `PATH` 的顺序查找包内程序，空路径项表示工作目录，相对路径项以工作目录为基准。Packager 使用主服务的 `Environment=PATH=…`，Containerizer 优先使用清单的 `environment!PATH`。缺省时使用工具定义的系统搜索路径。两端都保留原命令，不读取制作机的 `PATH`。 同名目录不会中止搜索。目录可由包条目显式声明，也可由条目的父路径确定。

两端使用[同一入口模型](../../.shared/ApplicationEntry.cs)记录选中的包内程序、入口文件、框架配置路径或 Python 模块。可识别的安装根内文件须随包交付，制包时按安装条目固定快照，涵盖自动发现的 DLL、显式命令和已有服务。省略运行时或使用 `provided` 时，安装根外的入口可由目标环境提供，前提是包内没有占用该路径或阻断其父目录。自定义命令的普通参数不推断为文件。

<a id="java-entry"></a>

### Java 启动命令

声明或选择内置 Java 时，主服务使用 [Java 启动器](https://docs.oracle.com/en/java/javase/21/docs/specs/man/java.html)的可执行 JAR 模式。命令形式为 `java [选项] -jar 文件.jar [应用参数]`。文件名以区分大小写的 `.jar` 结尾，可用绝对路径或相对于工作目录的路径。

- `-cp`、`-classpath` 和 `-p` 各取一个独立值。`--class-path`、`--module-path`、`--upgrade-module-path`、`--add-modules`、`--limit-modules`、`--add-exports`、`--add-opens`、`--add-reads`、`--patch-module` 和 `--enable-native-access` 可用独立值或 `=值`。独立值和 JAR 路径不能以 `-` 或 `@` 开头。
- `-Dprofile=prod`、`-Xmx256m`、`-XX:+UseG1GC`、`-javaagent:agent.jar`、`-ea`、`--enable-preview` 等选项各占一个参数。完整的识别规则见 [JavaEntry](../../.shared/JavaEntry.cs)。工具不展开 `@参数文件`，也不校验每项 JVM 配置在目标版本上是否可用。
- 主类、模块、源文件启动及帮助、版本查询和 `--dry-run` 均不符合此模式。入口前出现无法识别的选项或缺少必需的选项值时，校验失败。
- 在 `java -jar app.jar -jar data.jar` 中，入口是 `app.jar`。后续 `-jar data.jar` 作为应用参数保留在 `command` 数组中。

### .NET 宿主命令

主服务的程序文件名为 `dotnet` 时，`command` 只接受 `dotnet <程序集.dll> [应用参数…]` 或 `dotnet exec <程序集.dll> [应用参数…]`。两端读取主服务时都检查此语法，即使包未声明 `runtime` 或使用 `provided`。程序集路径可以是绝对路径或相对于工作目录的路径。扩展名 `.dll` 忽略大小写，保留路径原有大小写。路径不能以 `-` 或 `@` 开头，引用此类文件名可加 `./` 前缀。

入口前不接受宿主选项、其他子命令或 `--` 分隔符。程序集后的 `--info`、`--runtimeconfig` 或其他 DLL 文件名属于应用参数。内置 .NET 和 ASP.NET Core 仅从入口旁同名的 `.runtimeconfig.json` 读取框架要求。

直接执行 Linux apphost 时，[宿主绑定](../../.shared/DotnetEntry.AppHost.cs)中的程序集路径相对于宿主实际目录。主程序集须随包交付，即使未声明运行时或使用 `provided`。宿主改名不改变绑定。单文件宿主内嵌程序集，不要求外置 DLL。先采用 ELF 绑定，再识别解释器命令。当 ELF 没有可识别的绑定、程序名也未匹配解释器时，同名框架配置会触发同名 DLL 检查。已识别的 `#!` 脚本跳过这个推断。内置共享框架要求提供主 DLL 旁的配置文件。

两个工具在选择内置共享框架时均拒绝主程序集旁的 `.runtimeconfig.dev.json`，也拒绝在同一配置中混用 `framework` 或 `frameworks` 与 `includedFrameworks`。未选择内置共享框架时可携带开发配置。Containerizer 禁止 `file!` 覆盖这两种配置路径，包括原本不存在的开发配置。

`Type=` 从主服务读取，沿用最后一次赋值。Packager 保留服务原文。Containerizer 要求前台主进程，拒绝 `oneshot` 和 `forking`。服务类型、路径候选和框架探测结果均不增加 `.application` 字段。

两端校验内置框架时跳过配置开头的一个 UTF-8 BOM。单个 `framework` 或 `frameworks[]` 的 `rollForward` 优先于 `runtimeOptions.rollForward`，值忽略大小写。`Disable` 要求精确补丁，省略、`Minor` 和 `LatestPatch` 按相同主次版本的最低补丁校验。其他值、旧字段 `applyPatches` 和 `rollForwardOnNoCandidateFx`、重复属性均拒绝。

Packager 校验包内配置。Containerizer 对内置 .NET 和 ASP.NET Core 先合并主服务与清单的环境，同名清单项优先。非空 `DOTNET_ROLL_FORWARD` 覆盖所有框架项及全局策略，接受 `Disable`、`Minor`、`LatestPatch`。空值沿用配置。配置文件自身仍须符合上面的约束。安装、缓存校验和锁定回放均使用生效策略。`provided` 由实际宿主解释该变量。

## 合并与失败条件

1. 清单继续显式指定托管运行时。包声明不能代填清单。无外部语言运行时的原生程序可省略 `runtime`。显式 `provided` 表示应用或底图提供运行时，与内置供应方式互斥。
2. 统一别名后核对类别，按交集选择版本。例如包要求 `java@21`，清单选择 `java` 时限于 21 系列，选择 `java@17` 时失败。制品版本的一段和两段按完整数字段匹配前缀，三段和四段精确匹配，`+` 后的构建号不参与声明匹配。`java@21.0.13` 与 `java@21.0.13.1` 无交集，交换两者的声明位置不影响结果。双方均未限制版本才使用对应配置的默认版本线。.NET 和 ASP.NET Core 保留入口 `runtimeconfig.json` 的全部框架下限。
3. 包与清单的显式运行库取并集。同名未限定 ABI 的声明可由具体 ABI 收紧。互斥约束、未知名称或目标发行版无法提供的 ABI 在规划时失败。ELF 推断和运行时自身的库需求仍独立校验。静态程序可同时省略两项。
4. 完成清单保留现有实际版本和摘要锁。回放重新读取包并核对其约束，不能用锁定信息掩盖冲突。

## 交接验收

两个制作工具链接 [ApplicationDocument](../../.shared/ApplicationDocument.cs)、[运行要求校验](../../.shared/ApplicationDocument.Requirements.cs)、命令与路径解析器和 [ELF 读取器](../../.shared/ElfFile.cs)，独立构建和发布。[跨工具回归](../../containerizer/test/verify-packages.sh) 生成真实安装包并重新规划草稿。[制包测试](../test/PackageCommandTest.Application.cs)、[读取测试](../../containerizer/test/PlanningTest.Application.cs) 和[回放测试](../../containerizer/test/ContainerBundleBuilderTest.Runtime.cs) 覆盖非法输入、内容篡改与安装包替换。
