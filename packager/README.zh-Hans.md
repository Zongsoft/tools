# Zongsoft 打包工具

![License](https://img.shields.io/github/license/Zongsoft/tools)
![NuGet Version](https://img.shields.io/nuget/v/Zongsoft.Tools.Packager)
![NuGet Downloads](https://img.shields.io/nuget/dt/Zongsoft.Tools.Packager)
![GitHub Stars](https://img.shields.io/github/stars/Zongsoft/tools?style=social)

[English](README.md) | [简体中文](README.zh-Hans.md)

终端用颜色区分警告、错误和成功提示；重定向输出为纯文本，并保留原输出通道。

运行 `dotnet-pack --help` 或 `dotnet-pack -h` 查看常用选项：命令名为粗体青色，选项名为青色，占位符及候选值为绿色。帮助直接返回 `0`，不读取 `.env` 或处理输入文件。 也支持 `dotnet-pack tar --help`、`dotnet-pack deb --help` 和 `dotnet-pack rpm --help`，各子命令同样支持 `-h`。 打包流程开始后，结束时显示一行总耗时，命令名称和秒数以粗体青色突出；失败退出也显示已用时间，耗时本身不表示成功。

`dotnet-pack` 是一个 .NET 全局工具，把应用文件目录（如纯前端 `dist` 或已发布的 .NET 应用）制作成可在 Linux 上分发和安装的 **`.tar.gz`**、**`.deb`**、**`.rpm`** 安装包，并按需生成 systemd 服务、安装/卸载脚本和 Nginx 站点配置。

包格式由 .NET 直接写出，不依赖外部的 `tar`、`dpkg-deb`、`rpmbuild` 或 `cpio` 命令，因此在 Windows 上同样可以制作 Linux 安装包。

> 🚨 注意：`dotnet-pack` 只 **制作** 安装包，从不安装。但安装包在目标主机上安装时会执行生命周期脚本，可能修改系统文件、服务和应用目录。部署到生产主机前，请先检查包内容并在预发布环境验证。

## 目录

- [功能特性](#功能特性)
- [基础概念](#基础概念)
- [安装](#安装)
- [快速开始](#快速开始)
- [命令参考](#命令参考)
- [应用身份与版本文件](#应用身份与版本文件)
- [打包项](#打包项)
- [systemd 服务](#systemd-服务)
- [生命周期脚本](#生命周期脚本)
- [Web 托管配置](#web-托管配置)
- [应用网络绑定](#application-bindings)
- [升迁产物集成](#升迁产物集成)
- [变量](#变量)
- [包格式](#包格式)
- [推荐打包流程](#推荐打包流程)
- [故障排查](#故障排查)
- [从源码构建](#从源码构建)
- [相关文档](#相关文档)

## 功能特性

> 应用网络绑定：三种包均交付应用根 `.bindings` 文件。通过配置中的声明生成 Web/gRPC 转发并供容器端口发布使用，见 [用法与示例](#application-bindings)。

- **一套命令，三种格式**：`tar`、`deb`、`rpm` 子命令共享同一套元数据、变量、文件条目、服务脚本和输出命名规则。
- **systemd 服务**支持指定前台启动命令、自动查找 .NET 宿主或收录已有的 `.service` 文件。监听地址由应用运行配置管理。
- **完整的生命周期**：为所有格式生成安装和卸载脚本，支持自定义钩子及前置/后置脚本片段。
- **灵活的载荷选择**：支持显式文件、递归目录、路径段通配（含 `**`）、排除模式、目标别名，以及 `/etc/nginx/conf.d/zongsoft.web.conf` 这类根路径条目。
- **应用版本管理**：读取源目录的 `.edition` 清单或 `.version` 标识，支持多个发行版。使用 `--writeback` 可在制包成功后回写所选版本。
- **Web 托管配置**：从 `web.profile` 生成 Nginx 站点配置，并在安装时激活。
- **升迁集成**：收录独立 [migrator 工具](../migrator/README.zh-Hans.md)制作的升迁产物，安装时自动执行。
- **变量**：支持 `${name}` 模板引用语法，可从环境变量和 `.env` 文件取值。
- **跨平台制包**：在 Unix 类系统上保留文件权限；在 Windows 上为可执行文件提供保守的默认权限。

## 基础概念

使用本工具前，先了解以下概念；后续各章节都建立在它们之上。

### 制包流程

一次制包依次完成以下步骤：

1. **固定源目录**：解析 `--source`（默认当前目录）。
2. **确定应用身份**：合并源目录的 `.edition` 清单文件或回退读取的 `.version` 版本标识文件中的值与 `--name`、`--edition`、`--version` 选项。
3. **加载变量**：组合命令选项、source 直属 `.env`（含显式导入）和环境变量，默认值由 Core 在最后回退查询。
4. **收集打包项**：按位置参数和 `--exclude` 确定载荷文件。
5. **生成附属内容**：systemd 服务、生命周期脚本、Nginx 配置、升迁产物。
6. **编码并写出**：生成 `.tar.gz`（含配套 `.sh`）、`.deb` 或 `.rpm`。
7. 若启用 `--writeback`，制包成功后将所选版本**回写到源目录**。

### 核心术语

| 术语 | 含义 |
| --- | --- |
| **源目录** | `--source` 指向的已发布或已暂存的应用文件目录。打包项、输出目录、升迁产物等相对路径都以它为基准。 |
| **应用身份** | 名称（name）、可选发行版 _(**E**dition)_ 和 版本号 _(**V**ersion)_ 的组合，决定包名、默认安装目录和包内 `.version`。 |
| **打包项(载荷)** | 最终写入安装包的文件。不提供位置参数时递归包含整个源目录；提供时只包含所列文件和目录。 |
| **安装根** | 应用在目标主机上的安装目录，默认由标识推导，例如 `/opt/zongsoft/hosting/web`。普通载荷相对它安装。 |
| **根路径条目** | 别名以 `/` 开头的打包项，安装到系统绝对路径（如 `/etc/...`），而不是安装根之下。 |
| **服务(daemon)** | 默认生成或收录的 systemd 服务，安装后启用。只打包文件时使用 `--daemon:none`。 |
| **生命周期脚本** | 在目标主机安装前后、卸载前后执行的脚本，默认自动生成，也可自定义。 |
| **变量** | 在选项值和打包项中以 `${name}` 引用的值。 |

### 职责边界

| 本工具负责 | 本工具不负责 |
| --- | --- |
| 生成安装包文件及 tar 包配套的 `.sh` 安装脚本 | 安装、升级或卸载安装包：tar 包由 `.sh` 安装，`.deb`/`.rpm` 由系统包管理器安装 |
| 生成 systemd 服务、生命周期脚本和 Nginx 配置 | 在目标机上启停服务、配置证书或运行 Nginx |
| 写入依赖声明（`Depends`、`Requires` 等） | 下载或内嵌依赖的软件包 |
| 按名称匹配并原样携带升迁产物 | 解析或执行升迁计划（由 [migrator](../migrator/README.zh-Hans.md) 负责） |

## 安装

作为 .NET 全局工具安装、更新、检查和卸载：

```bash
# 安装
dotnet tool install -g Zongsoft.Tools.Packager

# 更新
dotnet tool update -g Zongsoft.Tools.Packager

# 检查
dotnet tool list -g
dotnet-pack

# 卸载
dotnet tool uninstall -g Zongsoft.Tools.Packager
```

### 从本地源码安装

无需发布到 [nuget.org](https://nuget.org)，即可从源码生成的 `.nupkg` 安装以便测试。以下命令使用 .NET 11 SDK，在本仓库的 `packager` 目录执行；packager 不需要原生升迁执行器或 AOT 构建环境。

1. 生成本地工具包：

   ```powershell
   dotnet pack src/Zongsoft.Tools.Packager.csproj -c Release
   ```

2. 确认 `src/bin/Release/Zongsoft.Tools.Packager.<version>.nupkg` 已生成后安装（版本号自动从项目文件读取）：

   ```powershell
   $toolVersion = dotnet msbuild src/Zongsoft.Tools.Packager.csproj -getProperty:Version -nologo
   dotnet tool install -g Zongsoft.Tools.Packager --version "$toolVersion" --source ./src/bin/Release --no-http-cache
   ```

3. 若已安装该工具（尤其是重新编译了同一版本），先执行 `dotnet tool uninstall -g Zongsoft.Tools.Packager` 再重复第 2 步，最后用 `dotnet tool list -g` 核对版本。

说明：

- `--source` 限定本次安装只使用本地目录，避免选中 NuGet.org 的同名包；`--no-http-cache` 禁用下载缓存。选项详见 [.NET 工具安装文档](https://learn.microsoft.com/zh-cn/dotnet/core/tools/dotnet-tool-install)。
- 这里的“本地”指包来源，`-g` 仍会替换当前用户的全局工具。

> 🚨 注意：只做本地测试时不要运行 Cake 的 `pack` 任务，它会把包推送到 NuGet.org。

## 快速开始

本节以 hosting 仓库中真实的 [Zongsoft.Hosting.Web](https://github.com/Zongsoft/hosting/tree/main/web/default) 宿主为例，完整演示“准备应用 → 制包 → 检查”的过程。其他应用只需替换名称、版本和文件列表。

### 第 1 步：准备应用

通过 hosting 根目录的 [deploy.cmd](https://github.com/Zongsoft/hosting/blob/main/deploy.cmd) 准备应用及插件，源目录选择 `web/default`。选择一个方案、环境和网络，将调试设为 `off`（Release），然后选择 Linux、x64。填写框架覆盖值时，deploy.cmd 将同一值传给 Cake 和 deployer，pack.cmd 须输入相同值；留空时须保持 `.env` 的框架与 Cake 默认值一致。deploy.cmd 完成构建与部署后退出，打包请另行运行 pack.cmd：

```cmd
set "Environment=production"
cd /d D:/Zongsoft/hosting
deploy.cmd web/default
```

### 第 2 步：生成安装包

在 `hosting/web/default` 中执行以下命令。当前目录是源目录，位置参数选择载荷。示例沿用源目录的应用名 `Zongsoft.Hosting.Web`，据此推导默认安装目录并自动查找 DLL。若使用 hosting 仓库的 [pack.cmd](https://github.com/Zongsoft/hosting/blob/main/pack.cmd)，请按脚本实际传入的名称和路径核对产物。

```cmd
dotnet-pack deb ^
	--name:Zongsoft.Hosting.Web ^
	--title:Zongsoft.Web ^
	--version:1.0.0 ^
	--compilation:Release ^
	--platform:linux ^
	--architecture:x64 ^
	--Environment:production ^
	--DOTNET_ENVIRONMENT:production ^
	--ASPNETCORE_ENVIRONMENT:production ^
	--daemon:zongsoft.web ^
	--runtime:aspnet ^
	--web:nginx ^
	--daemon-environments:Environment,DOTNET_ENVIRONMENT,ASPNETCORE_ENVIRONMENT ^
	--exclude:**/logs/;bin/${compilation}/${framework}/*.staticwebassets.* ^
	--output:.packages ^
	../../mime ^
	appsettings.json ^
	web*.config ^
	web*.option ^
	wwwroot ^
	plugins ^
	bin/${compilation}/${framework}:~
```

| 选项或参数 | 作用 |
| --- | --- |
| `--name:Zongsoft.Hosting.Web` | 软件包名称，默认安装根为 `/opt/zongsoft/hosting/web`。 |
| `--title:Zongsoft.Web` | 人类可读标题，也作为服务描述。 |
| `--version:1.0.0` | 示例发行版本号，请按实际版本号设置。 |
| `--compilation`、`framework` | 编译配置由选项传入，框架从组合变量来源（本例为 hosting `.env`）读取；供 `--exclude` 和载荷参数中的 `${compilation}`、`${framework}` 引用。 |
| `--Environment`、`--DOTNET_ENVIRONMENT`、`--ASPNETCORE_ENVIRONMENT` | 自定义变量，经 `--daemon-environments` 写入生成服务的环境变量。 |
| `--daemon:zongsoft.web` | 选择主服务 `zongsoft.web.service`。 |
| `--runtime:aspnet` | 根据自动定位的 `Zongsoft.Hosting.Web.dll` 和相邻的 `runtimeconfig.json` 核对 ASP.NET Core 要求。 |
| `--web:nginx` | 依据宿主的 `web.profile` 生成 Nginx 站点配置。 |
| `--exclude` | 跳过日志目录和构建产生的静态 Web 资产清单。 |
| `--output:.packages` | 安装包输出到宿主目录下的 `.packages`。 |
| `../../mime` 至 `plugins` | 选择载荷：hosting 仓库根目录的 MIME 定义、宿主配置、静态文件和已部署的插件。 |
| `bin/${compilation}/${framework}:~` | 目录别名 `~` 把编译输出的内容直接放到安装根目录。 |

> 💡 提示：把 `deb` 换成 `tar` 或 `rpm` 即可生成其他格式。重复生成同一格式时，请更换输出目录或添加 `--overwrite`。
>
> hosting 脚本会额外传入 `--overwrite=true` 覆盖同名产物，并传入 `--writeback=true` 回写源版本文件。直接运行 `dotnet-pack` 时，两项默认值均为 `false`。

根脚本选择 daemon 时生成 `zongsoft.daemon.service`，传入 `Environment` 和 `DOTNET_ENVIRONMENT`；选择 terminal 时传入相同变量但使用 `--daemon:disabled`，不会为交互式终端设置进程环境。根打包脚本支持三个宿主，均可选择收录已有升迁产物，不会自动制作它们；先在 hosting 根目录运行 `migrate.cmd`，再在根脚本的升迁提示中填写 `zongsoft`。完整脚本参数见 [hosting README](https://github.com/Zongsoft/hosting/blob/main/README.zh-Hans.md#安装包与升迁包)，工具行为以本 README 为准。

### 第 3 步：检查产物

上例在宿主目录生成 `.packages/Zongsoft.Hosting.Web@1.0.0-x64.deb`。在 Linux 或 WSL 的宿主目录中，用以下只读命令查看元数据和文件清单，不会执行生命周期脚本：

```bash
dpkg-deb --info ./.packages/Zongsoft.Hosting.Web@1.0.0-x64.deb
dpkg-deb --contents ./.packages/Zongsoft.Hosting.Web@1.0.0-x64.deb
```

其他格式的检查与安装方法见[包格式](#包格式)。

### 输出文件命名

包文件名由标识、发行版 _(**E**dition)_（可选）、版本号 _(**V**ersion)_ 及架构组成：

```text
<name>@<version>-<architecture>.<extension>
<name>-<edition>@<version>-<architecture>.<extension>
```

- `<name>` 取自应用名称。`--daemon` 独立选择服务。更新已有脚本时请核对产物文件名、系统包名和安装目录。需要沿用指定目录时显式设置 `--install-path`。
- `<architecture>` 为小写架构名，例如 `x64`、`arm64`；`<extension>` 为 `tar.gz`、`deb` 或 `rpm`。
- tar 包配套的 `.sh` 安装入口使用相同的文件主名。

## 命令参考

> 本节及后续章节的 .NET 示例沿用快速开始的约定：在 hosting 仓库的 `web/default` 宿主目录中执行，并已按 deploy.cmd 完成 Release、net10.0 编译与插件部署。

### 语法

```bash
dotnet-pack tar <选项...> [打包项...]
dotnet-pack deb <选项...> [打包项...]
dotnet-pack rpm <选项...> [打包项...]
```

- 必须指定且只指定 `tar`、`deb`、`rpm` 之一。三个子命令共享通用选项，`deb` 和 `rpm` 另有各自的包关系选项。
- 选项写作 `--key:value` 或 `--key=value`；含空格的值按终端语法加引号。
- 位置参数是[打包项](#打包项)，省略时打包整个源目录。

退出码：

| 退出码 | 含义 |
| --- | --- |
| `0` | 制包成功 |
| `1` | 参数、输入或制包失败 |
| `2` | 未指定命令 |

以下选项表中，标记 **必需** 的选项必须提供；标记 _条件必需_ 的选项仅在源目录既无 `.edition` 也无 `.version` 时必需。

### 身份与目标平台

| 选项 | 默认值 | 说明 |
| --- | --- | --- |
| `--name:<name>` | _条件必需_ | 应用/软件包名称，也用于定位生成服务时的 .NET 宿主程序集。 |
| `--version:<version>` | _条件必需_ | 发行版本号；存在源目录的 `.edition` 清单文件或 `.version` 版本标识文件时，覆盖其中所选版本的版本号。零版本号 _(`0.0.0.0`)_ 会被拒绝。 |
| `--edition:<name>` | 由 `.edition` 定义 | 可选发行版名，追加到包名。 |
| `--platform:<platform>` | **必需** | 目标平台：`linux`、`unix`、`osx`、`windows`/`win`、`unknown`；Linux 包通常用 `linux`。 |
| `--framework:<tfm>` | `framework` 变量或空 | 可选 .NET 目标框架，例如 `net10.0`；用于查找 `bin/<compilation>/<framework>` 中的宿主。省略选项时按变量来源查找；显式空值终止回退；最终值为空时跳过该构建目录，仍可定位源目录中的宿主。 |
| `--architecture:<arch>` | `x64` | 目标 CPU 架构，例如 `x64`、`x86`、`arm64`、`arm`。 |
| `--compilation:<name>` | `Release` | 可选 .NET 构建配置，用于查找 `bin/<compilation>/<framework>` 中的宿主；也可通过 `${compilation}` 引用。 |

普通文件打包、显式指定服务启动命令、源目录已有应用 DLL 或使用现成的 `.service` 文件时，均可省略 `--framework` 和 `--compilation`。这两个选项不会执行编译。从 .NET 构建目录查找宿主时，通过 `--framework`、环境变量或 source 直属 `.env`（含显式导入）提供框架，`--compilation` 默认为 `Release`。

### 输入与输出

| 选项 | 默认值 | 说明 |
| --- | --- | --- |
| `--source:<path>` | 当前目录 | 待打包的源目录。 |
| `--writeback[:布尔值]` | `false` | 制包成功后是否保存源目录的 `.edition` 和 `.version`。 |
| `--output:<path>` | 源目录 | 安装包输出目录。无论是否以分隔符结尾都视为目录，不能指定文件名；相对路径基于 `--source`。 |
| `--exclude:<patterns>` | 空 | 加载打包项时跳过的文件模式，多个模式用逗号或分号分隔。 |
| `--overwrite[:布尔值]` | `false` | 覆盖已存在的产物；tar 归档和安装脚本作为一组提交。 |

### 安装与服务

| 选项 | 默认值 | 说明 |
| --- | --- | --- |
| `--install-path:<path>` | `/opt/<名称路径>` | 应用名称转为小写，每个点号替换为 `/`。例如 `Zongsoft.Hosting.Web` 对应 `/opt/zongsoft/hosting/web`。 |
| `--daemon:<名称或文件>` | 自动查找/生成 | systemd 服务标识或现有 `.service` 文件；`none`、`disable`、`disabled` 禁用服务。 |
| `--daemon-command:<命令>` | 自动查找 .NET 宿主 | 生成服务的完整前台启动命令。含空格时用外层引号传递整个值。 |
| `--daemon-directory:<目录>` | 安装根目录 | 生成服务的工作目录。可写相对于安装根的路径或安装根内的绝对路径。 |
| `--daemon-environments:<名称列表>` | 空 | 生成服务时从变量视图读取这些名称的值，写入 `Environment=`；用 `,` 或 `;` 分隔。 |
| `--runtime:<名称[@版本]>` | 省略 | 声明服务运行时，例如 `java@21`、`node`、`python`、`dotnet`、`aspnet` 或 `provided`。 |
| `--libraries:<列表>` | 省略 | 额外原生运行库，以 `;` 分隔，每项可附加 `@ABI`。在 Shell 中用引号包住整个选项。 |

### 包描述

| 选项 | 默认值 | 说明 |
| --- | --- | --- |
| `--title:<text>` | 空 | 人类可读的软件包标题，也用作生成的 systemd 描述。 |
| `--summary:<text-or-file>` | 空 | 简短摘要，取值规则见[文本来源](#文本来源)。 |
| `--description:<text-or-file>` | 空 | 详细描述，取值规则见[文本来源](#文本来源)。 |
| `--homepage:<url>` | `https://github.com/Zongsoft` | 项目主页。 |
| `--license:<text>` | 空 | 许可证表达式或名称。 |
| `--category:<text>` | 格式默认值 | Debian `Section`（默认 `utils`）或 RPM `Group`（默认 `Applications/System`）。 |
| `--maintainer:<text>` | `Zongsoft` | 软件包维护者。 |
| `--manufacturer:<text>` | `Zongsoft` | 软件生产厂家；未指定、null 或空字符串使用默认值，纯空白不触发默认值。 |

### 扩展功能

| 选项 | 默认值 | 说明 |
| --- | --- | --- |
| `--web:<hoster[:filepath]>` | 空 | 生成 Web 托管器配置；当前支持 `nginx`，默认读取 `source/web.profile`。见 [Web 托管配置](#web-托管配置)。 |
| `--migration:<name>` | 空 | 收录升迁产物的输入名称，可带目录。见[升迁产物集成](#升迁产物集成)。 |
| `--installing` 等 | 自动生成 | 生命周期钩子及前置/后置片段，见[生命周期脚本](#生命周期脚本)。 |

### 包依赖与关系

`--dependencies:<list>` 在 `tar`、`deb` 和 `rpm` 中统一使用 `name[:range]` 语法。范围采用 [NuGet 区间表示法](https://learn.microsoft.com/zh-cn/nuget/concepts/package-versioning#version-ranges)，另外支持将 `[10.0,)` 简写为 `[10.0)`。

| 输入 | 要求的版本 |
| --- | --- |
| `runtime` 或 `runtime:(,)` | 不限版本 |
| `runtime:10.0`、`runtime:[10.0,)` 或 `runtime:[10.0)` | 大于等于 10.0 |
| `runtime:[10.0]` | 等于 10.0 |
| `runtime:(10.0,)` | 大于 10.0 |
| `runtime:(,11.0]` | 小于等于 11.0 |
| `runtime:(,11.0)` | 小于 11.0 |
| `runtime:[10.0,11.0)` | 大于等于 10.0、小于 11.0 |
| `runtime:(10.0,11.0]` | 大于 10.0、小于等于 11.0 |
| `runtime:[10.0,11.0]` / `runtime:(10.0,11.0)` | 两端均包含 / 均不包含 |

**区间外**的逗号或分号分隔各组必须满足的依赖；组内以 `|` 表示满足任意一个即可。整个值应加引号：

```text
--dependencies:"aspnetcore-runtime-10.0:[10.0,11.0);openssl:[3.0) | libressl:[4.0)"
```

Tar 将校验后的输入写入 PAX 全局属性 `Dependencies`，各组以 `; ` 连接，保留区间和替代项；安装脚本不检查或安装依赖。Debian 写入 `Depends`，RPM 写入 `Requires`。对于 `runtime:[10.0,11.0) | alternative:[9.0)`，Debian 输出 `runtime (>= 10.0) | alternative (>= 9.0), runtime (<< 11.0) | alternative (>= 9.0)`；RPM 输出 `((runtime >= 10.0 with runtime < 11.0) or alternative >= 9.0)`。RPM 的替代依赖需要 RPM 4.13+，使用 `with` 的双边区间需要 RPM 4.14+。单组依赖若在 Debian 中展开超过 1024 个关系组，会明确报错。

统一的是区间表示法。版本端点保留原文，按目标包管理器的原生规则比较；打包器不会按 NuGet 版本规则归一化、重排或比较端点。Debian 的虚拟包上下界可能由不同提供者分别满足；RPM 的 `with` 要求同一个包同时满足上下界。不同发行版的包名不会自动映射。Debian 的 `libc6:any`、RPM 的 `pkgconfig(openssl)` 等原生名称仍受各自格式约束；`:[`、`:(` 或冒号后以数字开头的裸版本引出范围。字母开头的原生版本请使用括号形式。

`10.*` 等浮动版本、错误区间、空替代项均会使制包失败。重复约束按原样保留；未指定或空依赖列表不写入应用依赖。打包器只写声明，不下载或内嵌依赖，安装环境需有可用的软件源。以下其他关系选项继续使用原生语法。

#### Debian 关系选项

| 选项 | control 字段 |
| --- | --- |
| `--provides:<list>` | Provides |
| `--replaces:<list>` | Replaces |
| `--breaks:<list>` | Breaks |
| `--conflicts:<list>` | Conflicts |
| `--recommends:<list>` | Recommends |
| `--suggests:<list>` | Suggests |

- 版本关系必须放在括号内，例如 `zongsoft.daemon (>= 1.0.0)`；支持的运算符为 `<<`、`<=`、`=`、`>=`、`>>`。
- Recommends、Suggests 支持以 `|` 表示替代项（满足其一即可）；Provides 的版本关系只接受 `=`。Depends 由上面的统一区间语法生成。
- 多个条目用逗号或分号分隔，整个选项应加引号。非法关系及换行会使制包失败。

#### RPM 关系选项

| 选项 | 说明 |
| --- | --- |
| `--provides:<list>` | RPM `Provides` 条目。 |
| `--conflicts:<list>` | RPM `Conflicts` 条目。 |

RPM 的 Provides、Conflicts 条目支持 `name`、`name = version`、`name >= version`、`name <= version`、`name > version`、`name < version` 或 `name(>= version)`。Requires 由上面的统一区间语法生成。

### 选项值约定

- **布尔值**：`--overwrite` 和 `--writeback` 省略开关值时均表示 `true`。可显式指定 `true/false`、`1/0`、`yes/no`、`on/off`、`enable/disable` 或 `enabled/disabled`。
- **枚举值**：沿用 [Zongsoft.Core](https://github.com/Zongsoft/framework/tree/main/Zongsoft.Core) 的[转换规则](https://github.com/Zongsoft/framework/blob/main/Zongsoft.Core/src/Common/Convert.cs)，不额外检查枚举成员是否已定义，请提供有效枚举项。
- **输出冲突**：在制包前和提交前各检查一次；生成失败时旧产物保留。

### 常见示例

打包纯前端 `dist` 目录，在前端项目根目录执行：

```bash
dotnet-pack tar \
  --name:example.frontend \
  --version:1.0.0 \
  --platform:linux \
  --source:./dist \
  --output:../packages \
  --daemon:none
```

省略位置参数会包含整个 `dist` 目录；`--daemon:none` 关闭服务生成。可将 `tar` 替换为 `deb` 或 `rpm`。

生成便携式 tarball：

```bash
dotnet-pack tar \
  --name:Zongsoft.Hosting.Web \
  --title:Zongsoft.Web \
  --daemon:zongsoft.web \
  --version:1.0.0 \
  --platform:linux \
  --architecture:x64 \
  --framework:net10.0 \
  --output:.packages \
  ../../mime \
  appsettings.json \
  "web*.config" \
  "web*.option" \
  wwwroot \
  plugins \
  bin/Release/net10.0:~
```

生成带依赖元数据的 RPM 安装包：

```bash
dotnet-pack rpm \
  --name:Zongsoft.Hosting.Web \
  --title:Zongsoft.Web \
  --daemon:zongsoft.web \
  --version:1.0.0 \
  --platform:linux \
  --architecture:x64 \
  --framework:net10.0 \
  --output:.packages \
  --license:MIT \
  --dependencies:"aspnetcore-runtime-10.0:[10.0)" \
  --provides:"zongsoft.web = 1.0.0" \
  ../../mime \
  appsettings.json \
  "web*.config" \
  "web*.option" \
  wwwroot \
  plugins \
  bin/Release/net10.0:~
```

生成带 Nginx 配置的 Debian 安装包（详见 [Web 托管配置](#web-托管配置)）：

```bash
dotnet-pack deb \
  --name:Zongsoft.Hosting.Web \
  --title:Zongsoft.Web \
  --daemon:zongsoft.web \
  --version:1.0.0 \
  --platform:linux \
  --architecture:x64 \
  --framework:net10.0 \
  --output:.packages \
  --category:utils \
  --web:nginx \
  --exclude:*.profile \
  ../../mime \
  appsettings.json \
  "web*.config" \
  "web*.option" \
  wwwroot \
  plugins \
  bin/Release/net10.0:~
```

禁用 systemd 服务，只打包文件：

```bash
dotnet-pack tar \
  --name:zongsoft.hosting.web \
  --daemon:none \
  --version:1.0.0 \
  --platform:linux \
  --framework:net10.0 \
  --output:.packages \
  ../../mime \
  appsettings.json \
  "web*.config" \
  "web*.option" \
  wwwroot \
  plugins \
  bin/Release/net10.0:~
```

## 应用身份与版本文件

打包器只检查 `--source` 直属文件：优先用 [Zongsoft.Core](https://github.com/Zongsoft/framework/tree/main/Zongsoft.Core) 的 [`ApplicationManifest`](https://github.com/Zongsoft/framework/blob/main/Zongsoft.Core/src/Services/ApplicationManifest.cs) 读取 `.edition`，仅不存在时才用 [`ApplicationIdentifier`](https://github.com/Zongsoft/framework/blob/main/Zongsoft.Core/src/Services/ApplicationIdentifier.cs) 读取 `.version`。所选文件损坏、不可读或路径被目录占位时直接失败，不回退，也不搜索父子目录。

### 源清单格式

单版本 `.edition` 可写为 `Zongsoft.Hosting.Web@1.0.0`。具名 Edition 清单可以在首行指定当前发行版：

```ini
Zongsoft.Hosting.Web=Enterprise

[Community]
1.0.0

[Enterprise]
2.0.0
```

单版本与具名 Edition 格式不能混用。省略 `=Enterprise` 表示未设置 [`Editions.Current`](https://github.com/Zongsoft/framework/blob/main/Zongsoft.Core/src/Services/ApplicationManifest.cs)。回退标识可写为 `Zongsoft.Hosting.Web-Community@1.0.0`。

### 身份合并规则

| 身份 | 规则 |
| --- | --- |
| 名称 | `--name` 未指定或为空白时使用源名称；显式名称须忽略大小写一致，保留源文件拼写。 |
| 清单中的 Edition | 显式非空 `--edition` 须在清单中存在，忽略大小写匹配并保留文件拼写；否则依次使用 Current、唯一 Edition。多个 Edition 且无 Current 时要求明确选择；无具名 Edition 时使用顶层版本。 |
| 标识中的 Edition | 显式非空 `--edition` 可以替换或补充标识中的 Edition；否则使用文件自带 Edition。 |
| 版本号 | `--version` 覆盖所选版本，最终版本必须非零。 |

两种文件均不存在时必须提供有效 `--name`、`--version`。身份只来自源文件和显式身份选项；选项可引用环境或 `.env` 变量。先固定 source 再读取身份，最终身份用于输出、载荷、脚本和升迁产物匹配。

### 包内版本文件

安装根 `.version` 始终由最终名称、Edition 和版本通过 [`ApplicationIdentifier.Save(Stream)`](https://github.com/Zongsoft/framework/blob/main/Zongsoft.Core/src/Services/ApplicationIdentifier.cs) 生成：UTF-8 无 BOM、权限 `0644`。它会替换同一目标的旧文件（包括绝对别名），不受排除规则影响。请勿将目录或子项映射到 `.version`，也不要让普通文件占用安装根或它的上级目录。

源直属 `.edition` 不作为载荷入包，即使显式选择或通过别名改名也会排除；指向安装根 `.edition` 的其他条目同样排除。其他子目录文件沿用普通载荷规则。

### 源目录的清单文件或版本标识文件回写

Packager 默认不创建或改写源目录的 `.edition` 和 `.version`，方便多个 CI 任务共享同一份构建产物。下面的命令从 `./dist` 制包，将归档和安装脚本写入同级的 `./packages`。包内的 `.version` 记录版本 `2.0.0`。

```sh
dotnet-pack tar --source:./dist --output:../packages \
  --platform:linux --name:example --version:2.0.0 --daemon:none
```

`tar`、`deb` 和 `rpm` 都支持此选项。关闭回写后仍会读取源版本文件、校验应用身份并选择发行版。`--overwrite` 单独控制是否覆盖已有安装包和脚本。

输出目录仍可设为源目录或其子目录，相对路径以 `--source` 为基准。若源目录以只读方式挂载，请将 `--output` 和系统临时目录设在源目录之外的可写位置。Windows 路径建议使用 `/`，避免模板求值时将反斜杠识别为转义符。

如需保留原有的自动回写行为，请在脚本中显式传入 `--writeback=true`。单独指定 `--writeback` 也会开启回写。`--overwrite` 和 `--writeback` 在变量展开后校验，空字符串或无效布尔值会在生成产物前报错。开启回写后，制包成功时按下表保存。

| 制包前的文件状态 | 成功后的保存行为 |
| --- | --- |
| 存在 `.edition`，无论是否有 `.version` | `.edition` 和 `.version` 都被改写；缺失的 `.version` 会创建。 |
| 只有 `.version` | 只更新单行标识 `.version`。 |
| 两者均无 | 成组创建 `.edition`、`.version`。 |

清单只更新所选 Edition 的版本号，并将最终具名 Edition 设为 Current；其他 Edition 的名称、版本和顺序保留，注释及空行遵循 [Zongsoft.Core](https://github.com/Zongsoft/framework/tree/main/Zongsoft.Core) 保存规则。清单使用 UTF-8 无 BOM、CRLF；标识采用 [Zongsoft.Core](https://github.com/Zongsoft/framework/tree/main/Zongsoft.Core) 序列化。末尾可以有或没有 LF、CRLF 换行，不影响标识解析。

启用回写时，Packager 在所有产物生成成功后才保存源文件。单文件原子保存，双文件创建或回写成组提交并在失败时回滚；两者均无时不覆盖并发创建的文件。解析、校验或制包失败不更新源文件；保存失败保留已生成包，报告源文件路径和包路径，命令返回错误。

## 打包项

打包项是最终写入包载荷的文件，通过命令的位置参数指定。

### 选择载荷

**全部打包**：不提供位置参数时，递归包含 `--source` 下的所有文件：

```bash
dotnet-pack deb \
  --name:Zongsoft.Hosting.Web \
  --title:Zongsoft.Web \
  --daemon:zongsoft.web \
  --version:1.0.0 \
  --platform:linux \
  --framework:net10.0 \
  --source:bin/Release/net10.0 \
  --output:../../../.packages
```

**显式选择**：提供位置参数时，只包含所列文件或目录。以下示例与宿主 [pack.cmd](https://github.com/Zongsoft/hosting/blob/main/pack.cmd) 相同，选择 MIME 定义、应用设置、宿主配置、静态文件、插件，并用目录别名 `~` 把编译输出放到安装根目录：

```bash
dotnet-pack deb \
  --name:Zongsoft.Hosting.Web \
  --title:Zongsoft.Web \
  --daemon:zongsoft.web \
  --version:1.0.0 \
  --platform:linux \
  --framework:net10.0 \
  --output:.packages \
  --exclude:"**/logs/;bin/Release/net10.0/*.staticwebassets.*" \
  ../../mime \
  appsettings.json \
  "web*.config" \
  "web*.option" \
  wwwroot \
  plugins \
  bin/Release/net10.0:~
```

### 目标别名

每个条目都可在最后一个冒号后指定目标别名，即它在包内的相对位置。以下示例使用 hosting 仓库中已有的文件演示别名，并禁用服务生成：

```bash
dotnet-pack deb \
  --name:zongsoft.hosting.web \
  --daemon:none \
  --version:1.0.0 \
  --platform:linux \
  --framework:net10.0 \
  --output:.packages \
  ../README.md:docs/hosting-web.md \
  ../../zongsoft-logo.png:assets/logo.png \
  web.profile:docs/web.profile
```

以 `/` 或 `\` 开头的别名是 **根路径条目**，会安装到系统绝对路径：

| 格式 | 根路径条目的处理 |
| --- | --- |
| `.deb` | 安装到对应根路径；`/etc/` 下的条目写入 `conffiles`。 |
| `.rpm` | 安装到对应根路径；`/etc/` 下的条目标记为配置文件。 |
| `.tar.gz` | 存放在包内 `.root/` 下，由 `install.sh` 复制到根路径。 |

### 排除文件

`--exclude` 在加载打包项时跳过匹配的文件。模式相对 `--source`，统一使用 `/` 作为分隔符，支持 `*`、`?`、`**`，多个模式用逗号或分号分隔：

```bash
dotnet-pack deb \
  --name:Zongsoft.Hosting.Web \
  --title:Zongsoft.Web \
  --daemon:zongsoft.web \
  --version:1.0.0 \
  --platform:linux \
  --framework:net10.0 \
  --output:.packages \
  --exclude:"**/logs/;bin/Release/net10.0/*.staticwebassets.*" \
  ../../mime \
  appsettings.json \
  "web*.config" \
  "web*.option" \
  wwwroot \
  plugins \
  bin/Release/net10.0:~
```

### 路径与匹配规则

- **相对路径** 基于 `--source` 解析；也允许 `--source` 之外的绝对路径，未指定别名时只使用文件名。
- **目录** 会递归包含。目录自身也入包，保留空目录与源权限（Windows 默认为 `0755`）；合成的父目录为 `0755`。
- **通配**：任一路径段支持 `*`、`?`；独立段 `**` 匹配零层或多层目录。每个参数的匹配结果按相对固定前缀的路径 Ordinal 排序，参数之间保持书写顺序。Windows 匹配忽略大小写，Unix 区分大小写。
- **安装目标** 按 Linux 路径区分大小写。`--install-path` 使用绝对路径。安装目录和别名中的重复 `/` 与 `.` 路径段会合并，`..` 会被拒绝。例如 `app:bin//./server` 安装为 `bin/server`。本地源文件仍可用 `../app` 引用。
- **目标冲突** 按规范化后的路径判断。文件和目录冲突时制包失败。多个文件指定同一别名时，保留首个文件并报告冲突。
- tar 归档顶层的 `install.sh`、`uninstall.sh` 和 `.root` 由工具保留。相对目标和落入安装根的绝对别名都不能占用这些名称或其子路径。安装到系统目录的文件请使用 `/etc/demo/settings.json` 这样的绝对路径别名。
- **符号链接**：源链接保留逻辑名称并读取目标内容；目录载荷中的嵌套目录链接会被跳过。本地搜索及链接规则详见[实现说明](docs/implementation.zh-Hans.md#本地搜索与源链接)。

### 文件权限

| 制包主机 | 初始文件权限 |
| --- | --- |
| Unix 类系统 | 沿用源文件的读、写、执行权限。若这些权限位全为零，则使用下方的 Windows 规则。 |
| Windows | `.sh`、`.dll`、`.exe` 和无扩展名文件为 `0755`，其他文件为 `0644`。 |

生成的服务和已有的 `.service` 使用相同的权限规则。如果主服务的 `ExecStart` 通过路径直接启动包内程序，Packager 按所有者、组和其他用户各自的读取权限补充执行权限。例如 `0644` 变为 `0755`，`0640` 变为 `0750`。该规则适用于 tar、deb 和 rpm。

Linux 安装包内直接启动的程序必须是有可执行入口的 ELF，或以 `#!` 和解释器绝对路径开头的脚本。请使用 LF 结束首行。普通文本、空文件或以 CRLF 结束的解释器声明会导致制包失败。

只有命令首项指向的安装条目会调整权限。源文件、同源文件的其他别名和参数文件保持原有权限。例如 `ExecStart=/opt/zongsoft/server/bin/worker --config settings.json` 只调整 `worker`。使用 `ExecStart=python app.py` 时，Packager 不会给 `app.py` 增加执行权限。

## systemd 服务

tar、deb 和 rpm 共用服务定义，默认生命周期脚本负责注册、启用和移除服务。

### 服务来源

- `--daemon:<名称>` 指定服务标识。省略时使用最终应用名称（`Package.Name`）的小写形式，不附加 Edition。原生程序和服务可以同名。
- `--daemon:units/server.service` 选择现有文件，路径相对于 `--source`。打包整个源目录时，该文件只在安装根收录一份，文件名为 `server.service`。使用 `--daemon:none`、`--daemon:disable` 或 `--daemon:disabled` 可关闭服务。这两种情况都不能同时指定 `--daemon-command` 或 `--daemon-directory`。
- 生成服务时，显式命令优先。省略命令才会自动查找 .NET 宿主。生成的 `<标识>.service` 位于安装根，若目标已被载荷占用，制包失败。生成的服务会在工作目录下创建 `logs` 目录，请勿在此放置同名文件。

### 指定启动命令

以下示例将 `hosting` 中的 Spring Boot 可执行 JAR 安装为 `bin/server.jar`。应用名 `zongsoft.server` 对应默认安装根 `/opt/zongsoft/server`，主服务为 `backend@worker.service`。

```bash
dotnet-pack tar \
  --source:./hosting --output:../packages --platform:linux \
  --name:zongsoft.server --version:1.0.0 --daemon:backend@worker \
  --runtime:java@21 "--libraries:zlib;openssl@3" \
  --daemon-directory:bin --daemon-command:"java -jar ./server.jar" \
  build/server.jar:bin/server.jar
```

```ini
WorkingDirectory=/opt/zongsoft/server/bin
ExecStart=java -jar /opt/zongsoft/server/bin/server.jar
```

| 应用 | `--daemon-command` 的值 |
| --- | --- |
| Java | `java -jar ./server.jar` |
| Node.js | `node ./server.mjs` |
| Python 文件或模块 | `python3 -u ./server.py` 或 `python3 -m server` |
| Python 解释器选项 | `python --check-hash-based-pycs always app.py`（[选项值](https://docs.python.org/3/using/cmdline.html#cmdoption-check-hash-based-pycs) 可为 `default`、`always` 或 `never`，入口为 `app.py`） |
| Go、Rust、C/C++ 等原生程序 | `./server` |
| .NET | `dotnet ./Server.dll` |

`--daemon-directory` 指向安装根或其子目录。子目录须由打包的目录或文件形成。独立的 `./文件` 以工作目录为基准，按别名和排除规则生效后的安装路径校验并展开。安装根内的绝对可执行路径也要存在于包内。程序的[文件权限](#文件权限)按最终安装路径确定。`server.mjs`、`--config=./settings.json` 等普通参数原样保留。

`--daemon-command` 只支持单条前台启动命令，参数用空格分隔。程序可以写成命令名 `java`、绝对路径 `/usr/bin/node` 或包内文件 `./server`。工具按程序文件名识别 `sh`、`bash` 等 Shell。`publish`、`refresh`、`finish` 都是合法的程序名。命令不支持 Shell 程序、`.sh` 入口、独立的 `..` 或 `../文件`、管道、重定向、命令连接符、内嵌引号、反斜杠以及求值后残留的 `$`、`%`。

Packager 原样收录指定的 `.service` 文件。其 `[Service]` 段必须包含唯一的 `WorkingDirectory` 和前台 `ExecStart`，工作目录须位于安装根内。其他服务文件可作为普通载荷收录。

主服务文件可以带 UTF-8 BOM。Packager 将工作目录和启动参数写入 `.application`，用户、用户组、环境变量和停止信号保留在服务文件中。若同一安装包还要用于 Containerizer，请使用静态运行身份和直接声明的 `Environment=`。`DynamicUser=yes` 或 `EnvironmentFile=` 可随已有服务交付，但会导致容器规划失败。

Packager 使用同一份内容校验和打包主服务、参与框架校验的 `runtimeconfig.json` 以及生成 `.application` 时检查的入口文件。工具读取并固定文件后，再替换源文件不会影响本次制包。要包含新内容，请重新制包。其他载荷文件请在制包完成前保持不变。

依据 [systemd.service](https://www.freedesktop.org/software/systemd/man/latest/systemd.service.html)，已有服务的 `ExecStart` 首项必须是绝对路径或不含 `/` 的程序名。即使设置了 `WorkingDirectory=/opt/zongsoft/server/bin`，也应写 `ExecStart=/opt/zongsoft/server/bin/worker --start`，不能写 `ExecStart=./worker --start`。生成服务时可用 `--daemon-command:"./worker --start"`，Packager 会按工作目录展开程序路径。已有服务中 `python ./app.py` 的脚本参数可以保留相对路径。

程序和明确的文件入口都不能指向安装根或目录。请写 `java -jar api.jar`，不要在文件名后加 `/` 或 `/.`。交给 Containerizer 的主服务应以前台方式持续运行，请避免 `Type=oneshot` 和 `Type=forking`。

程序路径不能以 `/` 或 `/.` 结尾。主服务需要可启动的名称，例如 `worker.service` 或 `worker@east.service`。未指定实例的 `worker@.service` 只能作为辅助文件交付。已有服务的行末反斜杠会接续下一行，请勿将 `ExecStart` 写在其他指令的续行上。

通过 `dotnet` 启动 .NET 或 ASP.NET Core 服务时，使用 `dotnet ./Server.dll` 或 `dotnet exec ./Server.dll`。程序集前只允许可选的 `exec`。例如 `dotnet exec --runtimeconfig other.json Server.dll` 会被拒绝。请把框架要求写入程序集旁的 `Server.runtimeconfig.json`，把应用参数放在 DLL 后面，例如 `dotnet exec ./Server.dll --mode worker`。生成服务和已有 `.service` 都遵守此规则。

直接启动 .NET apphost 时，请将宿主及其绑定的主 DLL 一起打包。已识别的 `#!` 脚本即使带有同名 `.runtimeconfig.json` 也无需提供 DLL。例如将宿主 `worker` 改名为 `launcher` 后，仍须保留原有的 `worker.dll`。声明内置 `dotnet` 或 `aspnet` 时还须带上 `worker.runtimeconfig.json`。单文件发布已内嵌程序集，可使用 `--runtime:provided`，并确保部署环境具备所需运行时。

选择内置共享框架时，请排除主 DLL 旁的 `worker.runtimeconfig.dev.json`，并检查 `.runtimeconfig.json` 中的 `framework` 或 `frameworks` 没有与 `includedFrameworks` 混用。

无论是否声明 `--runtime`，请将命令指向的安装目录内的 DLL、JAR 或脚本一起打包。已有和生成的服务遵守同一规则。例如 `node api.js` 会按 `WorkingDirectory` 查找 `api.js`，缺少文件会导致制包失败。自备环境可提供安装根之外的文件。`python -m` 的模块由目标环境解析。

如果已有服务写的是 `ExecStart=launcher`，请在 `Environment=PATH=/opt/zongsoft/server/bin:/usr/bin` 中包含安装程序的目录，或直接使用绝对路径。Packager 按搜索顺序检查第一个匹配的包内程序并补充执行权限。仅设置工作目录不会把它加入搜索路径。 搜索时跳过包中已知的同名目录。

内置 .NET 运行时接受带或不带 UTF-8 BOM 的配置。省略 `rollForward` 或指定 `Minor`、`LatestPatch` 时，允许在相同主次版本上使用较新补丁。`Disable` 要求补丁完全匹配。其他策略见[应用交接契约](docs/application-contract.zh-Hans.md#net-宿主命令)。 主服务中的 `DOTNET_ROLL_FORWARD` 可由容器清单覆盖，Containerizer 按最终生效的值检查补丁要求。

显式命令使用 `SIGTERM`，写入 `--daemon-environments` 指定的环境变量。

### 运行时与原生运行库要求

存在生成或指定的主服务时，Packager 在安装根写入 [`.application`](docs/application-contract.zh-Hans.md)。该路径始终保留。无服务的包省略此文件，指定 `--runtime` 或 `--libraries` 会报错。

`--runtime` 和 `--libraries` 与 Containerizer 清单使用相同的名称和别名，不区分大小写。Packager 将 `--runtime:Py` 和 `"--libraries:CPP;stdc++"` 写为 `"runtime": "python"` 和 `"libraries": ["libstdc++"]`。别名仅用于声明，启动命令仍须使用实际程序名，例如 `python3 -m worker`。

- 运行时支持 `java`（`jre`）、`nodejs`（`node`）、`python`（`py`、`python3`）、`dotnet`（`net`）和 `aspnetcore`（`aspnet`），均可省略版本。Java、Node.js 和 Python 的一段或两段版本约束版本线，三段或四段要求完整匹配。例如 `java@21.0.13` 不接受 `21.0.13.1`。.NET 可填写入口框架的主次版本或声明的最低补丁版本。应用或底图自带运行时可写 `provided`，不能附加版本。
- 原生运行库支持 `glibc`、`libgcc`、`libstdc++`（`cpp`、`stdc++`）、`libatomic`、`libunwind`、`openssl`、`zlib`、`zstd` 和 `icu`。没有外部要求的静态程序可同时省略两个选项。
- Packager 离线检查安装后的入口与显式要求。运行时和原生库由目标主机提供，发行版软件包关系另用 `--dependencies` 声明。交给 [Containerizer](../containerizer/README.zh-Hans.md) 时，在应用节显式选择运行时。上例填写 `runtime=java` 会选择 21 系列，`libraries=libgcc` 会在包的要求上追加运行库。

声明 `--runtime:java` 或 `--runtime:jre` 时，主服务须用 `java [选项] -jar 文件.jar [应用参数]` 启动。已有服务和生成服务都可以写 `java -Xmx256m -jar server.jar --port 8080`。请把可执行 JAR 放入安装包。`java com.example.Main -jar server.jar` 启动的是主类，后面的 `-jar` 属于应用参数，无法通过制包校验。详见 [Java 启动选项](docs/application-contract.zh-Hans.md#java-entry)。

### 定位 .NET 宿主

省略 `--daemon-command` 时，按以下顺序查找宿主程序集。

1. `<source>/<name>.dll`
2. `<source>` 下唯一的 `.exe`，转换为同名 `.dll`
3. `<source>/bin/<compilation>/<framework>/<name>.dll`
4. `<source>/bin/<compilation>/<framework>` 下唯一的 `.exe`，转换为同名 `.dll`

未提供有效的 `framework` 或 `compilation` 时跳过第 3、4 步。找不到宿主时提示定位失败并继续打包，不生成服务。带升迁产物的包须能定位宿主、显式指定启动命令、提供已有服务文件或使用 `--daemon:none`。

Packager 按别名和排除规则生效后的 DLL 安装路径生成启动命令。`--daemon-directory` 只改变工作目录。例如安装根为 `/opt/zongsoft/server`，指定 `--daemon-directory:bin` 和 `example.dll:bin/example.dll` 时，启动命令为 `dotnet /opt/zongsoft/server/bin/example.dll`。依赖共享框架的容器应用还应将配套的 `example.runtimeconfig.json` 安装到 DLL 所在目录。

一旦识别出候选宿主，DLL 必须存在，并且在安装根内只能有一个 DLL 目标。需要安装多份时，请用 `--daemon-command` 明确选择。自动生成的 .NET 服务保留 `SIGINT` 和 `DOTNET_NOLOGO=true`。以下示例展示生成的启动命令。

```ini
ExecStart=dotnet /opt/zongsoft/hosting/web/Zongsoft.Hosting.Web.dll
```

### 监听地址

应用从运行配置读取监听地址，HTTPS 证书也由应用配置。打包保留应用启动参数。通过配置中的处理指令提供绑定声明，详见 [应用网络绑定](#application-bindings)。

### 服务环境变量

生成服务时，变量名只允许 ASCII 字母、数字和下划线，不能以数字开头。值不能含控制字符或首尾空白。Packager 自动处理引号和转义。例如 `LABEL=two words` 会生成 `Environment="LABEL=two words"`。每个变量单独占一行。

指定已有 `.service` 时，Packager 原样收录文件。交给 Containerizer 制作时，请遵循[安装包服务环境变量](../containerizer/README.zh-Hans.md#安装包服务环境变量)的规则。

`--daemon-environments` 列出的变量值会写入生成服务的 `Environment=`。Web 宿主的 [pack.cmd](https://github.com/Zongsoft/hosting/blob/main/pack.cmd) 用它写入 `Environment`、`DOTNET_ENVIRONMENT` 和 `ASPNETCORE_ENVIRONMENT`。下面的 Bash 示例显式指定框架；根脚本接受显式覆盖或从变量来源读取框架：

```bash
dotnet-pack deb \
  --name:Zongsoft.Hosting.Web \
  --title:Zongsoft.Web \
  --daemon:zongsoft.web \
  --version:1.0.0 \
  --platform:linux \
  --framework:net10.0 \
  --output:.packages \
  --daemon-environments:Environment,DOTNET_ENVIRONMENT,ASPNETCORE_ENVIRONMENT \
  --Environment:Production \
  --DOTNET_ENVIRONMENT:Production \
  --ASPNETCORE_ENVIRONMENT:Production \
  ../../mime \
  appsettings.json \
  "web*.config" \
  "web*.option" \
  wwwroot \
  plugins \
  bin/Release/net10.0:~
```

变量值可来自额外的命令选项（如上例）、环境变量或 `.env` 文件，见[变量](#变量)。

## 生命周期脚本

生命周期脚本在目标主机安装和卸载时执行。

### 主钩子

| 阶段 | 之前 | 之后 |
| --- | --- | --- |
| 安装 | `--installing:<文本或文件>` | `--installed:<文本或文件>` |
| 卸载/移除 | `--uninstalling:<文本或文件>` | `--uninstalled:<文本或文件>` |

主钩子可以是源目录相对文件路径、绝对文件路径或内联脚本文本，取值规则见[文本来源](#文本来源)。

### 前置与后置片段

每个主钩子都可追加基于文件的前置和后置脚本片段，默认均为空：

| 主钩子 | 前置文件选项 | 后置文件选项 |
| --- | --- | --- |
| `--installing` | `--preinstalling:<路径列表>` | `--postinstalling:<路径列表>` |
| `--installed` | `--preinstalled:<路径列表>` | `--postinstalled:<路径列表>` |
| `--uninstalling` | `--preuninstalling:<路径列表>` | `--postuninstalling:<路径列表>` |
| `--uninstalled` | `--preuninstalled:<路径列表>` | `--postuninstalled:<路径列表>` |

多个路径以 `;` 或 `|` 分隔。前置/后置选项只接受文件列表，不接受内联文本或 `text:`。

### 默认脚本

未提供脚本时，工具会生成默认脚本。对带 systemd 服务的包，默认脚本会：

- 在安装和移除前停止服务；
- 创建或删除 `/etc/systemd/system/<service>` 符号链接，并重载 systemd；
- 安装后启用服务；
- 卸载后删除安装目录。

### 各格式的阶段差异

| 格式 | 卸载生命周期何时执行 |
| --- | --- |
| Debian | `prerm` 仅在 `remove` 或 `deconfigure` 时进入卸载生命周期；`postrm` 仅在 `remove` 或 `purge` 时执行卸载收尾。 |
| RPM | `%preun`/`%postun` 仅在最后一个已安装实例被删除（`$1=0`）时运行；仍有已安装实例时保留载荷。 |
| tar | 使用显式的 `install.sh`/`uninstall.sh`；生成的卸载器只删除解析后的 `TARGET` 路径。 |

> 🚨 注意：默认生命周期脚本可能停止或启用服务，并在卸载时删除应用安装目录。请先检查生成的脚本和目标路径，再在主机上执行。

### 文本来源

摘要、描述和四个主钩子共用同一套取值规则：

| 写法 | 解释 |
| --- | --- |
| `file:<路径>` | 明确读取文件（相对 source）。 |
| `text:<文本>` | 冒号后的字面文本原样保留。 |
| 无前缀 | 先展开打包变量：若是源目录下已有的文件则读取；多行内容视为文本；明显的缺失文件路径报错；其余视为文本。 |

文件内容直接使用，不展开变量，也不再作为路径解释。需要 Shell 表达式时，请放入文件或 `text:` 文本中。

## Web 托管配置

`--web:nginx[:filepath]` 读取 INI 格式的 `web.profile`（默认位于源目录），通过 [Zongsoft.Core](https://github.com/Zongsoft/framework/tree/main/Zongsoft.Core) 的 [Profile](https://github.com/Zongsoft/framework/blob/main/Zongsoft.Core/src/Configuration/Profiles/Profile.cs) 导入，生成安装根下的 `.web/nginx/<PackageName>.conf`。一个最小的 `web.profile` 示例：

```ini
[api]
host = api.example.com
bind!legacy = http://*,http://[::]
server = http://app:8069
```

省略 server 自动组合包内应用绑定；可用别名限制选择，或用完整 URL 指定远程目标。HTTP 与原生 gRPC 分开路由。站点设置应按实际环境调整。

静态前端使用 `root = file:/opt/example/www` 代替 `server`，目录为目标机器上的绝对路径。静态目标与代理目标整组继承、相互替换。子路径显式设置 `server` 可转发 API，其余路径由 Nginx 提供静态文件。静态路由默认使用 `index.html`，缺失文件返回 404。安装复用现有的 `--daemon:none` 和 Nginx 激活流程。

### 载荷与转换相互独立

`--web` 只负责转换，不决定输入 `*.profile` 文件是否入包，这仍由位置参数和 `--exclude` 控制。例如 `--exclude:*.profile` 排除输入文件，但不影响生成 Nginx 配置。

| `--web` 取值 | 行为 |
| --- | --- |
| 省略、空值或 `none` | 不生成 Web 配置 |
| `nginx` | 生成 Nginx 配置 |
| `iis` | 保留名称，尚未实现 |

### 安装时激活

| 场景 | 行为 |
| --- | --- |
| 裸机安装（默认） | 创建系统加载链接并校验配置；Nginx 运行中则重载，已停止则不启动。 |
| 容器构建 | 向安装进程传入 `HOSTER_WEB_ACTIVATION=0` 关闭激活，再从已知安装根收集 `.web/nginx/*.conf`。 |
| 普通卸载 | 删除 `.web`。 |

`HOSTER_WEB_ACTIVATION` 接受 `0`/`1` 及不区分大小写的 `false`/`true`，显式空值非法。关闭激活时仍会交付配置文件。

> 💡 提示：字段作用域、默认值与继承规则，路径匹配、证书、负载均衡、健康检查、原始设置、变量、容器构建等完整范例，以及主动检查和 Cookie 保持所需的模块与最低版本，见 [Web 配置指南](docs/web.zh-Hans.md)。

## 升迁产物集成

升迁（数据库、存储等的结构与数据变更）由独立的 [migrator 工具](../migrator/README.zh-Hans.md)预先制作。本打包工具只负责把已制作好的 **升迁归档** 和配套 **启动脚本** 收录进安装包：它不解析 `.migration`/`.ini`、SQL 或执行计划，也不携带原生执行器。

使用 `--migration:<名称或路径>` 启用。例如源目录为 `hosting/web/default/`、产物位于 `hosting/.migration/` 时，只需指定 `--migration:zongsoft`。不指定该选项或提供空值时，不启用升迁集成。

### 产物命名

打包器按本次安装包 **最终确定** 的 发行版 _(**E**dition)_、版本号 _(**V**ersion)_、平台和架构定位产物（包括从源目录的 `.edition` 清单文件或 `.version` 版本标识文件取得的值和默认的 x64）；无 发行版 _(**E**dition)_ 时省略对应部分。例如 enterprise、1.0.0、Linux x64 对应：

```text
zongsoft-enterprise(migrate)@1.0.0_linux-x64.tar.gz
zongsoft-enterprise(migrate)@1.0.0_linux-x64.sh
```

- 文件前缀为 `<name>[-<edition>](migrate)@<version>_<RID>`，名称原样使用，无 Edition 时省略 `-<edition>`；选项填写制作升迁时的 `--name`，不包含自动生成的 `(migrate)` 标记。
- 选项值中不要包含 发行版 _(**E**dition)_、版本号 _(**V**ersion)_、RID、扩展名、通配符或路径列表。
- 升迁名称可以不同于宿主名称，但 发行版 _(**E**dition)_、版本号 _(**V**ersion)_ 和 RID 必须匹配。
- RID 由目标平台和架构决定。例如同时指定 `--platform:Linux --architecture:Arm64 --runtime:jre@21` 时，Packager 查找文件主名以 `_linux-arm64` 结尾的升迁文件，并在 `.application` 中记录应用运行时 `java@21`。

### 查找位置

查找从最终的 `--source` 目录开始，而不是运行命令时的工作目录：

| 写法 | 查找范围 |
| --- | --- |
| 只写名称，如 `zongsoft` | 从源目录向父目录逐级查找直到文件系统根。每层先查目录本身，再查其直属 `.migration/`，然后才向上；不遍历其他子目录。 |
| 含 `/` 或 `\`，如 `./zongsoft` | 只查显式目录。相对路径基于 `--source`，绝对路径直接使用；`./zongsoft` 只查源目录。 |

匹配规则：

- 只有归档和脚本 **都不存在** 时才继续查找下一位置。
- 只找到其中一份时立即报错，并指出缺失配套文件的完整路径。
- 找到完整配套后立即校验归档元数据和 RID，校验失败不再继续查找。
- 两份文件必须来自同一目录，不会跨目录拼配，也不会替换成其他 发行版 _(**E**dition)_、版本号 _(**V**ersion)_ 或架构。
- 一直查到根目录仍未找到时，错误会列出预期文件名和已检查的目录（含各级 `.migration/`）。

### 打包与安装行为

- 两个文件原样放入安装根的 `.migration/`，打包时不展开归档。运行时升迁启动脚本将归档解压到独立临时目录，计划位于该目录根部，执行器及其依赖位于 `.library/`。脚本权限为 `0755`，归档为 `0600`。载荷与目标冲突时制包失败。
- 安装时，生成的钩子以 `/var/lib/<包名>/packager` 为状态目录运行 `apply`；升迁失败会阻止服务启动。
- systemd 的 `ExecStartPre` 运行 `check`，比较包的计划指纹与本地 `ready` 成功标记；它不读取数据库或桶的当前状态。
- 无 daemon 时仍会执行升迁；DESTDIR 暂存安装不执行生命周期钩子；卸载保留升迁状态、数据库和桶。
- Linux 主机所需的命令行工具和运行条件见 [Migrator 升迁指南](../migrator/README.zh-Hans.md)。

> 🚨 注意：安装包含升迁产物的软件包时会运行 `apply`，可能创建或修改数据库、用户、权限和 Amazon S3 桶。生产安装前请备份数据并在预发布环境验证。

## 变量

工具明确启用 Core 的变量回退：具名变量按当前命名空间、各级父命名空间、全局的顺序查询；每一级先按来源优先级查询全部来源，最后才允许命令选项已声明的默认值。无命名空间的引用仍写作 `${name}`，命中空值也停止回退。

选项值和打包项参数都可以引用变量，采用 Core 模板语法：

```text
${name}
${namespace:name}
```

变量名采用 ASCII 标识符；配置和命令选项忽略大小写，系统环境按平台规则查询（Windows 忽略大小写，Unix/Linux 区分大小写）；命名空间以点号分层。命令选项中的点号、连字符改为下划线后引用。系统环境通过 `Variables.Environments()` 实时读取，只提供默认命名空间，不改写名称或原始值。

### 查询顺序

全局变量按以下优先级查询，首个命中即生效（空值也终止查询）：

1. 显式命令选项，包括额外选项（如 `--Environment:Production`）
2. 源目录直属 `.env`（含 `#@import` 显式导入的文件）
3. 系统环境变量
4. 描述符默认值：仅在前三项全部未命中时由 Core 查询

所有变量（包括 `framework`）统一遵循首个命中生效：null、空字符串、false 和 0 都不会触发下层回退。只有未提供该值时才继续查找；需要有效值的业务操作负责校验并在无法继续时报告错误。

`.env` 的读取规则：

- 先用环境变量和选项解析并固定 `--source`，再加载 `.env`；`.env` 不能确定或重新指定 source，不搜索父目录、子目录或另一个调用目录。其他文件只通过 `#@import` 显式导入，路径相对于声明文件；后续同名声明覆盖此前声明。
- 使用 [`Profile.Load`](https://github.com/Zongsoft/framework/blob/main/Zongsoft.Core/src/Configuration/Profiles/Profile.cs) 读取，支持 INI 与 `#@import`。根级条目属于默认命名空间；章节层级以点号组成命名空间，条目名的点号和连字符改为下划线。例如 `[io rustfs]` 下的 `access_key=example` 生成 `io.rustfs:access_key`，根级 `environment=Development` 生成 `environment`。
- 缺失的文件跳过；读取或解析失败则终止制包。
- 每次调用的变量相互独立，不修改进程环境变量。

### 展开规则

- 变量按使用时递归展开：未使用的无效引用不阻止制包；用到的未知、循环或超过 64 层的引用会报错。
- 命令先保留原始选项文本。定位 `source` 后，显式提供的 `name`、`edition`、`version` 先展开，再用于源目录的 `.edition` 清单文件或 `.version` 版本标识文件校验及版本转换；`platform`、`architecture`、`overwrite` 和 `writeback` 也先展开再转换。
- `name`、`edition`、`version` 只由源目录的 `.edition` 清单文件或 `.version` 版本标识文件和显式身份选项决定，同名的环境变量或 `.env` 变量不能替代身份；但显式选项可以引用 `.env` 中的变量。尚未从源目录的 `.edition` 清单文件或 `.version` 版本标识文件获得的身份值不能用于定位该源目录。
- 最终身份以及解析后的 `source`、`output` 会覆盖变量集合中的同名值。
- `--migration` 必须显式启用。`--overwrite` 和 `--writeback` 均可从 `.env` 或环境变量读取，命令行优先。

可以传入字面量 `${APP_VERSION}` 由打包器展开（在 Bash 中须加单引号，避免 Shell 抢先解释），也可以直接让 Shell 展开：

```bash
export APP_NAME=Zongsoft.Hosting.Web
export APP_VERSION=1.0.0

dotnet-pack deb \
  --daemon:zongsoft.web \
  --name:"$APP_NAME" \
  --version:"$APP_VERSION" \
  --platform:linux \
  --architecture:x64 \
  --framework:net10.0 \
  --output:.packages \
  ../../mime \
  appsettings.json \
  "web*.config" \
  "web*.option" \
  wwwroot \
  plugins \
  bin/Release/net10.0:~
```

### 常用变量

| 变量 | 含义 |
| --- | --- |
| `name`、`version`、`edition` | 软件包身份及可选发行版名 |
| `platform`、`architecture` | 目标操作系统和处理器架构 |
| `runtime`、`libraries` | 应用声明的运行时及原生运行库要求（可选） |
| `framework`、`compilation` | 目标 .NET 框架和构建配置 |
| `source`、`output` | 规范化后的源目录和安装包输出目录 |

## 包格式

三种格式共享应用元数据和载荷，通过各格式的原生字段及扩展编码。字段映射及仍需保留的格式差异见[应用元数据](#应用元数据)：

| 格式 | 容器结构 | 安装方式 |
| --- | --- | --- |
| `.tar.gz` | gzip 压缩的 PAX tar，附带同名 `.sh` 安装入口 | 运行 `.sh` 或解压后运行 `install.sh` |
| `.deb` | `ar` 容器，含 `debian-binary`、`control.tar.gz`、`data.tar.gz` | 系统包管理器（如 `dpkg`） |
| `.rpm` | RPM lead/signature/header 元数据 + gzip 压缩的 `newc` cpio 载荷 | 系统包管理器（如 `rpm`） |

Debian/RPM 载荷使用自动清理的临时文件和流式摘要，不在内存中拼接整个包体，制包时需预留临时磁盘空间，实现见[载荷流与目录条目](docs/implementation.zh-Hans.md#载荷流与目录条目)。

安装前请先查看包内容。下文的文件清单和元数据查看命令都是只读操作，不会运行生命周期脚本。

### `.tar.gz`

tar 命令生成 `.tar.gz` 包及同名 `.sh` 安装脚本。tar 包包含应用文件、`.root/` 下的可选根路径条目，以及融合了生命周期脚本的可执行 `install.sh` 和 `uninstall.sh`。

归档通过 PAX 全局属性保存以下元数据。全部属性在归档改名后仍可读取，不增加安装文件或命令选项：

| 属性 | 含义 |
| --- | --- |
| `Packager` | 生成工具身份，值为 `Zongsoft.Tools.Packager@<assembly-version>`，独立于应用版本。 |
| `PackageName` | 最终应用名称加可选的 Edition 后缀，与主服务名独立。 |
| `PackageSize` | 载荷文件大小之和，单位为字节；包含生成的载荷和根路径文件，不含 tar 头及 `install.sh`/`uninstall.sh`，不表示文件系统实际占用。 |
| `Version` | 最终应用版本，与生成的 `.version` 一致。 |
| `Architecture` | `--architecture` 确定的目标 CPU 架构（默认为 `x64`），采用与文件名一致的小写值，如 `x64`、`arm64`、`x86` 或 `arm`。 |
| `Manufacturer` | 软件生产厂家；null 或空字符串时默认 `Zongsoft`，纯空白值保留。 |
| `Maintainer` | 包维护者，与 `Packager` 中的生成工具身份、`Manufacturer` 中的软件生产厂家分别保存。 |
| `Homepage` | 项目主页。 |
| `License` | 应用许可证表达式或名称。 |
| `Summary` | 摘要；为空时依次回退到标题、应用名。 |
| `Description` | 完整描述；为空时回退到有效摘要，通过下述文本转义保留 Unicode 和换行。 |
| `InstallPath` | 默认安装路径；支持安装时覆盖的场景仍按既有规则执行。 |
| `Dependencies` | 校验后的统一输入语法，各组以 `; ` 分隔，仅作声明。 |
| `Category` | 显式包分类，不套用 Debian 或 RPM 的默认分类。 |

可选值（`License`、`Homepage`、`Maintainer`、`InstallPath`、`Dependencies`、`Category`）为空白时省略；PackageSize 包含生成的 .bindings（空文档为 38 字节）。不写入 `BuildTime` 属性。

.NET PAX 写入器不接受属性值中的实际换行，因此 `Summary` 和 `Description` 将反斜杠、回车、换行分别转义为 `\\`、`\r`、`\n`；读取时应解码这些序列以还原原文。其他属性沿用普通文本表示。

检查内容：

```bash
tar -tzf ./.packages/Zongsoft.Hosting.Web@1.0.0-x64.tar.gz
```

> 🚨 注意：以下安装命令使用 `sudo` 执行生成的安装脚本，可能写入系统目录并管理服务。请先使用 `DESTDIR` 暂存安装，或在预发布主机验证。

| 操作 | 命令 |
| --- | --- |
| 一键安装 | `sudo sh ./.packages/Zongsoft.Hosting.Web@1.0.0-x64.sh` |
| 解压后安装 | `tar -xzf ./.packages/Zongsoft.Hosting.Web@1.0.0-x64.tar.gz && sudo ./install.sh` |
| 安装到暂存目录 | `DESTDIR=/tmp/stage ./install.sh` |
| 覆盖安装路径 | `sudo env INSTALL_PATH=/srv/zongsoft/web ./install.sh` |
| 卸载 | `cd /opt/zongsoft/hosting/web && sudo ./uninstall.sh` |

覆盖安装路径仅适用于未集成升迁产物的包；集成升迁产物时安装路径在制包时固定，如需调整请在打包时指定 `--install-path`。

### `.deb`

检查元数据和载荷：

```bash
dpkg-deb --info ./.packages/Zongsoft.Hosting.Web@1.0.0-x64.deb
dpkg-deb --contents ./.packages/Zongsoft.Hosting.Web@1.0.0-x64.deb
```

> 🚨 注意：`dpkg` 安装会以特权运行软件包生命周期脚本。请先检查脚本并在预发布主机验证。

```bash
sudo dpkg -i ./.packages/Zongsoft.Hosting.Web@1.0.0-x64.deb
```

`/etc/` 下的根路径条目会写入 Debian `conffiles` 元数据。

### `.rpm`

检查元数据、载荷和生命周期脚本：

```bash
rpm -qip ./.packages/Zongsoft.Hosting.Web@1.0.0-x64.rpm
rpm -qlp ./.packages/Zongsoft.Hosting.Web@1.0.0-x64.rpm
rpm -qp --scripts ./.packages/Zongsoft.Hosting.Web@1.0.0-x64.rpm
```

> 🚨 注意：`rpm` 安装会以特权运行软件包生命周期脚本。请先检查脚本并在预发布主机验证。

```bash
sudo rpm -Uvh ./.packages/Zongsoft.Hosting.Web@1.0.0-x64.rpm
```

`/etc/` 下的根路径条目会被标记为 RPM 配置文件。

### 应用元数据

`--homepage` 表示应用主页，`--manufacturer` 表示软件生产厂家，`--maintainer` 表示软件包维护者。变量 `homepage`、`manufacturer`、`maintainer` 按既有的默认值 → 环境变量 → 直属 `.env`（含显式导入） → 显式选项顺序加载。厂家值解析后为 null 或空字符串时使用 `Zongsoft`，纯空白不使用默认值。

| 应用字段 | tar.gz PAX 全局属性 | deb control 字段 | rpm 主 Header 标签 |
| --- | --- | --- | --- |
| 包名 | `PackageName` | `Package` | `NAME`（1000） |
| 应用版本 | `Version` | `Version` | `VERSION`（1001） |
| 生成工具身份 | `Packager` | `Packager`（自定义） | `RPMVERSION`（1064） |
| 载荷字节数 | `PackageSize` | `PackageSize`（自定义）；另有 KiB 单位的 `Installed-Size` | `SIZE`（1009）；超过 32 位范围时使用 `LONGSIZE`（5009） |
| CPU 架构 | `Architecture` | `Architecture` | `ARCH`（1022） |
| 生产厂家 | `Manufacturer` | `Manufacturer`（自定义） | `VENDOR`（1011） |
| 维护者 | `Maintainer` | `Maintainer` | `PACKAGER`（1015） |
| 主页 | `Homepage` | `Homepage` | `URL`（1020） |
| 许可证 | `License` | `License`（自定义） | `LICENSE`（1014） |
| 摘要 | `Summary` | `Description` 首行 | `SUMMARY`（1004） |
| 完整描述 | `Description` | `Description` 续行；没有续行时取首行 | `DESCRIPTION`（1005） |
| 默认安装路径 | `InstallPath` | `InstallPath`（自定义） | 应用字符串标签 `1000003`；保留旧 `DEFAULTPREFIX`（1056） |
| 依赖 | `Dependencies` | `Depends` | `REQUIRENAME` / `REQUIREFLAGS` / `REQUIREVERSION`（1049 / 1048 / 1050） |
| 分类 | `Category` | `Section` | `GROUP`（1016） |

三格式的摘要都按 `Summary`、`Title`、应用名顺序选择首个非空白值；描述为空白时回退到该摘要。Debian 写入单行摘要，并在完整描述与摘要不同时写入独立的长描述；多行摘要合并为单行。长描述将换行统一为 LF，保留内部缩进，空行写为 ` .`。Tar 使用前述转义，RPM 保留原始文本。

架构名称遵循目标格式，例如 `x64` / `amd64` / `x86_64`，以及 `arm64` / `arm64` / `aarch64`。`PackageSize` 始终表示载荷文件字节数，不表示压缩包大小或文件系统占用。Debian 保留原生 `Installed-Size` 估计值，向上取整为 KiB 且最小为 1；额外的字节字段避免精度损失，包含生成的 .bindings 文件。RPM 大小查询应使用 `%{LONGSIZE}`，它也能读取使用 32 位 `SIZE` 标签的包。

三格式均省略空白许可证和主页。Debian 必须提供 `Maintainer`，空白时使用 `Unknown`；tar 与 RPM 省略空白维护者。分类为空白时 tar 省略，Debian 使用 `utils`，RPM 使用 `Applications/System`。这些默认值及 Debian 的空白规范化属于格式差异。

依赖在各格式中以原生语法表达相同输入约束；RPM 还会记录 `rpmlib(...)` 包管理器能力依赖。Tar 的依赖仅作声明，没有依赖求解器。原生 `Provides`/`Conflicts` 及 Debian 的 `Replaces`/`Breaks`/`Recommends`/`Suggests` 保留既有的格式专属语义。

RPM 额外记录 `RELEASE`、`OS`、`BUILDTIME`、`BUILDHOST`、文件摘要、载荷细节和完整性头；Debian 有 `Priority`、`conffiles`；tar 有 PAX 条目属性及安装脚本。这些容器与包管理器字段不跨格式复制，tar 和 Debian 不新增 `BuildTime`。应用名与 Edition 保留在生成的 `.version` 中；`Title` 提供摘要回退值，`Framework` 不作为独立包头字段。

当前 RPM 的 `newc` 载荷编码单文件最多支持 `4 GiB - 1` 字节，超限在产物发布前拒绝；总载荷与归档大小在需要时使用 64 位 RPM 标签。这是所选载荷编码的限制，不是 RPM 缺少 64 位大小元数据。

`dpkg-deb --info` 和 `rpm -qip` 是格式化概览。完整 Debian 字段可用 `dpkg-deb -f <安装包.deb>` 查看；已注册的 RPM 字段用 `--queryformat` 查看。未注册的 RPM 安装路径标签需要识别应用标签 `1000003` 的 Header 读取器；监听绑定从载荷中的 .bindings 读取。现代 RPM 查询不识别已弃用的 `DEFAULTPREFIX` 名称。这些路径字段描述制包时的默认安装路径，不将包声明为可重定位包。

Debian 文本字段遵循既有规范化规则：去除外围空白，纯空白的厂家字段不写入；tar 与 RPM 保留厂家值。这些字段属于格式元数据，不增加安装目录文件。

### 打包器版本元数据

每个安装包都自动记录生成它的打包器身份，逻辑内容为 `Packager:Zongsoft.Tools.Packager@<assembly-version>`。该值从打包器自身程序集读取，独立于应用版本，无需额外选项。

| 格式 | 存放位置 | 查看方式 |
| --- | --- | --- |
| tar.gz | PAX 全局扩展属性 `Packager` | 支持 PAX 的归档读取器，例如 Python `tarfile` 的 `pax_headers["Packager"]` |
| deb | `control.tar.gz` 内 `control` 的 `Packager` 字段 | `dpkg-deb -f <安装包.deb> Packager` |
| rpm | 主 Header 的 `RPMVERSION` 字符串标签（1064） | `rpm -qp --queryformat '%{RPMVERSION}\n' <安装包.rpm>` |

RPM 的 `PACKAGER` 标签（1015）保存的是 `--maintainer` 维护者信息。上述元数据都位于格式头中，不增加安装目录文件，也不改变 `.version` 或 `migration.json`。

## 推荐打包流程

1. **准备应用。** 编译应用并部署插件，直接以应用目录作为 `--source`，用位置参数选择所需的程序、配置、插件和静态文件，无需另建暂存目录。递归打包全部文件时，请把输出目录放在源目录之外，避免旧安装包意外进入载荷。
2. **选择载荷范围。** 不提供位置参数时会包含 `--source` 下的全部文件；需要更小、更易审查的包时，明确列出文件和目录，并用 `--exclude` 排除不应入包的文件。
3. **确认软件包身份。** 检查 `--name`、`--version`、可选的 `--edition`、平台和架构；确认生成的服务标识、`--install-path` 与应用监听配置符合目标环境。
4. **检查生成物。** 使用 `tar -tzf`、`dpkg-deb --info`/`--contents` 或 `rpm -qip`/`-qlp`/`-qp --scripts` 检查文件和元数据；包会管理服务时，同时复核生命周期脚本和 systemd 单元。
5. **在预发布环境安装验证。** 测试安装、服务启动、配置路径和卸载行为；可对 tar 包使用 `DESTDIR`，或使用一次性主机。记录环境相关配置，不依赖只有生产机才具备的隐式条件。
6. **谨慎发布到生产。** 生产安装前备份应用数据并确认恢复步骤。启用 `--migration` 后，安装会执行升迁，可能修改数据库和 Amazon S3 桶；不同版本的软件包之间要保留同一个升迁状态目录。

> 💡 提示：`--overwrite` 只会替换输出目录中已有的安装包文件，不会覆盖或更新已经安装的应用。

> 🚨 注意：制包成功只表示安装包文件已生成，不能证明目标环境可以安装该包或应用能够正常启动。

## 故障排查

| 错误信息 | 原因与处理 |
| --- | --- |
| `指定的 '<路径>' 目录不存在。` | 变量展开和路径规范化后，`--source` 指向的位置不存在。 |
| `指定的 '<路径>' 源路径不存在。` | 位置参数没有匹配到现有文件、目录或通配路径。 |
| `必须通过 --version 或所选源版本提供有效的非零版本号。源文件：<路径>` | 命令选项及源目录的 `.edition` 清单文件或 `.version` 版本标识文件都未提供有效版本号，或版本号为零；非版本号文本会在变量展开后、从这些文件选择版本之前报错。 |
| `后台宿主程序定位失败。` | 未指定启动命令且无法自动定位 .NET 宿主。请用 `--daemon-command` 指定启动命令、用 `--daemon:<文件.service>` 收录现有服务，或用 `--daemon:none` 禁用服务。 |
| `输出文件“<路径>”已存在。若要替换它，请添加 --overwrite；也可指定其他 --output 目录。` | 指出冲突的安装包或 tar 安装脚本。需要替换时添加 `--overwrite`，或换用其他 `--output` 目录；未启用覆盖时已有产物保持不变。 |

## 从源码构建

以下命令在 tools 仓库的 `packager` 目录执行。

| 任务 | 命令 |
| --- | --- |
| 还原并构建 | `dotnet restore Zongsoft.Tools.Packager.slnx`<br>`dotnet build Zongsoft.Tools.Packager.slnx -c Release` |
| 运行回归测试 | `dotnet test test/Zongsoft.Tools.Packager.Tests.csproj` |
| Cake 构建（含本地制包） | `dotnet cake --target=build --compilation=Release` |
| Cake 测试（默认目标） | `dotnet cake --target=test --compilation=Release` |

- Cake 会将同一 `--compilation` 配置传给依赖还原、编译和测试。
- Debug 引用本地 [Zongsoft.Core](https://github.com/Zongsoft/framework/tree/main/Zongsoft.Core) 编译产物；Release 使用项目声明的 [NuGet 包](https://www.nuget.org/packages/Zongsoft.Core)，测试项目跟随主项目使用该依赖。
- 代码规范检查及资源生成要求见[仓库说明](../AGENTS.md#代码规范检查)。

## 相关文档

- [Web 托管配置指南](docs/web.zh-Hans.md)：`web.profile` 完整语法、Nginx 映射与安装行为。
- [实现说明](docs/implementation.zh-Hans.md)：内部设计、打包流水线和格式级实现细节。
- [migrator 工具](../migrator/README.zh-Hans.md)：制作升迁归档和启动脚本。

## 许可证

本项目采用 [MIT](https://github.com/Zongsoft/tools/blob/main/LICENSE) 许可证。

<a id="application-bindings"></a>

## 应用网络绑定

在实际交付的 `.option` 中，用 `<?zongsoft.tools.binding ...?>` 声明应用已经配置的监听。打包时无需另外列出监听端口；Web 入口可自动接纳这些声明，Containerizer 可据此配置宿主端口。指令本身不会启动服务器或修改应用监听。

生成的 `.bindings` 是 UTF-8 JSON 文件，组合协议直接显示为 `grpc+http2` 等文本，保留可读的 `+` 号。

### Web 与 gRPC

以下文件声明普通 Web 根入口和 OTLP gRPC 接收区域：

```xml
<?xml version="1.0" encoding="utf-8"?>
<?zongsoft.tools.binding name="kestrel" path="Kestrel/Endpoints/*"
	template="${this.Url}" protocols="${this.Protocols}" required="true"?>
<options>
	<option path="kestrel">
		<endpoints>
			<http url="http://*:8069" protocols="http1" />
			<telemetry url="http://*:4317/opentelemetry" protocols="grpc+http2" />
		</endpoints>
	</option>
</options>
```

| 数据 | 来源与使用方式 |
| --- | --- |
| `8069`、`4317` | 来自两个运行配置的 URL；分别供 Web 和 OTLP 接收端监听。 |
| `*` | IPv4 通配监听；IPv6 须单独写 `[::]`。 |
| `/`、`/opentelemetry` | Web URL 没有路径，使用根路径；OTLP 的基路径来自完整 URL。 |
| `http1`、`grpc+http2` | 来自各项 `Protocols`；后者只声明 gRPC，不额外开放普通 HTTP 路由。 |
| 默认别名 | `kestrel/endpoints/http`、`kestrel/endpoints/telemetry`，来自配置路径。 |
| 具名别名 | `name=kestrel` 为每项加入 `kestrel` 和 `kestrel/http` 或 `kestrel/telemetry`；选择共同别名可能有歧义。 |

提供以下 `web.profile` 可自动转发这两类请求：

```ini
[api]
host = api.example.test
bind = http://*:8080
nginx:http2 = on
```

`8080` 来自入口配置，与应用的 `8069`、`4317` 分别设置。普通 HTTP 请求转到 Web；gRPC 的 `/opentelemetry/<完整服务名>/<方法名>` 转到接收端。请求路径和查询字符串保留，未匹配的 gRPC 不回退到 Web。添加独立监听的插件时，在插件自身的 `.option` 提供声明即可；共用宿主监听的 Controller、OpenAPI、SignalR 等无需各自增加绑定。

`server = kestrel/http` 可显式选择唯一别名；`server = https://upstream.example.test:9443/orders` 指定远程 HTTP 上游；远程 gRPC 使用 `grpc://` 或 `grpcs://` 并显式指定端口。更完整的入口、证书、路径和上游策略见 [Web 托管](docs/web.zh-Hans.md)。

### 指令参数

| 参数 | 用法 |
| --- | --- |
| `path` | 必填。配置根的精确路径，或以 `/*` 选择直接子项；不是 XPath，不递归展开。`/` 选择根。 |
| `template` | 必填。完整监听 URL 的模板，如 `${this.Url}`。 |
| `protocols` | 可选。协议能力模板，如 `${this.Protocols}`，或常量 `tcp`。省略不补充 HTTP 版本。 |
| `name` | 可选。增加别名；集合选择同时增加 `name/子项键`，保留配置路径别名。 |
| `filter` | 可选。先筛选候选项，再读取地址及协议。 |
| `separators` | 地址结果的分隔字符集合，默认 `,;\|`；指定后替换默认集合，不允许空值。协议列表始终以逗号分隔。 |
| `required` | 默认 `false`，允许零结果；`true` 要求本条声明至少产生一项有效结果。两者都拒绝选中项的错误。 |

指令名忽略大小写，示例统一使用完整的小写名称。位置可在 XML 文件头或合法的元素内部，`path` 始终从本次配置根定位。参数拒绝重复或未知名称。缺失地址字段、无效 URL、空地址项、未求值表达式、冲突协议和错误的 Settings 文本均会中止打包。

### 模板、设置文本与筛选

`this` 表示由 `path` 选中并通过 `filter` 筛选的当前配置项的只读视图，读取本文件及其显式导入完成后的配置。模板根变量仅支持 `this`，忽略大小写。

| 表达式 | 读取位置 |
| --- | --- |
| `${this.Url}` | 当前候选项的 `Url`。 |
| `${this.Network.Address}` | 当前候选项的 `Network/Address`。 |
| `${this['/Network/Address']}` | 本文件及显式导入完成后的配置根。 |
| `${this.Settings['urls']}` | 当前项 `Settings` 文本中的 `urls` 设置键。 |
| `${this.Settings[this.Key]}` | 先读取当前项的 `Key`，再以其值查询当前项的 `Settings` 设置键。 |
| `tcp://${this.Value['address']}` | 从 `Value` 的 `address` 键取得地址和端口，再添加 `tcp://`。 |

固定设置键使用引号，例如 `['urls']`。这些表达式只读取选中的配置视图，不读取制作机环境变量，也不从其他独立入包文件查找缺失字段。

过滤条件使用 [deployer 的过滤语法](../deployer/README.zh-Hans.md#过滤)：`Enabled` 判断字段存在，`Enabled:true` 判断值，`!Enabled | Enabled:true` 表示缺失时启用，`Driver:prometheus,custom` 匹配任一候选值。`&` 和 `|` 从左到右计算，不支持括号分组；XML 属性中的 `&` 写为 `&amp;`。过滤字段可以写 `/Server/Enabled` 或 `Settings[enabled]`。

在 `.option.template` 中，要将留给 Packager 求值的表达式写成 `\${this.Url}`、`\${this.Protocols}`。deployer 去掉这层转义，生成 `.option` 中的 `${...}`；运行配置自身的部署变量仍正常求值。例如：

```xml
<?zongsoft.tools.binding path="Kestrel/Endpoints/http"
	template="\${this.Url}" protocols="\${this.Protocols}" required="true"?>
<options>
	<option path="kestrel">
		<endpoints>
			<http url="${web:url#xml}" protocols="${web:protocols#xml}" />
		</endpoints>
	</option>
</options>
```

`${web:url#xml}` 来自部署变量，并转义为 XML 属性值；`\${this.Url}` 保留到生成的配置文件中，打包时读取这个最终值。不要把 `.option.template` 当成已展开的配置交付。

### Prometheus、多地址与非 HTTP 监听

Prometheus 示例从同一运行配置读取完整抓取 URL：

```xml
<?zongsoft.tools.binding name="prometheus"
	path="Diagnostics/Diagnostor/Meters/Exporters/*" filter="Driver:prometheus"
	template="${this.Settings['urls']}" protocols="http1"?>
<options>
	<option path="Diagnostics/Diagnostor/Meters/Exporters">
		<exporter exporter.name="prometheus" driver="prometheus"
			settings="urls='http://127.0.0.1:9464/metrics;http://localhost:9464/metrics';totalSuffix=true;cacheDuration=300ms" />
	</option>
</options>
```

`Driver` 选中 exporter；Settings 的引号保留 `urls` 中的分号，模板取得完整值后再拆成两个地址。`9464` 和 `/metrics` 均来自 URL；`http1` 是此抓取服务明确的能力。两个地址属于同一服务，不是两个负载均衡实例。`totalSuffix`、`cacheDuration` 不影响绑定；出站 OTLP 目标也不是监听。跨容器使用时，运行监听必须配置为容器网络可达的地址。

下表中的输入字段和 PI 应与所交付的服务器配置一致；端口都是示例配置值，不是工具推测的默认值：

| 服务与配置输入 | PI 参数 | 结果与边界 |
| --- | --- | --- |
| Garnet：`Externals/Garnet/default/Value=address=0.0.0.0:6379` | `name="garnet" path="Externals/Garnet/default" template="tcp://${this.Value['address']}" protocols="tcp" required="true"` | `6379/tcp`；插件选中的设置名称也须为 `default`。认证、TLS、持久化仍在 Garnet 配置中。 |
| MQTT：`Messaging/Mqtt/Server` 的 `enabled=true`、`url=tcp://0.0.0.0:1883` | `name="mqtt" path="Messaging/Mqtt/Server" filter="enabled:true" template="${this.Url}" protocols="tcp"` | `1883/tcp`；需交付并启用 daemon 插件，不声明 WebSocket 或 TLS。 |
| OPC UA：`Externals/Opc/Server` 的 `enabled=true`、`urls=opc.tcp://0.0.0.0:4840/FactoryA` | `name="opc" path="Externals/Opc/Server" filter="enabled:true" template="${this.Urls}" separators="," protocols="opc.tcp"` | `4840/tcp` 并保留 `/FactoryA`；`Discovery` 是注册目标，不提取为监听。 |
| UDP：`Network/Receiver/Url=udp://0.0.0.0:9000` | `name="receiver" path="Network/Receiver" template="${this.Url}" protocols="udp"` | `9000/udp`；不增加 TCP 映射或 HTTP 代理。 |

ZeroMQ 的四个角色应分别声明，不能作为一个地址列表合并：

```xml
<?zongsoft.tools.binding name="zeromq/control" path="Messaging/ZeroMQ/Server" filter="enabled:true" template="${this.Control}" protocols="tcp"?>
<?zongsoft.tools.binding name="zeromq/incoming" path="Messaging/ZeroMQ/Server" filter="enabled:true" template="${this.Incoming}" protocols="tcp"?>
<?zongsoft.tools.binding name="zeromq/outgoing" path="Messaging/ZeroMQ/Server" filter="enabled:true" template="${this.Outgoing}" protocols="tcp"?>
<?zongsoft.tools.binding name="zeromq/discovery" path="Messaging/ZeroMQ/Server" filter="enabled:true" template="${this.Discovery}" protocols="tcp"?>
<options>
	<option path="Messaging/ZeroMQ">
		<server name="QueueServer" enabled="true" storage="QueueServer"
			control="tcp://0.0.0.0:32100" incoming="tcp://0.0.0.0:32101"
			outgoing="tcp://0.0.0.0:32102" discovery="tcp://0.0.0.0:7969" />
	</option>
</options>
```

四个端口分别来自 Control、Incoming、Outgoing、Discovery，代表 ROUTER、XSUB、XPUB、REP 监听。可靠模式还需 `Storage` 指定的存储工厂；仅广播时可同时省略 Control 和 Storage。发现协议返回端口，客户端沿用发现主机，因此这些角色应通过同一发布主机、同号端口访问，不能假定任意 NAT 端口转换可用。

### 协议与路径选择

| 声明 | 使用结果 |
| --- | --- |
| `http1,http2` | 普通 HTTP 的两种版本能力。 |
| `grpc` 或 `http2+grpc` | 等价于 `grpc+http2`。 |
| `http2,grpc` | 普通 HTTP/2 和 gRPC 两类服务，分别匹配请求。 |
| `protobuf` | `protobuf+http`，尚未指定 HTTP 版本；按需改为 `protobuf+http1` 等具体能力。 |
| `https` URL，`http1,http3` | 同一监听端口需要 TCP 和 UDP；HTTP/3 要求 HTTPS。 |
| `tcp` URL，`protobuf+tcp` | 直接 TCP 连接；不自动转换为 HTTP 或 gRPC。 |

支持 `http`、`https`、`tcp`、`udp`、`opc.tcp` 监听 URL；TCP/UDP 只接受根路径，固定端口必须为 1–65535。HTTP/HTTPS 可省略端口，分别为 80/443；其他 scheme 必须写端口。不接受 userinfo、query、fragment 或 Unix socket 声明。未知能力不会被猜成 TCP。

HTTP 基路径按字面路径段匹配，忽略大小写及非根尾斜杠：`/metrics` 匹配自身和 `/metrics/...`，不匹配 `/metrics-extra`。同类请求优先匹配最长范围；同范围的不同独立后端会报冲突。普通 HTTP 与 gRPC 分别匹配；Protobuf 编码本身不建立第三类请求或业务路径。

### 输入范围、导入与错误定位

每个最终入包 `.option` 都独立读取其显式 `<?import ...?>`；文件名或目录名不建立运行环境覆盖关系。相对导入相对于交付后的声明文件，绝对导入相对于安装文件系统根。例如 `/opt/demo/web.option` 中 `./shared.option` 和 `/opt/demo/shared.option` 指向同一文件。排除该文件后，打包不能读取制作机上残留的副本。

共享文件可只保存配置值，在最终使用文件放 binding 声明。如果基础文件与覆盖文件都带声明且都入包，两者会各自产生结果；例如分别声明 8069 和 8070，就会得到两个监听，而不会互相覆盖。同内容声明会合并别名；别名指向多个独立绑定时，显式选择会报歧义。

错误信息用声明文件、行列、配置路径和参数定位问题。不要把凭据放入地址；绑定只需要监听信息。修正配置后重新打包。`.bindings` 由工具生成，三种包均安装到应用根，权限 `0644`；最大 1 MiB，无声明时也生成有效空文档。不要自行提供同名载荷或手工编辑生成文件。

容器发布示例见 [Containerizer](../containerizer/README.zh-Hans.md#binding-publication)。文件格式和开发细节见 [实现说明](docs/implementation.zh-Hans.md#binding-document)。
