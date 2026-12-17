# Zongsoft 容器化工具

![License](https://img.shields.io/github/license/Zongsoft/tools)
![NuGet Version](https://img.shields.io/nuget/v/Zongsoft.Tools.Containerizer)
![NuGet Downloads](https://img.shields.io/nuget/dt/Zongsoft.Tools.Containerizer)
![GitHub Stars](https://img.shields.io/github/stars/Zongsoft/tools?style=social)

[English](README.md) | [简体中文](README.zh-Hans.md)

终端用颜色区分警告、错误和成功提示；重定向输出为纯文本，并保留原输出通道。

运行 `dotnet-containerize --help` 或 `-h` 查看命令；各命令也支持单独帮助。制作流程结束时显示总耗时，失败时也保留已用时间，退出码表示执行结果。

`dotnet-containerize` 把应用和基础服务打包成**面向单台 Linux 主机**的容器包：一个 `.tar.gz` 归档，内含 Compose 配置、所需镜像以及自带的原生执行器。现场安装、升级、停止、恢复和卸载整栈各只需一条命令，目标主机既不需要 .NET SDK，也不需要本工具。

制作端可运行于 Windows 或 Linux，使用 Docker 或 Podman。容器包面向 x64 或 ARM64 的 Linux 主机。现场已有 Docker 和 Compose 时，可以跨发行版交付。

> 🚨 注意：`dotnet-containerize` 本身只写本地文件。在主机上执行 `install.sh` 会安装容器引擎、导入镜像、启动容器、执行升迁，并可能修改数据库。正式主机操作前请先用 `run` 预演，并阅读容器包内的说明文件。

## 目录

- [功能特性](#功能特性)
- [基础概念](#基础概念)
- [使用条件](#使用条件)
- [安装](#安装)
- [快速开始](#快速开始)
- [命令参考](#命令参考)
- [配置清单](#配置清单)
- [内置服务](#内置服务)
- [本机预演](#本机预演)
- [现场操作](#现场操作)
- [镜像源与缓存](#镜像源与缓存)
- [参考示例](#参考示例)
- [相关文档](#相关文档)

## 功能特性

- **单机单包**：应用、基础服务、入口、升迁、bootstrap 包和镜像统一装进 `name[-tag]@version-architecture.tar.gz`。
- **先审阅再制作**：`plan` 只生成可编辑的 `.container` 清单，不连接引擎；`make` 把审阅过的清单制作成容器包。
- **内置服务**支持 Redis、MySQL、MariaDB、PostgreSQL、MongoDB、Kafka、Nacos、RustFS、nginx 等，可用单行 `settings` 配置，也可用自定义模板扩展。
- **应用来源**可选 Packager 安装包或已有容器镜像。同一个容器包可以混合交付两种应用，并统一管理升级和恢复。
- **自动 Web 入口**：带 Packager `.web/nginx` 交接资产的应用自动获得受管 nginx 入口，站点、端口与证书由工具渲染，多个应用可共用同一个入口。
- **有序升迁**：Migrator 归档按版本升序在安装和预演时执行，按版本保存状态，失败只能显式重试，不会自动重跑。
- **离线或在线获取**：镜像和系统依赖既可随包携带，也可在现场按制作时记录的摘要获取。
- **制作端即可预演**：`run` 在一次性 Linux 容器内安装真实容器包，并打印实际响应成功的访问地址。
- **现场无须 SDK**：容器包内的 Native AOT 执行器完成全部现场操作，包括维护、恢复和清理。
- **镜像源**：可选的 `.mirrors` 文件重定向镜像下载，但不改变已固定的摘要与平台。
- **中英双语**：控制台输出、容器包内说明和本文档均提供英文与简体中文。

## 基础概念

| 名称 | 含义 |
| --- | --- |
| **容器包** | 在单台 Linux 主机上安装一整套应用所需的全部内容：`.tar.gz` 归档、配套 `.container` 清单以及归档内的资产。 |
| **应用包** | [Packager](../packager/README.zh-Hans.md) 生成的 Linux 安装包，提供程序、配置及启动信息。 |
| **基础服务** | Redis、MySQL 等镜像服务，由内置或自定义模板描述。 |
| **入口服务** | 接收 Web 请求的代理；带 nginx 交接资产的应用会自动补齐 nginx。 |
| **`name`** | 目标主机上的安装身份。同名容器包属于同一部署。 |
| **`tag`** | 可选的容器包标签，用于区分构建，但不改变安装身份。 |
| **`version`** | 容器包的发行版本，独立于各应用和镜像版本。 |
| **`.settings`** | 输出目录中的服务默认配置，供按组件列表制作或规划时使用。 |
| **`.container`** | 可编辑的制作清单。`plan` 生成草稿，完整制作后记录实际使用的配置和镜像身份。 |
| **执行器** | 容器包内的原生 `containerizer` 程序，负责全部现场操作。 |

制作流程如下：

1. 准备已有应用镜像，或用 [Packager](../packager/README.zh-Hans.md) 打包应用。需要升迁时用 [Migrator](../migrator/README.zh-Hans.md) 制作升迁包。
2. 编写 `.container` 清单，或用组件列表生成草稿。已有镜像直接写入清单。
3. **审阅**共享的 `.settings` 默认值，并按本版发行需要编辑清单。
4. **制作（make）** 容器包：解析并构建镜像、收集资产、写出校验和并发布归档。
5. 用 `run` 在**本机预演**该归档。
6. 把归档**送到**匹配的主机，解压后执行 `./install.sh`。

| 工具负责 | 工具不负责 |
| --- | --- |
| 打包应用、固定镜像身份、记录容器包校验和 | 制作应用安装包或升迁归档（分别由 Packager、Migrator 负责） |
| 生成 Compose 配置、bootstrap 依赖及生命周期命令 | 编译、部署或配置应用的业务代码 |
| 依据 Packager 交接资产渲染 nginx 站点并发布端口 | 申请证书、修改 DNS，或改写应用的登录回调与重定向地址 |
| 按顺序执行升迁并保存各版本状态 | 解析 SQL，或判断失败的升迁是否可以重试 |
| 在单台主机上安装、升级、停止、启动、恢复和卸载 | 协调多台主机（由操作者编排各机顺序） |

## 使用条件

- **制作端**：以 .NET 全局工具方式安装本工具，并具备.NET 10 或 .NET 11 运行时。命令为 `dotnet containerize` 或 `dotnet-containerize`。
- `plan` 只需要本地输入。`make`、直接制作和预演需要可用的 Docker 或 Podman 引擎及 Compose 提供程序；首次准备镜像、运行时和系统依赖通常需要联网。
- **目标主机**：在架构匹配的 Linux 主机上以 root 操作。显式指定发行版时，目标系统必须满足相应条件。bootstrap 可以复用已有 Docker 和 Compose 插件，也可携带或下载引擎依赖。
- 制作前可查阅[内置发行版](#内置发行版)的版本、别名和引擎依赖准备方式。

这些是实现接受的目标配置，实际运行验证范围更窄，见[平台与验证边界](docs/implementation.zh-Hans.md#平台与验证边界)。模板声明或 ARM64 编译成功都不等同于目标环境验收。

镜像构建需要网络代理时，在制作进程中设置 `HTTP_PROXY`、`HTTPS_PROXY` 和 `NO_PROXY`（也接受小写名称）。代理必须能从构建容器访问；使用远程引擎时，`localhost` 指向远程环境。这些值用于构建请求，不写入容器包清单或应用环境。

## 安装

以 .NET 全局工具方式安装、更新、查看和卸载：

```console
# 安装
dotnet tool install -g Zongsoft.Tools.Containerizer

# 更新
dotnet tool update -g Zongsoft.Tools.Containerizer

# 查看
dotnet tool list -g
dotnet-containerize --help

# 卸载
dotnet tool uninstall -g Zongsoft.Tools.Containerizer
```

### 从源码安装

从源码构建出的 `.nupkg` 可以在不发布到 [nuget.org](https://nuget.org) 的情况下安装测试。工具包内嵌两个 Native AOT 执行器载荷，完整的本地构建会先准备它们；命令和专属 AOT 环境见[开发指南](SKILL.md#构建与验证)。在源码目录中制包并安装到独立工具目录：

```powershell
dotnet cake --target build --compilation Release

$toolVersion = dotnet msbuild src/Zongsoft.Tools.Containerizer.csproj -getProperty:Version -p:Configuration=Release -nologo
dotnet tool install Zongsoft.Tools.Containerizer --tool-path ./.cache/tool --version $toolVersion --source ./src/bin/Release --no-http-cache
./.cache/tool/dotnet-containerize --help
```

`--source` 把安装限制在本地目录，避免选中同名的 NuGet.org 包；`--no-http-cache` 禁用下载缓存。若要替换当前用户的全局工具，把 `--tool-path` 换成 `-g` 即可。

> 🚨 注意：本地测试不要执行 Cake 的 `pack` 任务，它会推送包到 NuGet.org。

## 快速开始

以下流程使用真实的 [Zongsoft hosting](https://github.com/Zongsoft/hosting) 仓库：它在单台 Debian 13 主机上交付 `zongsoft.daemon`、`zongsoft.web` 两个宿主，以及 Redis、MySQL、RustFS 和 nginx。其他项目的步骤完全相同，hosting 只是提供了现成的输入。

> 💡 提示：hosting 仓库用 [containerize.cmd](https://github.com/Zongsoft/hosting/blob/main/containerize.cmd) 包装了下述全部命令，把源目录固定为 hosting 根目录、输出固定为 `.containerized`。这里展示的直接命令正是该脚本最终调用的命令，在任何项目中都可用。

### 步骤 1：准备应用包和升迁包

按 [hosting README](https://github.com/Zongsoft/hosting/blob/main/README.zh-Hans.md#安装包与升迁包) 编译、部署并打包宿主。在 hosting 根目录运行 [deploy.cmd](https://github.com/Zongsoft/hosting/blob/main/deploy.cmd)，构建并部署所选宿主；再单独运行 [pack.cmd](https://github.com/Zongsoft/hosting/blob/main/pack.cmd)，选择 `deb` 打包已有输出。结果为：

```text
daemon/.packages/zongsoft.daemon@1.0.0-x64.deb
web/default/.packages/zongsoft.web@1.0.0-x64.deb
```

再在 hosting 根目录用 [migrate.cmd](https://github.com/Zongsoft/hosting/blob/main/migrate.cmd) 制作升迁包：

```text
.migration/zongsoft(migrate)@1.0.0_linux-x64.tar.gz
.migration/zongsoft(migrate)@1.0.0_linux-x64.sh
```

容器化工具不编译宿主、也不制作升迁，只消费这些产物。

容器化交付由 Containerizer 在升迁所需的基础服务就绪后执行升迁，因此应用打包时不要通过 Packager 的 `--migration` 嵌入同一升迁；hosting 的 `pack.cmd` 中将 Migration 留空，在 `containerize.cmd` 中选择 `.migration`。直接安装应用包时，才由 Packager 集成并执行升迁。

### 步骤 2：声明共享的服务默认值

服务默认值位于 `output/.settings`，由该项目所有容器包共享。hosting 把它的版本化默认值放在 [.containerized/.settings](https://github.com/Zongsoft/hosting/blob/main/.containerized/.settings)，本容器包用到的段落如下：

```ini
[mysql]
tag=8.4.11
settings=storage=persistent;root-password=${mysql:root_password}

[redis]
tag=8.10.2
settings=storage=persistent;persistence=both;password=${redis:password}

[rustfs]
tag=1.0.1
settings=storage=persistent;access-key=${rustfs:access_key};secret-key=${rustfs:secret_key}

[nginx]
tag=1.30.5
```

其中的 `${___}` 引用通过共享变量流程读取 hosting 根目录的 [.env](https://github.com/Zongsoft/hosting/blob/main/.env)，因此 `.settings` 中不会写入任何凭据。完整规则见[服务默认值与变量](#服务默认值与变量)。

### 步骤 3：规划清单

在 hosting 根目录执行。与服务同名的裸名称表示选中该内置服务，文件或目录则按应用包输入处理：

```cmd
dotnet-containerize plan ^
	daemon web/default ^
	redis mysql rustfs nginx ^
	--name:zongsoft ^
	--version:1.0 ^
	--distribution:debian@13 ^
	--architecture:x64 ^
	--migration:.migration ^
	--output:.containerized
```

| 参数或选项 | 作用 |
| --- | --- |
| `daemon`、`web/default` | 宿主目录；每个目录按名称前缀、架构和指定的 upstream 筛选安装包。 |
| `redis mysql rustfs nginx` | 内置基础服务与入口服务。此处 `nginx` 可省略：带完整 `.web/nginx` 交接资产的应用会自动补齐；显式声明则可以固定其镜像 tag 与端口映射。 |
| `--name:zongsoft` | 安装身份，同时作为安装包搜索前缀和升迁归档名称。 |
| `--version:1.0` | 本次交付的发行版本。省略时使用日期版本，hosting 自己的容器包因此形如 `zongsoft@26.10.6-x64.tar.gz`。 |
| `--distribution:debian@13` | 目标发行版；只写 `debian` 等价于 `debian@13`。 |
| `--migration:.migration` | 在该目录中查找 `zongsoft(migrate)@<版本>_linux-<架构>` 归档及其启动脚本。 |
| `--output:.containerized` | 清单以及随后容器包归档的输出目录。 |

### 步骤 4：审阅清单

`plan` 生成 `.containerized/zongsoft@<版本>-x64.container` 后即结束：不连接引擎，也不下载镜像。本容器包的草稿如下：

```ini
name=zongsoft
version=1.0
distribution=debian@13
architecture=x64
source=..
output=.containerized
bootstrap=offline
imaging=offline
migration#1=.migration/zongsoft(migrate)@1.0.0_linux-x64.tar.gz

[redis]
tag=8.10.2
repository=docker.io/library/redis
settings=storage=persistent;persistence=both;password=${redis:password}

[mysql]
tag=8.4.11
repository=docker.io/library/mysql
settings=storage=persistent;root-password=${mysql:root_password}

[rustfs]
tag=1.0.1
repository=docker.io/rustfs/rustfs
settings=storage=persistent;access-key=${rustfs:access_key};secret-key=${rustfs:secret_key}

[zongsoft.daemon]
package=daemon/.packages/zongsoft.daemon@1.0.0-x64.deb

[zongsoft.web]
package=web/default/.packages/zongsoft.web@1.0.0-x64.deb

[nginx]
tag=1.30.5
settings=port=80:18080,443:none
```

清单中的 `source` 与 `output` 按相对彼此的形式保存。缺少必填服务参数时会在保存草稿的同时给出警告；交付内容在这里编辑，而不是重新生成。详见[清单字段](#清单字段)和 [Web 交接与端口发布](#web-交接与端口发布)。

### 步骤 5：制作容器包

```cmd
dotnet-containerize make .containerized/zongsoft@1.0-x64.container
```

`make` 会解析并固定已有镜像、为安装包构建应用镜像、收集 bootstrap 包、升迁和配置、核对校验和，然后发布：

```text
.containerized/zongsoft@1.0-x64.container
.containerized/zongsoft@1.0-x64.tar.gz
```

归档内的完成清单与外部文件完全一致，因此交付的内容就是审阅过的内容。已有容器包不会被覆盖；用 `make FILE.container --version:1.1` 制作下一版。需要按更新后的系统底图或运行时补丁重建应用公共运行环境时，使用 `--refresh`。

### 步骤 6：本机预演

```cmd
dotnet-containerize run .containerized/zongsoft@1.0-x64.tar.gz
```

`run` 校验归档后，在一次性 Linux 容器内执行其原有 `install.sh`，并打印实际响应成功的访问地址。保持窗口打开，按 **Ctrl+C** 删除该环境及其测试数据。检查范围和退出码含义见[本机预演](#本机预演)。

### 步骤 7：安装到目标主机

把归档复制到匹配的 Linux 主机，解压到独立目录，并在 root 会话中执行启动脚本：

```sh
mkdir zongsoft-bundle
tar -xzf zongsoft@1.0-x64.tar.gz -C zongsoft-bundle
cd zongsoft-bundle
./install.sh
containerizer status --name zongsoft
```

此后状态查询和生命周期命令都不依赖最初的解压目录。详见[现场操作](#现场操作)。

## 命令参考

### 语法

```text
dotnet containerize <components...> [options]
dotnet containerize plan <components... | file.container> [options]
dotnet containerize make <file.container> [options]
dotnet containerize      <file.container> [options]     # make 的简写
dotnet containerize run  <archive.tar.gz> [--engine:auto|docker|podman]
```

`dotnet-containerize` 是以上所有形式的等价入口。选项写作 `--选项:值`；制作端命令成功返回 `0`，输入非法返回 `2`，被取消返回 `130`。其他退出码用于指出失败阶段，见[退出码](docs/implementation.zh-Hans.md#平台与验证边界)。

### 组件

位置参数按书写顺序解析：

| 组件 | 解释 |
| --- | --- |
| `服务[@tag]` | 内置服务名（见[内置服务](#内置服务)），可选用 `@tag` 固定镜像 tag。含 `/` 或 `\` 的值一律不作为服务名。 |
| 安装包文件 | 应用安装包：`.deb`、`.rpm`，或 `.tar.gz` 及其配套 `.sh`。 |
| 目录 | 在该目录及其 `.packages/` 子目录中查找与名称前缀和架构匹配的安装包。各层先选与 upstream 匹配的原生包，省略时同时考虑 DEB 和 RPM，再查找 tar。多个候选需要明确选择。 |
| `FILE.container` | 必须是唯一参数；表示规划或制作该清单，而不是按组件列表制作。 |

### 选项

以下选项属于组件列表入口；输入为 `.container` 时只允许覆盖 `version`、`source`、`output`、`engine` 和 `refresh`，其余内容直接编辑清单。

| 选项 | 默认值 | 含义 |
| --- | --- | --- |
| `--name:<name>` | **必填** | 安装身份。以 ASCII 字母或数字开头，后续可含 ASCII 字母、数字、点、下划线、连字符，且不含连续两点。 |
| `--upstream:<发行版[@版本]>` | 按包格式 | 应用镜像的构建环境。DEB 和 TAR 默认 `debian@13`，RPM 默认 `rocky@9`。 |
| `--distribution:<发行版[@版本]>` | 按需 | 目标主机发行版。仅 `bootstrap=existing` 可省略。可选[内置发行版](#内置发行版)或[项目自定义发行版](#自定义发行版)。 |
| `--version:<version>` | 日期版本 | 非零的 2–4 段数字发行版本。省略时采用日期版本，并在输出名称冲突时递增第四段。 |
| `--tag:<tag>` | 空 | 可选容器包标签，命名规则同 `name`；与服务镜像 tag 相互独立。 |
| `--architecture:<x64\|arm64>` | `x64` | 目标架构。 |
| `--source:<目录>` | 调用目录 | 工作源目录。 |
| `--output:<目录>` | 最终 source | 接收清单和容器包归档的目录。 |
| `--engine:<auto\|docker\|podman>` | `auto` | 制作端与 `run` 使用的容器引擎。 |
| `--imaging:<offline\|online>` | `offline` | 基础服务镜像随包携带，或现场按固定摘要获取。应用镜像始终随包携带。 |
| `--bootstrap:<offline\|online\|existing>` | 未指定 `distribution` 时为 `existing`，指定时为 `offline` | `offline` 随包携带引擎依赖，`online` 在现场按制作记录下载并校验，`existing` 只使用目标主机已有的 Docker 和 Compose 插件。 |
| `--migration:<目录>` | 无 | 在该目录查找 Migrator 归档及配套启动脚本；省略则不添加升迁。 |
| `--refresh[:布尔值]` | `false` | 重建本次需要的应用公共运行环境，并重新解析其系统底图。 |
| `--title:<文本>`、`--description:<文本>` | 空 | 清单中的描述信息。 |

单独指定 `--refresh` 即开启刷新。开关按命令行、源目录 `.env`、系统环境、默认值的顺序取值，支持 `--refresh:${rebuild}` 等模板写法。有效值包括 `true/false`、`1/0`、`yes/no`、`on/off`、`enable/disable` 和 `enabled/disabled`。空字符串或无效值会在写入计划或制作产物前报错。

输入为 `.container` 时，`plan` 不执行刷新，且 `--refresh` 也不会改变基础服务镜像 tag、bootstrap 包或预演缓存。

### 路径与输出命名

`--source` 自身相对于调用目录解析；受其管理的本地输入和输出（包括 `./` 与 `../`）均相对于**最终 source**，绝对路径保持原义。清单内的 `source` 相对于声明它的文件，模板配套文件相对于模板目录。`run` 没有 source 选项，其归档相对于调用目录。

容器包命名为 `name[-tag]@version-architecture.container` 与 `name[-tag]@version-architecture.tar.gz`。已有归档不会被覆盖；制作失败保留审阅过的草稿，制作成功则原位更新自己的草稿。完整路径契约见[路径、变量与输出](docs/implementation.zh-Hans.md#profile变量与路径)。

### 示例

先规划再制作一个只含基础服务的容器包，然后预演：

```console
dotnet-containerize plan redis --name:example --distribution:debian --version:1.0 --output:.containerized
dotnet-containerize make .containerized/example@1.0-x64.container
dotnet-containerize run .containerized/example@1.0-x64.tar.gz
```

跳过规划一步直接制作，并就地固定镜像 tag（输出默认为 source 目录）：

```console
dotnet-containerize redis@8.10.2 --name:example --distribution:debian --version:1.0
```

交付一个带证书、且仅在本机开放的 Web 应用：

```ini
[example-web]
package=./packages/example-web.deb
probe-host!tenant=demo.example.com

[nginx]
settings=port=80:18080,443:none
file!/etc/ssl/example/fullchain.pem=./certs/fullchain.pem
file!/etc/ssl/example/key.pem=./certs/key.pem
```

### 内置发行版

`distribution` 和 `upstream` 共用下表的标识。省略 `@版本` 时采用**粗体**所示的默认版本。例如 `--distribution:ol` 选择 `oracle@9`，`--upstream:ubuntu@24.04` 选择 Ubuntu 24.04 构建底图。

| 发行版 | 标识 | 版本 | 别名 | 引擎依赖 |
| --- | --- | --- | --- | --- |
| Debian | `debian` | **13**、12 | — | 自动收集 |
| Ubuntu | `ubuntu` | **22.04**、24.04、26.04 | — | 自动收集 |
| Rocky Linux | `rocky` | **9**、10 | — | 自动收集 |
| AlmaLinux | `almalinux` | **9**、10 | — | 自动收集 |
| CentOS Stream | `centos` | **9**、10 | `centos-stream` | 自动收集 |
| Red Hat Enterprise Linux | `rhel` | **9**、10 | `redhat` | 预先导入 |
| Oracle Linux | `oracle` | **9**、10 | `ol`、`oraclelinux` | 预先导入 |
| Alibaba Cloud Linux | `alinux` | **4**（4.0.x RPM）、3（3.2104） | — | 预先导入 |
| Amazon Linux | `amazon` | **2023** | `amzn`、`amazonlinux` | 预先导入 |
| TencentOS Server | `tencentos` | **4** | — | 预先导入 |
| openEuler | `openeuler` | **24.03**、22.03 | — | 预先导入 |
| Anolis OS | `anolis` | **23**、8 | `anolisos` | 预先导入 |
| Fedora | `fedora` | **45**、44 | — | 预先导入 |

- `bootstrap=existing` 跳过引擎依赖准备，以上发行版均可选用。仅指定 `upstream` 不会要求提供引擎安装包。
- `offline` 和 `online` 均使用目标发行版和架构对应的依赖集合。标为“预先导入”的发行版须按[导入示例](#alibaba-cloud-linux-4)准备集合。目录和导入参数使用规范标识，例如 `amazon@2023_x64`。已有 Docker 和 Compose 时，可直接运行 `dotnet-containerize redis --name:example --distribution:amzn --bootstrap:existing`。
- Linux x64 和 ARM64 各提供一个静态执行器，同一架构的 glibc 和 musl 主机使用相同文件。执行器无需系统提供 libc、OpenSSL 或 ICU。HTTPS 下载仍需可信的 CA 证书，应用和升迁包也有各自的运行依赖。Alpine 目前仅验证了执行器，尚未提供发行版配置、APK 安装或 OpenRC 集成。详见[平台与验证边界](docs/implementation.zh-Hans.md#平台与验证边界)。

### 跨发行版交付

目标主机已有 Docker 和 Compose 插件时，可以同时省略 `distribution` 和 `bootstrap`。例如，`dotnet-containerize redis --name:example` 默认使用 `existing`，不限定主机发行版，也不收集引擎安装包。

指定 `distribution` 后，`bootstrap` 默认使用 `offline`。例如，`dotnet-containerize redis --name:example --distribution:debian` 会为 Debian 准备离线引擎依赖。若只想限定发行版并复用已有引擎，请同时指定 `--bootstrap:existing`。显式选择 `offline` 或 `online` 时必须提供 `distribution`。

下面的清单同时交付两种安装包和一个现成镜像。应用安装包只在制作时装入各自的镜像，现场主机无须使用同一种包管理器。请根据实际镜像替换名称和健康命令。

```ini
name=example
version=1.0
architecture=x64
upstream=debian@13

[orders]
package=./packages/orders.deb

[payment]
package=./packages/payment.rpm
upstream=rocky@9

[worker]
image=registry.example.com/team/worker:stable
health=["CMD","/app/probe"]
```

构建环境依次取应用节的 `upstream`、根级 `upstream`、包格式默认值。DEB 需要 APT，RPM 需要 DNF，TAR 使用配套脚本。指定的构建环境必须提供应用所需的依赖。要限定现场主机，例如只交付给 Alibaba Cloud Linux 4.0.x，可在根节同时加上 `distribution=alinux@4` 和 `bootstrap=existing`，继续复用已有引擎，无需更改两个应用的底图。

### 自定义发行版

每个发行版只需一个文件。将下例保存到工作源目录的 `.containerizer/distributions/lab.profile`，按实际系统替换镜像和匹配字段。文件名 `lab` 是发行版标识，`aliases` 可声明逗号分隔的别名。名称与别名不能和[内置配置](templates/distributions)或其他项目配置重名。

```ini
name=Lab Linux
versions=42,41
aliases=lablinux
format=rpm
manager=dnf
image=registry.example.com/lab/linux:${version}
runtime=system

[release]
ID=lablinux
VERSION_ID=${version}.*
VARIANT_ID=server

[bootstrap]
collection=import
engine=moby,docker-ce
compose=docker-compose-plugin

[versions 41]
image=registry.example.com/legacy/linux:${version}

[versions 41 bootstrap]
engine=docker-ce
```

`versions` 列出可选版本，第一项是默认值。`distribution=lab` 和 `distribution=lablinux@42` 都选择 `lab@42`。在同一清单里设置 `upstream=lab@41`，应用就会使用 `registry.example.com/legacy/linux:41`。未列出的版本会在制作前报错。

`${version}` 只表示当前选择的发行版版本。节名使用空格分隔层级。各版本共用根字段、`[release]` 和 `[bootstrap]`，有差异时可用 `[versions 41]`、`[versions 41 release]` 或 `[versions 41 bootstrap]` 逐项覆盖。上例的 41 版沿用公共的 Compose 包名，只接受 `docker-ce` 作为引擎包。

`[release]` 各字段须同时符合主机的 `os-release`。选择 `lab@42` 时接受 42 和 42.x，且要求 server 版。`collection=import` 表示需要提供引擎时预先导入匹配的依赖集合。引擎包名和插件包名有别于导入脚本默认值时，用 `-Engine`、`-Compose` 指定。完整规则见[发行版配置](docs/implementation.zh-Hans.md#发行版配置)。

### Alibaba Cloud Linux 4

已有 Docker 和 Compose 的 Alibaba Cloud Linux 3.2104 或 Anolis OS 8 主机也可使用下例。将 `distribution` 分别改为 `alinux@3` 或 `anolis@8`，保留 `bootstrap=existing`。如需提供引擎安装包，应按对应的发行版、版本和架构单独导入。

`alinux@4` 适用于 [Alibaba Cloud Linux 4.0.x RPM 版](https://help.aliyun.com/zh/alinux/getting-started/differences-between-alinux-4-and-3)。4.2404.x DEB 版不在此范围内。目标主机已能运行 `docker version` 和 `docker compose version` 时，可按下例编写 `example.container`，替换镜像名和容器内的健康检查命令，然后运行 `dotnet-containerize make example.container`。

```ini
name=example
version=1.0
distribution=alinux@4
architecture=x64
bootstrap=existing

[worker]
image=registry.example.com/team/worker:stable
health=["CMD","/app/probe"]
```

`bootstrap=existing` 适用于所有目标发行版。制作端跳过引擎依赖收集，现场检查 Docker 服务、Compose 插件和 `compose up` 命令是否可用。检查失败时停止，不安装软件包或启动 Docker 服务。制作端仍需 Docker 或 Podman 处理应用镜像。现场删除受管目录时需要支持 JSON 输出的 `findmnt`。交付包包含升迁任务时，主机还需提供 `sh`、`tar`、`gzip`、`mktemp`、`dirname`、`wc` 和 `cat`。

需要为目标主机提供引擎时，选择 `bootstrap=offline`（指定发行版时的默认值）或 `online`。两者都须先导入匹配的 RPM 集合，缺少集合时制作失败。工具不会自动套用 RHEL 9 软件源。若底图的软件源不提供应用所需的 .NET 运行时，可直接使用自带运行时的应用镜像。

导入前准备同架构的 RPM 及其依赖、`metadata.tsv`、`requirements.txt` 和 `repodata/`，详见[集合格式](docs/implementation.zh-Hans.md#bootstrap-与交付协议)。在工具源码的 `containerizer` 目录运行下例。将 `$resolver` 设为收集时使用的本地镜像引用，`$collection` 和 `$source` 分别设为集合目录和清单工作源目录的绝对路径。ARM64 使用 `alinux@4_arm64`。目标导入目录必须尚不存在。

```powershell
$profileName = 'alinux@4_x64'
$reference = podman image inspect $resolver --format '{{index .RepoDigests 0}}'
& ./build/Import-Bootstrap.ps1 -Collection $collection -Profile $profileName `
	-BaseImageReference $reference -Destination "$source/.containerizer/bootstrap/$profileName"
```

## 配置清单

### 服务默认值与变量

工具明确启用 Core 的变量回退：具名变量按当前命名空间、各级父命名空间、全局的顺序查询；每一级先按来源优先级查询全部来源，最后才允许命令选项已声明的默认值。无命名空间的引用仍写作 `${name}`，命中空值也停止回退。

系统环境由 Core `Variables.Environments()` 实时读取，只提供默认命名空间，不改写名称或原始值；Windows 忽略名称大小写，Unix/Linux 区分大小写。配置及命令选项名称忽略大小写。

`output/.settings` 保存共享默认值，按组件名称分段，每段接受 `tag`、`repository`、`template` 和 `settings`：

```ini
[redis]
settings=port=16379;storage=persistent;persistence=both;password=${redis:password}

[mysql]
tag=latest
settings=root-password=${mysql:root_password};database=example

[prometheus]
template=.containerized/templates/prometheus.template
```

组件列表或清单决定选用哪些服务。`.settings` 按参数补充默认值，显式组件配置优先。

按组件列表制作时，镜像标签依次取自 `服务名@标签`、`.settings` 中该服务的 `tag`、[服务模板](docs/templates.zh-Hans.md#根字段)根字段 `tag`。使用 `.container` 时，优先取服务节的 `tag`，其次取模板的 `tag`。都未指定时使用字面值 `latest`。上例中 Redis 沿用模板默认标签，MySQL 明确选择 `latest`。已有 `.settings` 中的 `tag=latest` 也会覆盖模板标签，删除该行才能重新采用模板默认值。工具不会联网搜索最新稳定版。命令行 `--tag` 只影响交付名称。

内置服务名取自工具随附的 [templates](templates) 目录下的 `.template` 文件名，省略扩展名，忽略大小写。例如 `redis.template` 对应 `redis`。名称不同的服务可用 `template=redis` 选用它。

项目自定义模板通过 `template=路径` 显式选择。相对路径（含 `./` 和 `../`）以最终 `source` 为基准，绝对路径保持原义。路径中的 `${...}` 引用在选择模板时求值，`plan` 也会求值。未配置时使用服务名对应的模板；空值、已选模板缺失或无效均报错。模板配套配置文件仍相对于模板目录解析。

模板参数可以[引用同一节点的服务](docs/templates.zh-Hans.md#服务引用)。例如参数 `cache` 声明了 `reference=redis` 和 `port=default`，清单中名为 `store` 的服务使用 Redis 模板。填写 `settings=cache=store` 后，工具自动建立对 `store` 的启动依赖，并向环境变量或命令参数传递 `store:6379`。即使 `store` 设置了 `port=none`，内部地址也不变。省略模板参数的 `port` 时只传递 `store`。

如果客户端需要连接 URL，在同一个引用参数中添加 [`format=redis://${address}/1`](docs/templates.zh-Hans.md#格式化服务引用)，就会传入 `redis://store:6379/1`。清单中仍填 `cache=store`。

只有按组件列表规划或制作时才读取 `.settings`。生成的 `.container` 记录选定的模板和镜像标签。回放时，即使模板默认标签改变，清单中记录的标签也优先。要改变已有选择，请编辑清单或重新生成计划。两种应用来源均不使用基础服务的模板默认值；托管 Web 入口必须保留内置 `nginx` 模板。

`plan`、失败的制作和清单回放都不会改写 `.settings`。**只有按组件列表完整制作成功**，才补充缺失的服务 tag；已有的 tag、repository、template 和 settings 不会被改写。

变量来自环境、source 直属 `.env` 及其显式导入，以及命令选项。只自动读取 source 直属 `.env`，不搜索父目录或子目录。如需父目录配置，显式使用 `#@import ../.env`；导入路径相对于声明文件，后续同名声明覆盖此前声明。引用形式为 `${name}`，`\${name}` 保留字面引用。与参数同名的变量不会被自动绑定：内置绑定只有 MySQL 的 `mysql:root_password` 及 RustFS 的 `rustfs:access_key`、`rustfs:secret_key`；其他取值必须显式提供，如 hosting 示例所示。

服务参数使用单行 Core `Settings` 语法，引号内使用反斜杠转义，不以重复引号转义；例如 `password='=abc=='` 保留值开头的等号。参数示例：

```ini
settings=port=16379;password='a;b="c"'
```

参数先拆分、再对每个值求值，因此密码变量中的分号不会产生新参数。单项 `password` 或 `password=` 均表示显式空值并阻止回退；`false` 与 `0` 都是有效取值；整条 `settings=` 为空表示没有显式参数，继续采用模板默认值或变量绑定。

> 🚨 注意：完成清单记录的是展开后的取值，其中可能包含凭据。请把它当作含密配置管理其访问权限和版本控制。

### 清单字段

```ini
name=example
version=1.0
distribution=debian@13
architecture=x64
source=.
output=.containerized
bootstrap=offline
imaging=offline
migration#1=.migration/example(migrate)@1.0.0_linux-x64.tar.gz

[redis]
tag=latest
settings=port=16379;storage=persistent;persistence=both
```

根字段为 `name`、`tag`、`version`、`engine`、`distribution`、`upstream`、`architecture`、`bootstrap`、`imaging`、`source`、`output`、`title`、`description`，另有工具维护的 `stage=plan|complete` 和按序声明的 `migration#1`、`migration#2` 等归档路径。手写清单可以省略 `stage`。

| 组件字段 | 使用场景 |
| --- | --- |
| `package` | Packager 安装包路径，与 `image` 互斥。 |
| `image` | [已有应用镜像](#使用已有应用镜像)，可直接填写镜像名称和标签。 |
| `publish!<binding-id-or-alias>` | 应用直接发布策略：auto、none，或分号分隔的 transport://IP:port。草稿保留变量，缺少值时规划给出警告，make 前必须补齐。 |
| `health` | 以 `CMD` 或 `CMD-SHELL` 开头的 JSON 命令数组。省略时，`package` 检查进程存活，`image` 沿用镜像的 `HEALTHCHECK`。 |
| `tag`、`repository`、`imaging` | 基础服务镜像选择，以及可选的局部交付方式覆盖。 |
| `settings` | 基础服务参数，见[内置服务](#内置服务)。 |
| `template` | 内置模板名称或自定义模板路径；省略时使用组件名。见[模板参考](docs/templates.zh-Hans.md)。 |
| `upstream` | 仅适用于 `package`，覆盖根级构建环境。 |
| `environment!NAME` | 显式容器环境值。应用可覆盖包内服务环境；基础服务不得与参数映射的环境值冲突。 |
| `dependencies` | 基础服务或 `image` 应用的本机启动依赖，以分号分隔。每项为 `组件名`、`组件名:healthy` 或 `基础服务名:initialized`，见[升迁](#升迁)。 |
| `dependences` | 仅用于 `package` 的 `nginx[@tag]` 或 `runtime-*` 声明。运行时须与包内元数据一致。 |
| `probe-host!站点名` | 用于仅声明通配域名的 Web 站点的具体探测主机名。 |
| `file!/容器绝对路径` | 为基础服务、托管 nginx 或镜像应用提供制作端文件，只读挂载。同路径可替换模板自带配置。 |
| `data!/容器绝对路径` | 基础服务或托管 nginx 用 `目录名` 声明共享目录，其他服务用 `服务名:目录名` 只读挂载。见[共享数据目录](docs/templates.zh-Hans.md#共享数据目录)。 |
| `digest`、`identity`、`timestamp`、`size` | 工具记录的镜像身份及可选展示信息，含义见[镜像身份与缓存](docs/implementation.zh-Hans.md#镜像身份与缓存)。 |


### 使用已有应用镜像

已有 Docker 或 Podman 镜像时，在 `example.container` 中直接声明 `image`。以下示例假定镜像包含可执行程序 `/app/worker`，并支持用 `health` 子命令检查就绪状态。

```ini
name=example
version=1.0
distribution=debian@13
source=.
output=.containerized

[worker]
image=team/worker:release
environment!PROFILE=staging
file!/app/settings.json=./conf/worker.json
health=["CMD","/app/worker","health"]
```

```console
dotnet-containerize plan example.container
dotnet-containerize make .containerized/example@1.0-x64.container
```

`plan` 检查清单和本地配置文件，保留标签，不连接引擎。`make` 优先使用本地同名镜像，找不到时再从仓库获取。省略标签时使用 `latest`。容器沿用镜像的启动命令、参数、工作目录和运行用户。`environment!` 覆盖指定环境变量，`file!` 将相对于最终 `source` 的文件原样打包并只读挂载。文件内容可能包含敏感信息。

如果镜像自带有效的 `HEALTHCHECK`，可以省略 `health`。显式声明的检查优先，两者都没有时制作失败。即使设置 `imaging=online`，应用镜像仍随包交付。

如果网关需要等到 `worker` 可以接收请求后再启动，可在同一清单中加入以下组件。示例假定网关镜像自带健康检查。

```ini
[gateway]
image=team/gateway:release
dependencies=worker:healthy
```

`worker` 和 `worker:healthy` 含义相同。目标可以是本清单的另一个应用（`image` 或 `package`）或基础服务，声明顺序不限。上游健康检查应能反映业务就绪状态。若网关还需要由[升迁](#升迁)初始化的数据库，可写成 `dependencies=worker:healthy;store:initialized`，并在升迁中声明 `migration#1.provides=store:initialized`。

`plan` 会拒绝缺失的目标、循环依赖、无效状态、缺少初始化提供者以及对托管入口的依赖。所有应用仍在升迁完成且全部基础服务健康后启动。执行器在每次启动或重启网关前重新检查直接依赖，检查失败就不启动或重启网关。单独重启网关不会连带重启上游。连接地址仍需通过应用配置传入。

**重做同一版**时，使用完成清单并指定新的输出目录。清单中的 `image` 已固定为仓库摘要或本地镜像 ID，回放不会跟随标签变化。也可以直接填写 `仓库@sha256:完整摘要` 或 `sha256:完整本地镜像ID`。本地 ID 只在制作端查找。**升级应用**时，在源清单中选择新镜像并递增容器包版本。如果沿用同一个标签，先在制作端构建或拉取新镜像。

`image` 与 `package` 可用于同一清单的不同组件。两者都按应用执行维护、升级和恢复。`image` 不使用服务模板、`settings` 或 `dependences`，不读取安装包绑定，不根据镜像的 `EXPOSE` 发布宿主端口。需要受管 nginx 入口、`publish!` 或 `probe-host!` 时，请使用具备相应交接文件的 `package`。

### Web 交接与端口发布

安装根 JSON .bindings 含 sites，且具有完整 .web/nginx/<包名>.conf 和 .conf.template 的应用自动加入受管 nginx 入口；多个应用可共享入口。三种格式都要求根 .bindings，没有 Web 资产的应用也一样。

nginx 的 TCP/UDP 端口来自包内绑定，默认按同端口发布到 127.0.0.1；同号覆盖同时作用于两种已声明传输，UDP 不按 TCP/HTTP 探测。用 `容器端口:宿主端口` 列表调整或关闭：

```ini
[zongsoft.web]
package=web/default/.packages/zongsoft.web@1.0.0-x64.deb

[nginx]
settings=port=80:18080,443:none
file!/etc/ssl/zongsoft/fullchain.pem=./certs/fullchain.pem
file!/etc/ssl/zongsoft/key.pem=./certs/key.pem
```

上例中容器端口 80 优先使用宿主端口 18080，容器端口 443 仅保留内部访问。已发布的仅通配域名站点还需要匹配的具体 `probe-host!站点名`，站点名和证书路径必须与实际包内容相符。外部文件声明属于使用它的 nginx 组件；端口在写入清单时即已固定，之后修改 `.settings` 不会改变已保存的容器包。工具不猜测站点、不代签证书，也不修改应用的登录回调或重定向地址。

### 升迁

升迁来自 [Migrator](../migrator/README.zh-Hans.md) 的 `<名称>(migrate)@<版本>_linux-<架构>.tar.gz` 归档及同名 `.sh`，可在规划时用 `--migration:<目录>` 选择，或在清单中写成 `migration#N` 字段。选中的版本不得重复，并按升序执行。

制作只收集文件，不执行 SQL；现场安装和本机预演都会执行它们。修改升迁的连接设置后，应重新制作升迁包。

升迁连接使用安装主机可访问的地址及已发布端口；使用本包内置数据库或对象存储时，可连接宿主的回环地址。应用容器使用的服务名不能直接作为升迁的连接地址。本机预演中的安装主机是隔离验证容器，与制作机的网络环境不同。

#### 等待数据库初始化

例如，`client` 需要 MySQL 中的业务表和一个可用的 Redis。下例假定自定义模板 `client.template` 已配置应用所需的连接地址，升迁包通过安装主机的 `127.0.0.1:13306` 访问 MySQL。

```ini
name=demo
version=1.0
migration#1=.migration/demo(migrate)@1.0_linux-x64.tar.gz
migration#1.dependencies=store:healthy
migration#1.provides=store:initialized

[store]
template=mysql
settings=root-password=${mysql:root_password};port=127.0.0.1:13306

[client]
template=./client.template
dependencies=store:initialized;redis

[redis]
```

1. 启动 `store` 和 `redis`。`store:healthy` 等同于 `store`，要求容器的健康检查通过。
2. `store` 健康后执行第一个升迁包。成功执行并通过 `check` 后，才满足 `store:initialized`。
3. 启动 `client` 前再次检查 `store` 和 `redis` 是否健康。`dependencies` 只声明顺序，地址和端口可通过[服务引用](docs/templates.zh-Hans.md#服务引用)传递。

`migration#N.dependencies` 列出本次升迁需要的基础服务，也可以要求此前升迁提供的 `initialized`。每个 `migration#N.provides` 条目必须为 `服务名:initialized`，其目标自动列入本次健康检查。两项均以分号分隔，可以单独使用。每个初始化状态只能由一个升迁包提供。服务名使用清单节名，支持改名后的服务。普通依赖沿用模板的要求，组件的 `dependencies` 可显式覆盖同名目标的状态。

省略这两个升迁字段时，沿用等待全部基础服务健康的规则。混用新旧声明时也需避免循环等待。显式编排升迁后，请在清单中编辑归档和依赖，不能用 `--migration` 替换。没有提供者、目标不存在、状态无效或依赖成环时制作失败。数据库已由外部初始化时，可在组件中显式要求 `store:healthy`。

`initialized` 依据升迁成功记录和本地 `check` 判断。它不会查询数据表或账号。数据库被替换、恢复或清空后，应另行核实实际数据和对应的升迁状态。

## 内置服务

声明默认监听端口的服务提供 `port`。有数据挂载的服务另提供 `storage=persistent|temporary`，默认 `persistent`。端口默认绑定 `127.0.0.1`。星号表示必填参数，未注明默认值的参数可省略。

| 服务 | 默认宿主端口 | 专属设置 |
| --- | --- | --- |
| caddy | 80 | — |
| canal-server | 11111 | `mysql*=mysql`、`destination*=example`、`user*=canal`、`password*`、`server-id`、`filter`、`exclude`、`metrics-port` |
| clickhouse | 8123 | `native-port` |
| consul | 8500 | 独立开发模式 |
| consul-client | 8500 | `server*=consul-server`、`datacenter*=dc1`、`node` |
| consul-server | 不发布 | `datacenter*=dc1`、`node` |
| elasticsearch | 9200 | `password*` |
| emqx | 1883 | `dashboard-port`、`websocket-port` |
| etcd | 2379 | — |
| filebeat | 不发布 | `logstash=logstash`、`elasticsearch`、`path*=/logs/*.log` |
| grafana | 3000 | `admin-password*` |
| haproxy | 80 | — |
| influxdb | 8086 | — |
| kafka | 9092 | — |
| kibana | 5601 | `elasticsearch*=elasticsearch`、`user*=kibana_system`、`password*`、`language=en` |
| logstash | 5044 | `elasticsearch*=elasticsearch`、`user*`、`password*`、`api-port` |
| loki | 3100 | — |
| mariadb | 3306 | `root-password*`、`database`、`user`、`password` |
| memcached | 11211 | — |
| mongodb | 27017 | `root-user*`、`root-password*` |
| mosquitto | 1883 | — |
| mysql | 3306 | `root-password*`、`database`、`user`、`password` |
| nacos | 8848 | `mode=standalone`、`auth-token*`、`identity-key*`、`identity-value*`、`console-port`、`grpc-port` |
| nats | 4222 | `monitoring-port` |
| nginx | 取自 Web 绑定 | `port=80:18080,443:none` 等映射列表 |
| opensearch | 9200 | `password*` |
| otel | 4317 | `http-port` |
| postgresql | 5432 | `password*`、`user=postgres`、`database=postgres` |
| prometheus | 9090 | — |
| rabbitmq | 5672 | `user*`、`password*`、`management-port` |
| redis | 6379 | `persistence=both`、`password`、`maxmemory`、`maxmemory-policy` |
| rocketmq-broker | 10911 | `namesrv*=rocketmq-namesrv`、`remoting-port`、`grpc-port` |
| rocketmq-dashboard | 8082 | `namesrv*=rocketmq-namesrv`、`proxy=rocketmq-broker` |
| rocketmq-namesrv | 9876 | — |
| rustfs | 9000、9001 | `access-key*`、`secret-key*`、`console-port=127.0.0.1:9001` |
| sqlserver | 1433 | `password*`、`accept-eula*`；仅 x64 |
| tdengine | 6041、6060 | `console-port=127.0.0.1:6060` |
| valkey | 6379 | 同 Redis |
| xxl-job-admin | 8080 | `mysql*=mysql`、`database*=xxl_job`、`user*`、`password*`、`language=zh_CN`、`retention=30`（仅 x64） |
| zipkin | 9411 | `sampling=1.0` |
| zookeeper | 2181 | — |

除 nginx 映射列表外，端口参数接受 `16379`（回环地址）、`192.0.2.10:16379`、`[::1]:16379` 或 `none`。它只改变宿主发布，不改变容器监听；`none` 表示仅在容器网络内部可访问。辅助端口默认不发布，RustFS、TDengine 控制台除外。未声明可写数据目录的服务不接受 `storage`。Filebeat 默认只采集文件，不发布端口。

[Canal 与 XXL-JOB](docs/templates.zh-Hans.md#canal-与-xxl-job) 默认等待 MySQL 初始化。[Elastic 日志采集](docs/templates.zh-Hans.md#elastic-日志采集)示例涵盖 HTTPS 证书、服务账号、nginx 日志共享、Pipeline 替换和 Filebeat 直连。[Zipkin](docs/templates.zh-Hans.md#zipkin) 默认使用内存存储。

`temporary` 使用匿名卷：同一容器停止、启动、重启时保留数据，工具删除该容器时一并清理。启动基础设施不会隐式重建已有容器。持久目录在普通卸载后保留，显式 purge 才清理；切换设置不会迁移旧数据。

Redis、Valkey 的 `persistence` 可为 `both`、`rdb`、`aof` 或 `none`；AOF 每秒同步，RDB 使用默认快照周期。`password` 默认空，非空时同时配置认证和匹配的健康检查。`maxmemory`、`maxmemory-policy` 使用所选镜像接受的语法，storage 与 persistence 相互独立。

用 `dotnet-containerize plan consul-server consul-client --name:example --version:1.0` 生成单机 Consul 清单。Server 默认只在容器网络内提供服务，Client 加入 Server 后，应用通过 `consul-client:8500` 访问，宿主机通过 `127.0.0.1:8500` 访问。只需 Server 时可以单独声明 `consul-server`，用 `settings=port=8500` 发布 HTTP 接口。服务改名见 [Consul 示例](docs/templates.zh-Hans.md#consul)。

`consul` 保留独立开发模式，重启后内存中的键值和服务目录会丢失，设置 `storage=persistent` 也不能保留这些数据。需要持久化时请使用 `consul-server`。

用 `dotnet-containerize plan rocketmq-namesrv rocketmq-broker --name:example --version:1.0` 生成单机 RocketMQ 清单。两个服务都要声明。NameServer 通过健康检查后，Broker 才会启动，并同时启用内嵌 Proxy。容器网络内的客户端可用 `rocketmq-namesrv:9876` 查询路由，或用 `rocketmq-broker:8081` 连接 gRPC。服务改名和宿主访问方式见 [RocketMQ 示例](docs/templates.zh-Hans.md#rocketmq)。

需要管理控制台时，运行 `dotnet-containerize plan rocketmq-namesrv rocketmq-broker rocketmq-dashboard --name:example --version:1.0` 生成清单。部署后，Dashboard 通过容器网络连接 NameServer 和 Broker 的内嵌 Proxy。宿主机访问地址为 `http://127.0.0.1:8082`。模板默认未启用登录认证，请将访问范围限制在可信用户内。

服务参数不会启用镜像中缺失的管理功能，也不会修改已有数据库中的凭据。SQL Server 的 `accept-eula` 由操作者按许可填写。caddy、haproxy 是独立入口模板，不接收应用的 nginx 托管资产，其配置需要由所选镜像或自定义模板提供。完整仓库、辅助端口和参数映射见[模板参考](docs/templates.zh-Hans.md)。

## 本机预演

`run` 从空白系统开始，不能预演 `bootstrap=existing` 容器包。请使用 `offline` 或 `online` 制作预演包。

`run` 校验容器包后，在隔离的 Linux 容器内执行包中原有的 `install.sh`，覆盖 bootstrap、镜像导入、升迁、应用启动和健康检查。外层使用所选 Docker/Podman，内部使用独立 Docker；容器包必须与外层引擎的原生架构一致，外层无须 Compose。

- 每次会话都从全新的安装状态和测试数据开始；干净的底图以及校验通过的基础设施、入口镜像可复用。
- 优先使用容器包声明的宿主端口，冲突时分配空闲端口，并打印实际响应成功的地址。Web 入口发布到所有 IPv4 接口，普通 TCP 服务发布到回环地址，因此局域网可达性仍取决于防火墙和虚拟机网络。
- 应用直接发布的 TCP 地址附带绑定别名或配置路径，例如 `zongsoft.daemon: 127.0.0.1:32102  (zeromq/outgoing)`。终端中圆括号内的标签文字以暗黄色显示。优先选择能在应用内区分绑定的简短别名，共享发布地址并列显示去重后的标签；宿主端口变化后仍按绑定引用标注。没有别名的地址保持原有显示。
- 必需的 Web 入口探测失败会使预演失败；非 Web TCP 端口的本机转发失败会告警，而安装失败或服务自身健康失败仍会阻止就绪。普通应用端口不要求提供 Web 入口信息。
- 域名探测连接本机端口并保留 Host 与 SNI，HTTPS 会验证证书；不修改 hosts、DNS 和信任库，因此用浏览器访问域名仍需自行准备解析。重定向只报告目标，不跟随。
- 就绪后按 **Ctrl+C**，清理成功时返回 `0`；启动期间取消返回 `130`。安装或探测失败会保留已建立的现场直到按 Ctrl+C，并保留失败状态。
- 同一应用已有预演环境时不允许启动第二个会话。强制结束进程可能留下资源，请按输出中的归属信息确认后再清理。

> 🚨 注意：预演会实际执行包内应用和升迁，应使用适合测试的配置。容器共享宿主内核，不能代替真实目标主机验收。

## 现场操作

把容器包复制到匹配的 Linux 主机并解压到独立目录，以下命令在 root 会话中执行：

```sh
mkdir example-bundle
tar -xzf example@1.0-x64.tar.gz -C example-bundle
cd example-bundle
./install.sh
containerizer status --name example
```

安装器把所需资产保存到受管位置，并安装或复用 `/usr/local/bin/containerizer`。此后状态、生命周期、恢复和卸载都不依赖解压目录。

现场选项使用空格分隔，`BUNDLE` 表示容器包归档或已解压目录：

| 命令 | 作用 |
| --- | --- |
| `containerizer install BUNDLE [--name NAME] [--no-start]` | 安装归档或已解压目录；同名已有部署会执行升级检查。 |
| `containerizer prepare BUNDLE --name NAME` | 保存资产并准备引擎和镜像，停在 `Prepared`；既不停止应用，也不执行升迁。 |
| `containerizer upgrade BUNDLE --name NAME [--no-start]` | 升级已有部署。 |
| `containerizer list` | 列出安装记录。 |
| `containerizer status --name NAME` | 以 JSON 输出安装状态。 |
| `containerizer logs [COMPONENT] --name NAME [--tail 100] [--follow]` | 查看或跟随容器日志。 |
| `containerizer stop --name NAME` | 进入维护并停止应用和入口；基础设施继续运行。 |
| `containerizer start --name NAME` | 启动已准备完成的应用和入口，健康检查通过后解除维护。 |
| `containerizer restart [COMPONENT] --name NAME` | 重启应用和入口，或指定组件；维护中或存在未完成事务时拒绝。 |
| `containerizer recover --name NAME [--retry-migration VERSION]` | 继续原失败或中断事务，恢复后保持待启动状态。 |
| `containerizer uninstall --name NAME [--purge]` | 卸载；`./uninstall.sh [--purge]` 可从容器包目录定位同一安装身份。 |

`--no-start` 仍会启动基础设施并执行升迁，只让应用和入口停在 `ReadyToStart`。命令执行前已处于维护状态时，同样不会自动启动应用。

首次安装或普通卸载后重装时，执行器按依赖顺序启动基础服务。若 `client` 通过[服务引用](docs/templates.zh-Hans.md#服务引用)或 `dependencies` 依赖 `store`，执行器会等 `store` 的容器健康检查通过后再启动 `client`。显式执行 `containerizer restart client --name example` 时也会先检查其直接依赖。升级沿用已运行的基础服务。

执行器在每次显式编排的升迁前检查其所需的基础服务，在应用启动前检查全部基础服务。安装期间健康检查失败或超时会返回退出码 `6`，保留维护状态和原事务。排除故障后，执行 `containerizer recover --name example` 恢复，再执行 `containerizer start --name example` 启动应用和入口。

### 容器包内容

| 路径 | 内容 |
| --- | --- |
| `install.sh`、`uninstall.sh` | 调用包内执行器的薄启动入口。 |
| `containerizer` | 内嵌英文和简体中文资源的 Native AOT 执行器。 |
| `name[-tag]@version-arch.container` | 与外部副本一致的完成清单。 |
| `containerizer.json`、`checksums.sha256` | 执行计划与文件校验和；计划的哈希标识发行内容。 |
| `compose.yaml`、`config/` | 已生成的运行配置和只读运行资产。 |
| `images/`、`packages/`、`migration/` | 离线镜像、bootstrap 包和升迁归档，按需存在。 |
| `README.md`、`README.zh-Hans.md` | 该容器包的操作说明，含建议的升迁顺序。 |

### 现场目录

| 现场位置 | 内容 |
| --- | --- |
| `/var/lib/containerizer/apps/NAME/` | 安装记录、发行资产、升迁状态。 |
| `/var/lib/containerizer/data/NAME/` | 服务持久数据。 |
| `/var/log/containerizer/NAME/` | 升迁尝试结果日志。 |
| `/var/cache/containerizer/NAME/` | bootstrap 下载与暂存。 |

普通卸载删除本应用的容器、匿名卷及网络，保留数据、发行资产、升迁记录和镜像，供排查、重装或后续 purge。purge 进一步删除核实归属的本地资产及独占镜像，最后删除安装记录；中断后可重复执行。全局执行器、Docker/Compose、原始交付介质及远端数据不属于 purge 范围。

### 升级与升迁

升级允许更新应用、应用配置和入口。请保持目标系统约束、基础设施镜像身份、有效配置和 bootstrap 包集合不变。升级时不能切换到或离开 `bootstrap=existing` 模式。普通卸载后重新安装仍会执行这些检查。

失败会保留维护状态和诊断，不自动启动旧版本，也不自动重跑失败 SQL。排查后执行 `recover`；只有确认可重试时，才指定当前事务中的失败升迁版本，随后显式启动。

多主机维护由操作者编排：逐机 prepare 和 stop，对指定主机使用 `--no-start` 升级，待全部必要升迁成功后再逐机启动。

## 镜像源与缓存

`.mirrors` 只替换容器镜像仓库，不替换 Debian/RPM 软件包源或 `download.docker.com` 等下载站。准备离线 bootstrap 依赖和运行环境镜像时，仍需直接或通过制作进程的代理访问这些站点。

可在最终输出目录放置可选的 `.mirrors` 文件；`run` 读取所选归档旁的该文件，`plan` 完全不读取：

```ini
docker.io=mirror.example.com/docker.io
mcr.microsoft.com=mirror.example.com/mcr
```

值为自选可信的 `主机[:端口][/路径前缀]`，多个地址用分号分隔，不带协议、tag、digest、凭据或末尾斜线。工具先复用校验通过的缓存，再依次尝试各镜像源，最后回到原仓库；任何回退都不会改变已固定的摘要和平台。这些规则不写入容器包：现场普通安装使用引擎自身的配置。公开镜像源清单见 [hosting 镜像源说明](https://github.com/Zongsoft/hosting/blob/main/README.zh-Hans.md#镜像配置)，完整的解析与缓存规则见[镜像源](docs/implementation.zh-Hans.md#镜像源)。

应用公共运行环境缓存在 Windows 的 `%LOCALAPPDATA%/Zongsoft/containerizer` 或 Linux 的 `~/.cache/Zongsoft/containerizer` 下（绝对路径 `XDG_CACHE_HOME` 可替代 Linux 缓存基目录），其中不含应用安装包和应用数据。需要更新系统底图或运行时补丁时使用 `make --refresh`；缓存分层与手动清理边界见[镜像身份与缓存](docs/implementation.zh-Hans.md#镜像身份与缓存)。

## 参考示例

- Zongsoft hosting 项目
	- [容器交付](https://github.com/Zongsoft/hosting/blob/main/README.zh-Hans.md#容器交付) —— 脚本流程、镜像交付选项与 Nginx 端口
	- [`containerize.cmd`](https://github.com/Zongsoft/hosting/blob/main/containerize.cmd) —— plan/make/run 交互包装脚本
	- [`.containerized/.settings`](https://github.com/Zongsoft/hosting/blob/main/.containerized/.settings) —— 所有容器包共享的服务默认值
	- [`.containerized/.mirrors`](https://github.com/Zongsoft/hosting/blob/main/.containerized/.mirrors) —— 制作与预演使用的镜像源
	- [`.env`](https://github.com/Zongsoft/hosting/blob/main/.env) —— 服务默认值引用的变量
	- [`migrate.cmd`](https://github.com/Zongsoft/hosting/blob/main/migrate.cmd) —— 升迁归档制作
	- [`pack.cmd`](https://github.com/Zongsoft/hosting/blob/main/pack.cmd) —— 应用安装包
	- [Web 宿主](https://github.com/Zongsoft/hosting/tree/main/web/default) —— `.web/nginx` 交接资产与 `web.profile`

- 相关工具
	- [Packager](../packager/README.zh-Hans.md) —— 应用安装包及其 [Web 托管配置](../packager/docs/web.zh-Hans.md)
	- [Migrator](../migrator/README.zh-Hans.md) —— 升迁归档与启动脚本
	- [Deployer](../deployer/README.zh-Hans.md) —— 把插件部署进这些包所承载的宿主

## 相关文档

- [实现说明](docs/implementation.zh-Hans.md)：制作数据流、Web 交接、交付协议、安装状态、缓存与验证边界。
- [模板参考](docs/templates.zh-Hans.md)：内置仓库、端口、参数映射及自定义模板格式。
- [开发指南](SKILL.md)：代码维护、构建、测试及隔离验证。

<a id="binding-publication"></a>

### 按应用绑定发布端口

应用安装包必须包含 Packager 生成的根 `.bindings`；Web 应用还需完整代理资产。配置声明示例见 [Packager](../packager/README.zh-Hans.md#application-bindings)。在已有清单的应用组件段添加发布覆盖，例如该组件已包含别名 `web`、`garnet`、`receiver`：

```ini
[application]
publish!web = auto
publish!garnet = tcp://127.0.0.1:16379
publish!receiver = udp://0.0.0.0:19000
health = ["CMD-SHELL","kill -0 1"]
```

这是应用组件段的字段片段，保留清单中已有的组件名和包来源，不用这段替代完整清单。

| 配置 | 来历与结果 |
| --- | --- |
| `publish!web=auto` | `web` 来自包内别名；已经代理的绑定只保留内部访问。没有代理的绑定按原端口发布到宿主回环地址。 |
| `publish!garnet=tcp://127.0.0.1:16379` | `16379` 是选择的宿主端口；容器端口如 `6379` 来自 Garnet 声明。只允许包内已声明的 TCP。 |
| `publish!receiver=udp://0.0.0.0:19000` | 宿主所有 IPv4 网卡的 UDP 19000 转到声明中的 UDP 端口，例如 9000；不会创建 TCP 映射。 |
| `publish!garnet=none` | 取消这个绑定的直接宿主映射；已有代理路由保留。 |
| `health` | 显式选择进程检查；省略时同样默认检查 PID 1 存活。业务就绪检查应提供明确命令。 |

选择器也可写完整绑定 ID，必须唯一；同时通过 ID 和别名覆盖同一项会失败。多条宿主映射以分号分隔，例如同时发布声明支持的 `tcp://127.0.0.1:18443;udp://127.0.0.1:18443`。TCP/UDP 同号可以共存。一个绑定若含多个不同容器端口，应把源声明拆成明确项后再指定覆盖。

生成的容器网络使用 IPv4，跨容器连接或直接发布需要 `0.0.0.0` 监听；回环、固定 IP、DNS 或仅 IPv6 声明不能据此认定可达。宿主发布地址可独立使用字面 IPv4/IPv6。工具不会修改应用配置中的监听地址、启动参数或协议通告地址。Nginx 入口仍使用前文 `port=80:18080,443:none` 设置；两种发布配置分别作用于入口与应用绑定。

`/metrics`、gRPC 反射、`/opentelemetry` 都不能自动当作业务健康接口。UDP 发布也不表示 TCP/HTTP 探测成功；人工验收应分别确认端口、协议和业务响应。
