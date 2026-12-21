# Zongsoft Packaging Tool

![License](https://img.shields.io/github/license/Zongsoft/tools)
![NuGet Version](https://img.shields.io/nuget/v/Zongsoft.Tools.Packager)
![NuGet Downloads](https://img.shields.io/nuget/dt/Zongsoft.Tools.Packager)
![GitHub Stars](https://img.shields.io/github/stars/Zongsoft/tools?style=social)

[English](README.md) | [简体中文](README.zh-Hans.md)

Terminal colors distinguish warnings, errors and success messages. Redirected output remains plain text on its original stream.

Run `dotnet-pack --help` or `dotnet-pack -h` for common options: the command name is bold cyan, option names are cyan, and placeholders and candidate values are green. Help returns `0` without reading `.env` or processing input files. The `tar`, `deb`, and `rpm` subcommands also accept `--help` or `-h`. Once packaging starts, it ends with one elapsed-time line, with the command name and seconds in bold cyan. Failed operations also report elapsed time; timing alone does not indicate success.

`dotnet-pack` is a .NET global tool that turns an application directory, such as a frontend `dist` or a published .NET application, into Linux installation packages (**`.tar.gz`**, **`.deb`**, and **`.rpm`**) and can generate systemd services, install/uninstall scripts, and Nginx site configuration on demand.

Package formats are written directly in .NET without calling external `tar`, `dpkg-deb`, `rpmbuild`, or `cpio` commands, so Linux packages can be built on Windows as well.

> 🚨 **Warning:** `dotnet-pack` only **builds** packages; it never installs them. Installing a package on a target host, however, runs lifecycle scripts that can change system files, services, and the application directory. Inspect the package and test it in a staging environment before installing it on a production host.

## Contents

- [Features](#features)
- [Basic concepts](#basic-concepts)
- [Installation](#installation)
- [Quick start](#quick-start)
- [Command reference](#command-reference)
- [Application identity and version files](#application-identity-and-version-files)
- [Package entries](#package-entries)
- [systemd services](#systemd-services)
- [Lifecycle scripts](#lifecycle-scripts)
- [Application network bindings](#application-bindings)
- [Web hosting configuration](#web-hosting-configuration)
- [Migration artifact integration](#migration-artifact-integration)
- [Variables](#variables)
- [Package formats](#package-formats)
- [Recommended workflow](#recommended-workflow)
- [Troubleshooting](#troubleshooting)
- [Building from source](#building-from-source)
- [Related documents](#related-documents)

## Features

> Application network bindings: all three formats ship `.bindings` at the application root. Configuration declarations support Web/gRPC routing and container port publication; see [usage and examples](#application-bindings).

- **One command, three formats:** the `tar`, `deb`, and `rpm` subcommands share one set of metadata, variables, file entries, service scripts, and output naming rules.
- **systemd services** can use an explicit foreground command, a detected .NET host, or an existing `.service` file. Application configuration controls listeners.
- **Complete lifecycle:** generates install and uninstall scripts for every format, with custom hooks and pre/post snippets.
- **Flexible payload selection:** explicit files, recursive directories, path-segment globbing (including `**`), exclusion patterns, target aliases, and root-level entries such as `/etc/nginx/conf.d/zongsoft.web.conf`.
- **Application versioning:** reads the source `.edition` manifest or `.version` identifier and supports multiple Editions. Use `--writeback` to save the selected version in the source directory after successful packaging.
- **Web hosting configuration:** generates Nginx site configuration from `web.profile` and activates it at install time.
- **Migration integration:** includes artifacts produced by the independent [migrator tool](../migrator/README.md) and runs them at install time.
- **Variables:** `${name}` references, with values from environment variables and `.env` files.
- **Cross-platform packaging:** preserves file modes on Unix-like hosts and applies conservative executable modes on Windows.

## Basic concepts

Read these concepts first; every later section builds on them.

### Packaging pipeline

A single packaging run performs these steps in order:

1. **Fix the source directory:** resolve `--source` (the current directory by default).
2. **Determine the application identity:** merge values from the source `.edition` manifest or fallback `.version` identifier with the `--name`, `--edition`, and `--version` options.
3. **Load variables:** combine command options, the source directory's `.env` (including explicit imports), and environment variables; Core queries descriptor defaults last.
4. **Collect package entries:** select payload files from positional arguments and `--exclude`.
5. **Generate supporting content:** systemd service, lifecycle scripts, Nginx configuration, migration artifacts.
6. **Encode and write:** produce `.tar.gz` (with its `.sh` companion), `.deb`, or `.rpm`.
7. **Save the version** in the source directory after successful packaging if `--writeback` is enabled.

### Key terms

| Term | Meaning |
| --- | --- |
| **Source directory** | The published or staged application directory named by `--source`. Relative package entries, the output directory, and migration artifacts resolve from it. |
| **Application identity** | The combination of name, optional _**E**dition_, and _**V**ersion_ number. It determines the package name, the default install path, and the packaged `.version`. |
| **Package entries (payload)** | The files written into the package. Without positional arguments the whole source directory is included recursively; with them, only the listed files and directories. |
| **Install root** | The application's install directory on the target host, derived from the identifier by default, e.g. `/opt/zongsoft/hosting/web`. Ordinary payload installs relative to it. |
| **Root-level entry** | An entry whose alias starts with `/`; it installs to an absolute system path such as `/etc/...` instead of below the install root. |
| **Service (daemon)** | A systemd service generated or included by default and enabled after installation. Use `--daemon:none` to package files only. |
| **Lifecycle scripts** | Scripts that run on the target host before/after install and before/after removal. Generated by default and customizable. |
| **Variables** | Values referenced as `${name}` in option values and package entries. |

### Responsibilities

| The packager does | The packager does not |
| --- | --- |
| Generate package files and the `.sh` installer that accompanies a tar package | Install, upgrade, or remove packages: tar packages install via `.sh`; `.deb`/`.rpm` via the system package manager |
| Generate systemd services, lifecycle scripts, and Nginx configuration | Start or stop services, configure certificates, or run Nginx on the target machine |
| Write dependency declarations (`Depends`, `Requires`, etc.) | Download or embed dependency packages |
| Match and carry migration artifacts unchanged | Parse or execute migration plans (the [migrator](../migrator/README.md) does that) |

## Installation

Install, update, check, and uninstall as a .NET global tool:

```bash
# Install
dotnet tool install -g Zongsoft.Tools.Packager

# Update
dotnet tool update -g Zongsoft.Tools.Packager

# Check
dotnet tool list -g
dotnet-pack

# Uninstall
dotnet tool uninstall -g Zongsoft.Tools.Packager
```

### Installing from local source

You can install from a `.nupkg` built from source for testing, without publishing to [nuget.org](https://nuget.org). The commands below use the .NET 11 SDK and run from this repository's `packager` directory; packager needs no native migration executor or AOT build environment.

1. Build the local tool package:

   ```powershell
   dotnet pack src/Zongsoft.Tools.Packager.csproj -c Release
   ```

2. After confirming that `src/bin/Release/Zongsoft.Tools.Packager.<version>.nupkg` exists, install it (the version is read from the project file):

   ```powershell
   $toolVersion = dotnet msbuild src/Zongsoft.Tools.Packager.csproj -getProperty:Version -nologo
   dotnet tool install -g Zongsoft.Tools.Packager --version "$toolVersion" --source ./src/bin/Release --no-http-cache
   ```

3. If the tool is already installed (especially after rebuilding the same version), run `dotnet tool uninstall -g Zongsoft.Tools.Packager` and repeat step 2. Then verify the version with `dotnet tool list -g`.

Notes:

- `--source` restricts this installation to the local directory so a same-named NuGet.org package is not selected; `--no-http-cache` disables the download cache. See the [.NET tool install documentation](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-tool-install).
- "Local" refers to the package source; `-g` still replaces the current user's global tool.

> 🚨 **Warning:** Do not run the Cake `pack` task for local testing; it pushes the package to NuGet.org.

## Quick start

This walkthrough uses the real [Zongsoft.Hosting.Web](https://github.com/Zongsoft/hosting/tree/main/web/default) host from the hosting repository to show the full "prepare, package, inspect" flow. For other applications, replace the name, version, and file list.

### Step 1: Prepare the application

Prepare the host and its plugins with the hosting root's [deployment script](https://github.com/Zongsoft/hosting/blob/main/deploy.cmd), selecting `web/default` as source. Choose one scheme, environment, and network; set debugging to `off` (Release), then choose Linux and x64. deploy.cmd passes an explicit framework override to Cake and deployer; enter the same override in pack.cmd. Without an override, keep the framework in `.env` consistent with the Cake default. deploy.cmd exits after building and deploying; run pack.cmd separately to package the result:

```cmd
set "Environment=production"
cd /d D:/Zongsoft/hosting
deploy.cmd web/default
```

### Step 2: Build the package

Run the following command from `hosting/web/default`. The current directory is the source and the positional arguments select the payload. The example keeps the source application name `Zongsoft.Hosting.Web` for the default install path and automatic DLL lookup. If using the hosting repository’s [pack.cmd](https://github.com/Zongsoft/hosting/blob/main/pack.cmd), check the name and path options passed by the script.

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

| Option or argument | Effect |
| --- | --- |
| `--name:Zongsoft.Hosting.Web` | Package name with the default installation root `/opt/zongsoft/hosting/web`. |
| `--title:Zongsoft.Web` | Human-readable title, also used as the service description. |
| `--version:1.0.0` | Example release version number; use your actual version number. |
| `--compilation`, `framework` | The option supplies the build configuration; combined variable providers supply the framework (hosting `.env` in this example). Both are referenced by `${compilation}` and `${framework}` in exclusions and payload arguments. |
| `--Environment`, `--DOTNET_ENVIRONMENT`, `--ASPNETCORE_ENVIRONMENT` | Custom variables written into the generated service environment through `--daemon-environments`. |
| `--daemon:zongsoft.web` | Selects the main unit `zongsoft.web.service`. |
| `--runtime:aspnet` | Check ASP.NET Core requirements against the detected `Zongsoft.Hosting.Web.dll` and its adjacent `runtimeconfig.json`. |
| `--web:nginx` | Generates an Nginx site configuration from the host's `web.profile`. |
| `--exclude` | Skips log directories and the static web asset manifests produced by the build. |
| `--output:.packages` | Writes packages to `.packages` under the host directory. |
| `../../mime` through `plugins` | Select the payload: the MIME definitions at the hosting repository root, host settings and configuration, static files, and deployed plugins. |
| `bin/${compilation}/${framework}:~` | The `~` directory alias places the build output directly at the installation root. |

> 💡 **Tip:** Replace `deb` with `tar` or `rpm` to build the other formats. When building the same format again, use another output directory or add `--overwrite`.
>
> The hosting script adds `--overwrite=true` to replace existing packages and `--writeback=true` to update the source version files. Both options default to `false` when running `dotnet-pack` directly.

When source is daemon, the root script generates `zongsoft.daemon.service` and pass `Environment` and `DOTNET_ENVIRONMENT`. When source is terminal, it passes the same variables with `--daemon:disabled`; this does not set process variables for an interactive terminal. All three hosts can include existing migration artifacts without creating them. First run `migrate.cmd` from the hosting root, then enter `zongsoft` at the root script's migration prompt. See the [hosting README](https://github.com/Zongsoft/hosting/blob/main/README.md#installation-and-migration-packages) for complete script parameters; this README defines the tool's behavior.

### Step 3: Inspect the result

The example produces `.packages/Zongsoft.Hosting.Web@1.0.0-x64.deb` in the host directory. From the host directory in Linux or WSL, these read-only commands show its metadata and file list without running lifecycle scripts:

```bash
dpkg-deb --info ./.packages/Zongsoft.Hosting.Web@1.0.0-x64.deb
dpkg-deb --contents ./.packages/Zongsoft.Hosting.Web@1.0.0-x64.deb
```

See [Package formats](#package-formats) for inspecting and installing the other formats.

### Output file names

A package file name combines the identifier, optional _**E**dition_, _**V**ersion_ number, and architecture:

```text
<name>@<version>-<architecture>.<extension>
<name>-<edition>@<version>-<architecture>.<extension>
```

- `<name>` comes from the application name. `--daemon` selects the service independently. When updating a script, check the filename, system package name and installation directory. Set `--install-path` explicitly to preserve a custom location.
- `<architecture>` is the lowercase architecture name, such as `x64` or `arm64`; `<extension>` is `tar.gz`, `deb`, or `rpm`.
- The `.sh` installer that accompanies a tar package uses the same base name.

## Command reference

> The .NET examples in this and later sections follow the quick start conventions: they run in the `web/default` host directory of the hosting repository after deploy.cmd has built Release net10.0 and deployed the plugins.

### Syntax

```bash
dotnet-pack tar <options...> [entries...]
dotnet-pack deb <options...> [entries...]
dotnet-pack rpm <options...> [entries...]
```

- Specify exactly one of `tar`, `deb`, or `rpm`. The subcommands share common options; `deb` and `rpm` add their own relationship options.
- Write options as `--key:value` or `--key=value`; quote values containing spaces according to your shell.
- Positional arguments are [package entries](#package-entries); when omitted, the whole source directory is packaged.

Exit codes:

| Code | Meaning |
| --- | --- |
| `0` | Packaging succeeded |
| `1` | Argument, input, or packaging failure |
| `2` | No command specified |

In the tables below, **required** options must always be supplied; _conditionally required_ options are required only when the source directory has neither `.edition` nor `.version`.

### Identity and target

| Option | Default | Description |
| --- | --- | --- |
| `--name:<name>` | _Conditionally required_ | Application/package name; also locates the .NET host assembly when a service is generated. |
| `--version:<version>` | _Conditionally required_ | Release version number; overrides the selected version number when a source `.edition` manifest or `.version` identifier exists. A zero version number _(`0.0.0.0`)_ is rejected. |
| `--edition:<name>` | Defined by `.edition` | Optional product Edition appended to the package name. |
| `--platform:<platform>` | **Required** | Target platform: `linux`, `unix`, `osx`, `windows`/`win`, or `unknown`. Linux packages normally use `linux`. |
| `--framework:<tfm>` | `framework` variable or empty | Optional .NET target framework, such as `net10.0`, used to locate the host under `bin/<compilation>/<framework>`. An omitted option follows variable-source lookup; an explicit empty value stops fallback. If the final value is empty, this build directory is skipped; hosts in the source directory can still be located. |
| `--architecture:<arch>` | `x64` | Target CPU architecture, such as `x64`, `x86`, `arm64`, or `arm`. |
| `--compilation:<name>` | `Release` | Optional .NET build configuration used to locate the host under `bin/<compilation>/<framework>`; also available as `${compilation}`. |

You can omit `--framework` and `--compilation` when packaging ordinary files, specifying a service command, using a DLL in the source directory, or supplying an existing `.service` file. Neither option runs a build. To locate a host in a .NET build directory, supply the framework through `--framework`, an environment variable, the source `.env`, or an explicit import. `--compilation` defaults to `Release`.

### Input and output

| Option | Default | Description |
| --- | --- | --- |
| `--source:<path>` | current directory | Source directory to package. |
| `--writeback[:boolean]` | `false` | Save the source `.edition` and `.version` files after successful packaging. |
| `--output:<path>` | source directory | Package output directory. Always treated as a directory, with or without a trailing separator; file names are not supported. Relative paths resolve from `--source`. |
| `--exclude:<patterns>` | empty | File patterns skipped while loading entries; separate multiple patterns with commas or semicolons. |
| `--overwrite[:boolean]` | `false` | Overwrite existing artifacts; a tar archive and its installer are committed as a group. |

### Installation and service

| Option | Default | Description |
| --- | --- | --- |
| `--install-path:<path>` | `/opt/<name path>` | Lowercase the application name and replace dots with `/`. For example, `Zongsoft.Hosting.Web` maps to `/opt/zongsoft/hosting/web`. |
| `--daemon:<name-or-file>` | auto-detect/generate | systemd service identifier or an existing `.service` file; `none`, `disable`, or `disabled` turns the service off. |
| `--daemon-command:<command>` | .NET host lookup | Full foreground command for the generated service. Quote the entire value when it contains spaces. |
| `--daemon-directory:<directory>` | installation root | Working directory for the generated service. Use a path relative to the installation root or an absolute path within it. |
| `--daemon-environments:<names>` | empty | When generating a service, reads these names from the variable view and writes them as `Environment=`; separate with `,` or `;`. |
| `--runtime:<name[@version]>` | omitted | Declare the service runtime, for example `java@21`, `node`, `python`, `dotnet`, `aspnet` or `provided`. |
| `--libraries:<list>` | omitted | List extra native libraries separated by `;`, with an optional `@ABI` for each. Quote the whole option in the shell. |

### Package description

| Option | Default | Description |
| --- | --- | --- |
| `--title:<text>` | empty | Human-readable package title, also used as the generated systemd description. |
| `--summary:<text-or-file>` | empty | Short summary; see [Text sources](#text-sources). |
| `--description:<text-or-file>` | empty | Long description; see [Text sources](#text-sources). |
| `--homepage:<url>` | `https://github.com/Zongsoft` | Project homepage. |
| `--license:<text>` | empty | License expression or name. |
| `--category:<text>` | format default | Debian `Section` (default `utils`) or RPM `Group` (default `Applications/System`). |
| `--maintainer:<text>` | `Zongsoft` | Package maintainer. |
| `--manufacturer:<text>` | `Zongsoft` | Software manufacturer; a missing, null, or empty value uses the default. Whitespace alone does not trigger the default. |

### Extensions

| Option | Default | Description |
| --- | --- | --- |
| `--web:<hoster[:filepath]>` | empty | Generates Web hoster configuration; currently `nginx`, reading `source/web.profile` by default. See [Web hosting configuration](#web-hosting-configuration). |
| `--migration:<name>` | empty | Input name of migration artifacts to include, optionally with a directory. See [Migration artifact integration](#migration-artifact-integration). |
| `--installing`, etc. | generated | Lifecycle hooks and pre/post snippets; see [Lifecycle scripts](#lifecycle-scripts). |

### Dependencies and relationships

`--dependencies:<list>` uses the same `name[:range]` syntax for `tar`, `deb`, and `rpm`. Ranges follow [NuGet interval notation](https://learn.microsoft.com/en-us/nuget/concepts/package-versioning#version-ranges), with `[10.0)` additionally accepted as shorthand for `[10.0,)`.

| Input | Required version |
| --- | --- |
| `runtime` or `runtime:(,)` | Any version |
| `runtime:10.0`, `runtime:[10.0,)`, or `runtime:[10.0)` | Greater than or equal to 10.0 |
| `runtime:[10.0]` | Exactly 10.0 |
| `runtime:(10.0,)` | Greater than 10.0 |
| `runtime:(,11.0]` | Less than or equal to 11.0 |
| `runtime:(,11.0)` | Less than 11.0 |
| `runtime:[10.0,11.0)` | At least 10.0 and below 11.0 |
| `runtime:(10.0,11.0]` | Above 10.0 and at most 11.0 |
| `runtime:[10.0,11.0]` / `runtime:(10.0,11.0)` | Both boundaries included / excluded |

Separate required groups with commas or semicolons **outside ranges**. Within a group, `|` means that any one alternative is sufficient. Quote the complete value:

```text
--dependencies:"aspnetcore-runtime-10.0:[10.0,11.0);openssl:[3.0) | libressl:[4.0)"
```

Tar records the validated input in the PAX global attribute `Dependencies`, joining required groups with `; ` and preserving ranges and alternatives. Its installer does not check or install dependencies. Debian receives a `Depends` field; RPM receives `Requires` entries. For `runtime:[10.0,11.0) | alternative:[9.0)`, Debian writes `runtime (>= 10.0) | alternative (>= 9.0), runtime (<< 11.0) | alternative (>= 9.0)`. RPM writes `((runtime >= 10.0 with runtime < 11.0) or alternative >= 9.0)`. RPM alternatives require RPM 4.13+, and bounded ranges using `with` require RPM 4.14+. Debian expansion fails with a diagnostic if one group would produce more than 1024 relationship groups.

Only the interval notation is shared. Version endpoints retain their original text and use the target package manager's comparison rules; the packager does not normalize, reorder, or compare them as NuGet versions. Debian virtual packages can have different providers satisfying the lower and upper bounds; RPM `with` requires the same package to satisfy both. Package names are not mapped between distributions. Native names such as Debian `libc6:any` or RPM `pkgconfig(openssl)` remain format-specific; a range is introduced by `:[`, `:(`, or a colon followed by a digit-starting bare version. Use brackets for native versions starting with a letter.

Floating versions such as `10.*`, malformed intervals, and empty alternatives fail packaging. Duplicate constraints are retained. An omitted or empty dependency list writes no application dependency. The packager only writes declarations; it does not download or embed dependencies, so the installation environment needs an available package repository. Other relationship options below retain their native syntax.

#### Debian relationship options

| Option | control field |
| --- | --- |
| `--provides:<list>` | Provides |
| `--replaces:<list>` | Replaces |
| `--breaks:<list>` | Breaks |
| `--conflicts:<list>` | Conflicts |
| `--recommends:<list>` | Recommends |
| `--suggests:<list>` | Suggests |

- Version relationships must be parenthesized, e.g. `zongsoft.daemon (>= 1.0.0)`; supported operators are `<<`, `<=`, `=`, `>=`, and `>>`.
- Recommends and Suggests accept `|` alternatives (any one satisfies the relationship); Provides accepts only `=`. Depends is generated from the uniform dependency syntax above.
- Separate entries with commas or semicolons and quote the whole option. Invalid relationships or line breaks fail packaging.

#### RPM relationship options

| Option | Description |
| --- | --- |
| `--provides:<list>` | RPM `Provides` entries. |
| `--conflicts:<list>` | RPM `Conflicts` entries. |

RPM Provides and Conflicts entries support `name`, `name = version`, `name >= version`, `name <= version`, `name > version`, `name < version`, or `name(>= version)`. Requires is generated from the uniform dependency syntax above.

### Option value conventions

- **Booleans:** `--overwrite` and `--writeback` are true when supplied without a value. Explicit values can be `true/false`, `1/0`, `yes/no`, `on/off`, `enable/disable`, or `enabled/disabled`.
- **Enumerations:** follow the [conversion rules](https://github.com/Zongsoft/framework/blob/main/Zongsoft.Core/src/Common/Convert.cs) of [Zongsoft.Core](https://github.com/Zongsoft/framework/tree/main/Zongsoft.Core) without checking whether the member is defined; supply valid values.
- **Output conflicts:** checked before packaging and again before commit; existing artifacts remain if generation fails.

### Common examples

Package a frontend `dist` directory from the frontend project root:

```bash
dotnet-pack tar \
  --name:example.frontend \
  --version:1.0.0 \
  --platform:linux \
  --source:./dist \
  --output:../packages \
  --daemon:none
```

Omitting positional arguments includes the entire `dist` directory; `--daemon:none` disables service generation. Replace `tar` with `deb` or `rpm` for those formats.

Build a portable tarball:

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

Build an RPM package with dependency metadata:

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

Build a Debian package with Nginx configuration (see [Web hosting configuration](#web-hosting-configuration)):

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

Disable the systemd service and package files only:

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

## Application identity and version files

The packager reads only the files directly inside `--source`: `.edition` first using [Zongsoft.Core](https://github.com/Zongsoft/framework/tree/main/Zongsoft.Core) [`ApplicationManifest`](https://github.com/Zongsoft/framework/blob/main/Zongsoft.Core/src/Services/ApplicationManifest.cs), then `.version` using [`ApplicationIdentifier`](https://github.com/Zongsoft/framework/blob/main/Zongsoft.Core/src/Services/ApplicationIdentifier.cs) only when `.edition` is absent. A corrupt, unreadable file or a directory occupying either selected path stops packaging; no parent or child directory is searched.

### Source manifest format

A single-version `.edition` contains `Zongsoft.Hosting.Web@1.0.0`. A named-Edition manifest can select its current Edition on the first line:

```ini
Zongsoft.Hosting.Web=Enterprise

[Community]
1.0.0

[Enterprise]
2.0.0
```

The single-version and named-Edition forms cannot be mixed. Omitting `=Enterprise` leaves [`Editions.Current`](https://github.com/Zongsoft/framework/blob/main/Zongsoft.Core/src/Services/ApplicationManifest.cs) unset. A fallback identifier can contain `Zongsoft.Hosting.Web-Community@1.0.0`.

### Identity merge rules

| Identity | Rule |
| --- | --- |
| Name | An omitted or blank `--name` uses the source name. An explicit name must match case-insensitively; source spelling is retained. |
| Edition from a manifest | A nonblank `--edition` must exist, matched case-insensitively with file spelling retained. Otherwise use Current, then the only named Edition; multiple Editions without Current require an explicit choice. A manifest without named Editions uses its top-level version. |
| Edition from an identifier | A nonblank `--edition` replaces or adds the Edition; otherwise use the identifier's Edition. |
| Version number | `--version` overrides the selected version. The final version must be nonzero. |

When both files are absent, valid `--name` and `--version` are required. Identity still comes only from these source files and explicit identity options, which can reference environment or `.env` variables. Source is fixed before loading identity; final identity values then populate output, payload, scripts, and migration matching.

### Packaged version file

The installation-root `.version` is always generated from the final name, Edition and version using [`ApplicationIdentifier.Save(Stream)`](https://github.com/Zongsoft/framework/blob/main/Zongsoft.Core/src/Services/ApplicationIdentifier.cs): UTF-8 without BOM, mode `0644`. It replaces old files at that location, including rooted aliases, and bypasses exclusions. Keep directories and their contents out of `.version`. A regular file cannot occupy the installation root or any of its parent directories.

The source directory's direct `.edition` is never payload, even when explicitly selected or renamed through an alias. Entries targeting the installation-root `.edition` are also omitted. Other subdirectory files keep the ordinary payload rules.

### Saving the source manifest or version identifier

By default, Packager leaves the source `.edition` and `.version` files untouched. This lets several CI jobs share the same build output. The following command reads `./dist` and writes the archive and installer to its sibling `./packages`. The packaged `.version` records version `2.0.0`.

```sh
dotnet-pack tar --source:./dist --output:../packages \
  --platform:linux --name:example --version:2.0.0 --daemon:none
```

The option applies to `tar`, `deb`, and `rpm`. With writeback disabled, Packager still reads source version files, validates the application identity, and selects the Edition. The separate `--overwrite` option controls replacement of existing packages and installers.

The output directory can still be the source directory or a subdirectory. Relative output paths start at `--source`. For a read-only source mount, choose writable locations outside the mount for both `--output` and the system temporary directory. On Windows, use `/` in paths to avoid template escape sequences.

To keep automatic updates in existing scripts, pass `--writeback=true`. A bare `--writeback` also enables updates. Packager validates both `--overwrite` and `--writeback` after variable expansion. Empty or invalid Boolean values fail before output creation. When writeback is enabled, the following rules apply after packaging succeeds.

| Files found before packaging | Save after success |
| --- | --- |
| `.edition`, with or without `.version` | Rewrite both `.edition` and `.version`; create `.version` if missing. |
| Only `.version` | Update only `.version` in single-line identifier format. |
| Neither file | Create `.edition` and `.version` together. |

Only the selected manifest Edition's version changes, and the final named Edition becomes Current. Other Editions retain their names, versions and order; comments and blank lines follow [Zongsoft.Core](https://github.com/Zongsoft/framework/tree/main/Zongsoft.Core)'s preservation rules. Manifests use UTF-8 without BOM and CRLF; identifiers use [Zongsoft.Core](https://github.com/Zongsoft/framework/tree/main/Zongsoft.Core)'s serialization. A trailing LF or CRLF is optional and does not affect identifier parsing.

With writeback enabled, Packager waits until all package artifacts are published before saving the source files. Single-file saves are atomic; creating or updating both files uses grouped publication with rollback. When neither file existed, concurrently created files are not overwritten. Parse, validation, or packaging failures leave source files unchanged. If saving fails, the command reports the source paths and the already generated package, retains the package, and returns an error.

## Package entries

Package entries are the files written into the package payload, specified as positional arguments.

### Selecting the payload

**Everything:** without positional arguments, every file under `--source` is included recursively:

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

**Explicit selection:** with positional arguments, only the listed files or directories are included. This example matches the host [pack.cmd](https://github.com/Zongsoft/hosting/blob/main/pack.cmd): it selects the MIME definitions, application settings, host configuration, static files, and plugins, and uses the `~` directory alias to place the build output at the installation root:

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

### Target aliases

Any entry can specify a target alias after its last colon, i.e. its relative location in the package. This example demonstrates aliases with files that exist in the hosting repository and disables service generation:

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

An alias starting with `/` or `\` is a **root-level entry** and installs to an absolute system path:

| Format | Root-level entry handling |
| --- | --- |
| `.deb` | Installed at the root path; entries under `/etc/` are listed in `conffiles`. |
| `.rpm` | Installed at the root path; entries under `/etc/` are marked as configuration files. |
| `.tar.gz` | Stored under `.root/` in the archive and copied to the root path by `install.sh`. |

### Excluding files

`--exclude` skips matching files while loading entries. Patterns are relative to `--source`, always use `/` as the separator, support `*`, `?`, and `**`, and are separated by commas or semicolons:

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

### Path and matching rules

- **Relative paths** resolve from `--source`. Absolute paths outside `--source` are allowed; without an alias, only the file name is used.
- **Directories** are included recursively. The directory itself is packaged, so empty directories and source modes are kept (Windows defaults to `0755`); synthesized parent directories use `0755`.
- **Globbing:** any path segment supports `*` and `?`; a standalone `**` segment matches zero or more directories. Matches for each argument are sorted ordinally by path relative to its fixed prefix, and arguments keep their written order. Matching is case-insensitive on Windows and case-sensitive on Unix.
- **Installation targets** are case-sensitive Linux paths. Use an absolute path for `--install-path`. Packager collapses repeated slashes and removes `.` segments from the installation directory and aliases. It rejects `..` segments. For example, `app:bin//./server` installs as `bin/server`. Local source paths can still use `../app`.
- **Conflicts** are checked after normalization. A file and a directory cannot share a target. If several files use the same alias, Packager keeps the first and reports the conflict.
- For tar packages, `install.sh`, `uninstall.sh` and `.root` at the archive root are reserved. This includes their descendants and absolute aliases that resolve to those paths inside the installation root. Use an absolute alias such as `/etc/demo/settings.json` for a system file.
- **Symbolic links:** source links keep their logical names and read their targets; nested directory links inside a directory payload are skipped. See the [implementation notes](docs/implementation.md#local-searches-and-source-links) for local search and link rules.

### File modes

| Packaging host | Initial file mode |
| --- | --- |
| Unix-like | Preserve the source file’s read, write and execute bits. If all nine bits are zero, use the Windows rule below. |
| Windows | `.sh`, `.dll`, `.exe`, and extensionless files get `0755`. Other files get `0644`. |

Generated and supplied `.service` files follow the same rule. When the main unit’s `ExecStart` directly launches a packaged program by path, Packager adds execute permission for each class with read access (owner, group and others). For example, `0644` becomes `0755` and `0640` becomes `0750`. This applies to tar, deb and rpm packages.

A program launched directly from a Linux package must be an ELF file with an executable entry point or a script starting with `#!` and an absolute interpreter path. End the first line with LF. Plain text, empty files and CRLF interpreter lines fail packaging.

Only the installed entry selected by the first command token changes. The source file, other aliases of the same file and files passed as arguments keep their modes. For example, `ExecStart=/opt/zongsoft/server/bin/worker --config settings.json` changes only `worker`. With `ExecStart=python app.py`, Packager leaves the mode of `app.py` unchanged.

## systemd services

The tar, deb, and rpm formats share a service definition. The default lifecycle scripts register, enable, and remove the service.

### Service source

- `--daemon:<name>` sets the service identifier. It defaults to the lowercase final application name (`Package.Name`) without an Edition. A native executable can share this name.
- `--daemon:units/server.service` selects an existing file relative to `--source`. When packaging the whole source tree, Packager includes that unit once as `server.service` at the installation root. Use `--daemon:none`, `--daemon:disable`, or `--daemon:disabled` to disable the service. Both modes reject `--daemon-command` and `--daemon-directory`.
- For generated services, an explicit command takes precedence. Packager looks for a .NET host only when the command is omitted. Packaging fails if the payload already occupies the generated `<identifier>.service` path at the installation root. The generated service creates a `logs` subdirectory in its working directory. Packaging fails if a regular file named `logs` occupies that path.

### Specifying the startup command

This example packages an executable Spring Boot JAR from `hosting` as `bin/server.jar`. The name `zongsoft.server` gives the installation root `/opt/zongsoft/server`. The main unit is `backend@worker.service`.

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

| Application | Value of `--daemon-command` |
| --- | --- |
| Java | `java -jar ./server.jar` |
| Node.js | `node ./server.mjs` |
| Python script or module | `python3 -u ./server.py` or `python3 -m server` |
| Python interpreter option | `python --check-hash-based-pycs always app.py` with `app.py` as the entry script. The [option value](https://docs.python.org/3/using/cmdline.html#cmdoption-check-hash-based-pycs) can be `default`, `always` or `never`. |
| Native executable (Go, Rust, C, C++, etc.) | `./server` |
| .NET | `dotnet ./Server.dll` |

`--daemon-directory` selects the installation root or a subdirectory present in the packaged directories or file paths. Each standalone `./file` resolves relative to that working directory. Packager expands it to an absolute path and checks the installed payload after aliases and exclusions. An absolute executable under the installation root must also exist in the payload. Packager applies the [file mode rules](#file-modes) to the program at its final installed path. Ordinary arguments such as `server.mjs` and `--config=./settings.json` pass through unchanged.

Supply one foreground command with space-separated arguments to `--daemon-command`. Use a program name such as `java`, an absolute path such as `/usr/bin/node`, or a package file such as `./server`. Packager recognizes shells such as `sh` and `bash` by their exact program names. Names such as `publish`, `refresh` and `finish` are valid. Shell programs, `.sh` entry points, standalone `..` or `../file` references, pipes, redirection, command separators, embedded quotes, backslashes and literal `$` or `%` remaining after evaluation are unsupported.

Packager preserves the supplied `.service` file. Its `[Service]` section must have exactly one `WorkingDirectory` within the installation root and one valid foreground `ExecStart`. Include other units as ordinary payload files.

The main unit may start with a UTF-8 BOM. Packager writes the working directory and startup arguments to `.application`. The account, group, environment variables and stop signal stay in the unit. If you also use the package with Containerizer, choose a static account and direct `Environment=` assignments. Packager can preserve `DynamicUser=yes` or `EnvironmentFile=` in a supplied unit, but Containerizer rejects them during planning.

Packager uses the same bytes to validate and package the main unit, the `runtimeconfig.json` used for framework validation and any entry files checked while preparing `.application`. Replacing one of these files after capture has no effect on the current package. Run Packager again to include the replacement. Keep the other payload files stable until packaging finishes.

As required by [systemd.service](https://www.freedesktop.org/software/systemd/man/latest/systemd.service.html), `ExecStart` in a supplied unit must start with an absolute path or a program name without `/`. Even with `WorkingDirectory=/opt/zongsoft/server/bin`, use `ExecStart=/opt/zongsoft/server/bin/worker --start`. The relative program `./worker` is invalid here. When generating a unit, you can pass `--daemon-command:"./worker --start"` and Packager expands the program path against the working directory. A supplied unit can keep a relative script argument such as `./app.py` in `python ./app.py`.

A program or explicit entry file cannot point to the installation root or a directory. Use `java -jar api.jar` without a trailing `/` or `/.`. For Containerizer, use a long-running foreground service. Avoid `Type=oneshot` and `Type=forking`.

Program paths cannot end in `/` or `/.`. Choose a concrete main unit such as `worker.service` or `worker@east.service`. A template such as `worker@.service` can be an auxiliary file only. A trailing backslash continues a directive onto the next line. Keep `ExecStart` on its own logical line.

To start a .NET or ASP.NET Core service through `dotnet`, use `dotnet ./Server.dll` or `dotnet exec ./Server.dll`. Only the optional `exec` may precede the assembly. For example, Packager rejects `dotnet exec --runtimeconfig other.json Server.dll`. Put framework requirements in `Server.runtimeconfig.json` beside the assembly and application arguments after the DLL, as in `dotnet exec ./Server.dll --mode worker`. This applies to both generated and supplied units.

When launching a .NET apphost directly, include the host and its bound main DLL. A recognized `#!` script can share its name with a `.runtimeconfig.json` file without requiring a DLL. Renaming `worker` to `launcher` still requires `worker.dll`. For built-in `dotnet` or `aspnet`, include `worker.runtimeconfig.json` as well. A single-file publish embeds its assembly. Use `--runtime:provided` and ensure the deployment environment supplies any required runtime.

For built-in shared frameworks, exclude `worker.runtimeconfig.dev.json` beside the main DLL. Keep `framework` or `frameworks` separate from `includedFrameworks` in `.runtimeconfig.json`.

Include the DLL, JAR or script referenced under the installation root even if you omit `--runtime` or choose `provided`. This applies to supplied and generated units. For example, `node api.js` looks up `api.js` under `WorkingDirectory` and packaging fails if it is missing. A custom environment may supply files outside the installation root. The target environment resolves `python -m` modules.

For a supplied unit with `ExecStart=launcher`, include the installed program directory in `Environment=PATH=/opt/zongsoft/server/bin:/usr/bin` or use an absolute command path. Packager validates the first packaged program in search order and adds execute permissions to that entry. Setting the working directory alone does not add it to the search path. The search skips known package directories with the same name.

Built-in .NET runtimes accept configuration with or without a UTF-8 BOM. Omitting `rollForward` or selecting `Minor` or `LatestPatch` permits newer patches within the same major and minor version. `Disable` requires the exact patch. See the [application contract](docs/application-contract.md#net-host-commands) for policy restrictions. The container manifest may override the unit’s `DOTNET_ROLL_FORWARD`. Containerizer uses the effective value when checking patch requirements.

Explicit commands use `SIGTERM` and receive the environment entries selected by `--daemon-environments`.

### Runtime and native library requirements

With a generated or supplied main service, Packager writes [`.application`](docs/application-contract.md) at the installation root. Reserve this path even for file-only packages. Packaging without a service omits the document and rejects `--runtime` and `--libraries`.

`--runtime` and `--libraries` accept the same case-insensitive names and aliases as a Containerizer manifest. Packager writes `--runtime:Py` and `"--libraries:CPP;stdc++"` as `"runtime": "python"` and `"libraries": ["libstdc++"]`. Aliases apply only to declarations. Use the actual executable in the startup command, such as `python3 -m worker`.

- Use `java` (`jre`), `nodejs` (`node`), `python` (`py`, `python3`), `dotnet` (`net`) or `aspnetcore` (`aspnet`). Version constraints are optional. For Java, Node.js and Python, one or two components select a version line. Three or four require an exact match. For example, `java@21.0.13` excludes `21.0.13.1`. For .NET, use the entry framework’s major.minor line or its declared minimum patch. Use `provided` without a version when the application or base image supplies the runtime.
- Use `glibc`, `libgcc`, `libstdc++` (`cpp`, `stdc++`), `libatomic`, `libunwind`, `openssl`, `zlib`, `zstd` or `icu` for extra libraries. A static executable with no external requirements can omit both options.
- Packager checks the installed entry and explicit requirements offline. The target host supplies the runtime and libraries. Declare distribution package relationships separately with `--dependencies`. For [Containerizer](../containerizer/README.md), select the runtime explicitly in the application section. For the JAR above, `runtime=java` selects the 21 line and `libraries=libgcc` adds to the packaged requirements.

With `--runtime:java` or `--runtime:jre`, use `java [options] -jar file.jar [args]` for the main service. For example, `java -Xmx256m -jar server.jar --port 8080` works in both supplied and generated units. Include the executable JAR in the package. Packager rejects `java com.example.Main -jar server.jar` because it launches a class and passes `-jar` to the application. See [Java launch options](docs/application-contract.md#java-entry).

### Locating the .NET host

When `--daemon-command` is omitted, Packager looks for the host assembly in the following order.

1. `<source>/<name>.dll`
2. The only `.exe` under `<source>`, converted to the same-named `.dll`
3. `<source>/bin/<compilation>/<framework>/<name>.dll`
4. The only `.exe` under `<source>/bin/<compilation>/<framework>`, converted to the same-named `.dll`

Steps 3 and 4 require nonblank `framework` and `compilation` values. If no host is found, Packager reports the lookup failure and continues without a service. A package with migration artifacts requires a detectable host, an explicit command, an existing service file, or `--daemon:none`.

Packager uses the installed DLL path after applying aliases and exclusions. `--daemon-directory` changes only the working directory. For example, with `--daemon-directory:bin` and `example.dll:bin/example.dll`, the command is `dotnet /opt/zongsoft/server/bin/example.dll` for an installation root of `/opt/zongsoft/server`. Install the matching `example.runtimeconfig.json` alongside the DLL for a framework-dependent container application.

Once a candidate is found, the DLL must exist and have a single DLL target under the installation root. For multiple copies, use `--daemon-command` to choose one. Automatic services retain `SIGINT` and `DOTNET_NOLOGO=true`. A generated command looks like this.

```ini
ExecStart=dotnet /opt/zongsoft/hosting/web/Zongsoft.Hosting.Web.dll
```

### Listening addresses

The application reads listener addresses and HTTPS certificates from its runtime configuration. Packaging preserves application startup arguments. Supply declarations through configuration instructions; see [Application network bindings](#application-bindings).

### Service environment variables

For generated services, variable names use ASCII letters, digits and underscores and cannot start with a digit. Values must be free of control characters and leading or trailing whitespace. Packager quotes and escapes each assignment as needed. For example, `LABEL=two words` produces `Environment="LABEL=two words"`. Each variable gets its own line.

Packager includes an existing `.service` unchanged. For use with Containerizer, follow the [environment rules for packaged services](../containerizer/README.md#environment-variables-in-packaged-services).

Values of the variables listed in `--daemon-environments` are written to the generated service's `Environment=`. The Web host's [pack.cmd](https://github.com/Zongsoft/hosting/blob/main/pack.cmd) uses it for `Environment`, `DOTNET_ENVIRONMENT`, and `ASPNETCORE_ENVIRONMENT`. This Bash example specifies the framework explicitly; the root script accepts an override or resolves it from variable providers:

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

Values can come from extra command options (as above), environment variables, or `.env` files; see [Variables](#variables).

## Lifecycle scripts

Lifecycle scripts run on the target host during installation and removal.

### Main hooks

| Stage | Before | After |
| --- | --- | --- |
| Install | `--installing:<text-or-file>` | `--installed:<text-or-file>` |
| Uninstall/remove | `--uninstalling:<text-or-file>` | `--uninstalled:<text-or-file>` |

A main hook can be a source-relative file path, an absolute file path, or inline script text; see [Text sources](#text-sources).

### Pre and post snippets

Each main hook accepts file-based pre and post snippets, all empty by default:

| Main hook | Pre-files option | Post-files option |
| --- | --- | --- |
| `--installing` | `--preinstalling:<paths>` | `--postinstalling:<paths>` |
| `--installed` | `--preinstalled:<paths>` | `--postinstalled:<paths>` |
| `--uninstalling` | `--preuninstalling:<paths>` | `--postuninstalling:<paths>` |
| `--uninstalled` | `--preuninstalled:<paths>` | `--postuninstalled:<paths>` |

Separate multiple paths with `;` or `|`. Pre/post options accept file lists only, not inline text or `text:`.

### Default scripts

When no scripts are supplied, defaults are generated. For packages with a systemd service they:

- stop the service before installation and removal;
- create or remove the `/etc/systemd/system/<service>` symlink and reload systemd;
- enable the service after installation;
- remove the install directory after uninstallation.

### Stage differences by format

| Format | When the uninstall lifecycle runs |
| --- | --- |
| Debian | `prerm` enters the uninstall lifecycle only for `remove` or `deconfigure`; `postrm` finishes it only for `remove` or `purge`. |
| RPM | `%preun`/`%postun` run only when the final installed instance is removed (`$1=0`); the payload is kept while an instance remains. |
| tar | Explicit `install.sh`/`uninstall.sh`; the generated uninstaller removes only the resolved `TARGET` path. |

> 🚨 **Warning:** Generated lifecycle scripts can stop or enable services and remove the application install directory during uninstall. Review the generated scripts and target paths before running them on a host.

### Text sources

Summary, description, and the four main hooks share one resolver:

| Form | Interpretation |
| --- | --- |
| `file:<path>` | Reads the file explicitly (relative to source). |
| `text:<text>` | Keeps the literal text after the colon. |
| No prefix | Expands package variables first. An existing source-relative file is read; multiline values are text; an obviously missing file path fails; anything else is text. |

File contents are used as-is: they are neither expanded nor interpreted as another path. Put shell expressions in a file or a `text:` value.

## Web hosting configuration

`--web:nginx[:filepath]` reads an INI `web.profile` (in the source directory by default), handles imports through [Zongsoft.Core](https://github.com/Zongsoft/framework/tree/main/Zongsoft.Core)'s [Profile](https://github.com/Zongsoft/framework/blob/main/Zongsoft.Core/src/Configuration/Profiles/Profile.cs), and generates `.web/nginx/<PackageName>.conf` below the install root. A minimal `web.profile`:

```ini
[api]
host = api.example.com
bind!legacy = http://*,http://[::]
server = http://app:8069
```

Omit server to combine packaged application bindings automatically; use an alias to restrict selection or an explicit URL for a remote backend. HTTP and native gRPC are routed independently. Adjust site settings for your environment.

Static frontends use `root = file:/opt/example/www` instead of `server`. The directory is an absolute target-machine path. Static and proxy targets inherit and replace one another as a whole. Explicit child `server` settings can forward API paths while Nginx serves the remaining files. Static routes use `index.html` and return 404 for missing files. They support the same `--daemon:none` installation and Nginx activation pipeline.

### Payload and conversion are independent

`--web` only converts; it does not decide whether the input `*.profile` file is packaged. Positional arguments and `--exclude` keep that responsibility. For example, `--exclude:*.profile` excludes the input file without preventing Nginx generation.

| `--web` value | Behavior |
| --- | --- |
| omitted, empty, or `none` | No Web configuration |
| `nginx` | Generates Nginx configuration |
| `iis` | Reserved, not implemented |

### Activation at install time

| Scenario | Behavior |
| --- | --- |
| Bare-metal install (default) | Creates the system loading link and validates the configuration; reloads Nginx if running, never starts a stopped one. |
| Container build | Pass `HOSTER_WEB_ACTIVATION=0` to installation to disable activation, then collect `.web/nginx/*.conf` from the known install root. |
| Ordinary removal | Deletes `.web`. |

`HOSTER_WEB_ACTIVATION` accepts `0`/`1` and case-insensitive `false`/`true`; an explicit empty value is invalid. Configuration files are still delivered when activation is disabled.

> 💡 **Tip:** See the [Web configuration guide](docs/web.md) for field scopes, defaults, and inheritance; complete examples of matching, certificates, load balancing, health checks, native settings, variables, and container builds; and the modules and minimum versions required by active checks and cookie affinity.

## Migration artifact integration

Migrations (schema and data changes for databases, storage, and similar resources) are prepared in advance by the independent [migrator tool](../migrator/README.md). The packager only includes an already generated **migration archive** and its **launcher script**: it does not parse `.migration`/`.ini`, SQL, or execution plans, and does not carry a native executor.

Enable it with `--migration:<name-or-path>`. For a source at `hosting/web/default/` and artifacts in `hosting/.migration/`, specify `--migration:zongsoft`. Omitting the option or supplying an empty value disables migration integration.

### Artifact names

Artifacts are located by the package's **final** _**E**dition_, _**V**ersion_ number, platform, and architecture, including values obtained from the source `.edition` manifest or `.version` identifier and the default x64. The _**E**dition_ segment is omitted when absent. For enterprise, 1.0.0, and Linux x64:

```text
zongsoft-enterprise(migrate)@1.0.0_linux-x64.tar.gz
zongsoft-enterprise(migrate)@1.0.0_linux-x64.sh
```

- The file stem is `<name>[-<edition>](migrate)@<version>_<RID>`, using the name verbatim and omitting `-<edition>` when absent. Supply the generator's `--name` without the automatic `(migrate)` marker.
- Do not include an _**E**dition_, _**V**ersion_ number, RID, extension, wildcard, or path list in the value.
- The migration name may differ from the host name, but _**E**dition_, _**V**ersion_ number, and RID must match.
- The target platform and architecture determine the RID. With `--platform:Linux --architecture:Arm64 --runtime:jre@21`, Packager looks for migration files whose stem ends in `_linux-arm64` and records `java@21` as the application runtime in `.application`.

### Lookup locations

Lookup starts from the final `--source` directory, not the command working directory:

| Form | Search scope |
| --- | --- |
| Bare name, e.g. `zongsoft` | From source up through the filesystem root. Each level checks the directory itself, then its direct `.migration/` child, before moving up; other child directories are not searched. |
| Contains `/` or `\`, e.g. `./zongsoft` | Only the explicit directory. Relative paths resolve from `--source`; absolute paths are used directly. `./zongsoft` searches only the source directory. |

Matching rules:

- Lookup moves to the next location only when **both** the archive and the script are absent.
- Finding only one fails immediately with the full path of the missing companion.
- A complete pair is validated immediately (archive metadata and RID); a validation failure stops lookup.
- Both files must come from the same directory; pairs are never combined across directories, and other _**E**ditions_, _**V**ersion_ numbers, or architectures are never substituted.
- If the root is reached without a pair, the error lists the expected names and checked directories, including each `.migration/`.

### Packaging and installation behavior

- Both files are copied unchanged into the install root's `.migration/`; the archive is not unpacked while packaging. At runtime the launcher extracts the archive into a temporary directory. The plan is at its root and the executor and native libraries are in `.library/`. The script has mode `0755` and the archive `0600`. Payload collisions fail packaging.
- At installation, the generated hook runs `apply` with `/var/lib/<package-name>/packager` as the state directory; a failed migration prevents the service from starting.
- systemd `ExecStartPre` runs `check`, which compares the package plan fingerprint with the local `ready` completion marker; it does not inspect live database or bucket state.
- Migration also runs without a daemon; DESTDIR staging skips lifecycle hooks; uninstallation preserves migration state, databases, and buckets.
- For the shell utilities and runtime requirements on Linux, see the [Migrator guide](../migrator/README.md).

> 🚨 **Warning:** Installing a package with migration artifacts runs `apply` and may create or change databases, users, permissions, and Amazon S3 buckets. Back up production data and validate the package in staging before installation.

## Variables

The tool explicitly enables Core variable fallback: named references search their namespace, its parents and global, querying every source in priority order at each level before allowing declared option defaults. Unqualified references remain `${name}`, and a found null or empty value stops fallback.

Option values and entry arguments can reference variables in either of the Core template syntax:

```text
${name}
${namespace:name}
```

Variable names use Core identifiers; configuration and command options ignore case, while environment names follow platform rules (case-insensitive on Windows, case-sensitive on Unix/Linux). Namespaces use dot-separated identifiers. Command-option dots and hyphens become underscores. `Variables.Environments()` reads the default namespace live without rewriting environment names or values.

### Lookup order

Global variables are queried in this priority order; the first match wins, including empty values:

1. Explicit command options, including extra options such as `--Environment:Production`
2. The source directory's direct `.env`, including explicit `#@import` files
3. System environment variables
4. Descriptor defaults, queried by Core only after all ordinary sources miss

All variables, including `framework`, use the first successful lookup: null, empty strings, false and zero never trigger fallback to a lower source. Only a missing value continues lookup. Operations requiring a valid value validate it and report an error when they cannot proceed.

`.env` rules:

- `--source` is resolved and fixed from the environment and options before `.env` files load. `.env` cannot determine or redirect source, and no parent, child or separate invocation directory is searched. Other files load only through explicit `#@import` directives, relative to their declaring file; later declarations override earlier ones.
- Files are read with [`Profile.Load`](https://github.com/Zongsoft/framework/blob/main/Zongsoft.Core/src/Configuration/Profiles/Profile.cs), supporting INI and `#@import`. Root entries use the default namespace; section levels form dot-separated namespaces and entry dots/hyphens become underscores. For example, `access_key=example` under `[io rustfs]` creates `io.rustfs:access_key`, and root `environment=Development` creates `environment`.
- Missing files are skipped; read or parse failures stop packaging.
- Variables are isolated per invocation and never modify the process environment.

### Expansion rules

- Variables expand lazily and recursively: unused invalid references do not block packaging, while referenced unknown, cyclic, or over-64-level references fail.
- Option text is kept until used. After `source` is located, explicit `name`, `edition`, and `version` expand before validating the source `.edition` manifest or `.version` identifier and converting the version; `platform`, `architecture`, `overwrite`, and `writeback` also expand before conversion.
- `name`, `edition`, and `version` come only from the source `.edition` manifest or `.version` identifier and explicit identity options; same-named environment or `.env` variables never replace the identity, although explicit options may reference `.env` variables. Identity values available only from the source `.edition` manifest or `.version` identifier cannot locate that source directory.
- The final identity and resolved `source` and `output` override same-named values in the collection.
- `--migration` requires explicit activation. Both `--overwrite` and `--writeback` accept values from `.env` or the environment, with command-line values taking priority.

Pass a literal `${APP_VERSION}` for the packager to expand (use single quotes in Bash to prevent shell expansion), or let the shell expand values directly:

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

### Common variables

| Variable | Meaning |
| --- | --- |
| `name`, `version`, `edition` | Package identity and optional release edition |
| `platform`, `architecture` | Target operating system and processor architecture |
| `runtime`, `libraries` | Optional runtime and native library requirements declared by the application |
| `framework`, `compilation` | Target .NET framework and build configuration |
| `source`, `output` | Normalized source and package output directories |

## Package formats

All three formats share application metadata and payloads, encoded through each format's native fields and extensions. See [Application metadata](#application-metadata) for field mappings and remaining format differences:

| Format | Container | Installed by |
| --- | --- | --- |
| `.tar.gz` | gzip-compressed PAX tar with a same-named `.sh` installer | Running the `.sh`, or `install.sh` after extraction |
| `.deb` | `ar` container with `debian-binary`, `control.tar.gz`, and `data.tar.gz` | System package manager (e.g. `dpkg`) |
| `.rpm` | RPM lead/signature/header metadata plus a gzip-compressed `newc` cpio payload | System package manager (e.g. `rpm`) |

Debian/RPM payloads use automatically cleaned temporary files and streaming digests instead of assembling the whole package body in memory, so reserve temporary disk space. See [payload streams](docs/implementation.md#payload-streams-and-directory-entries).

Inspect a package before installing it. The listing and metadata commands below are read-only and do not run lifecycle scripts.

### `.tar.gz`

The tar command produces a `.tar.gz` archive and a same-named `.sh` installer. The archive contains the application files, optional root-level entries under `.root/`, and executable `install.sh` and `uninstall.sh` scripts that merge the lifecycle scripts.

The archive records the following metadata as PAX global attributes. All attributes remain readable after the archive is renamed and add no installed files or command options:

| Attribute | Meaning |
| --- | --- |
| `Packager` | Generator identity, `Zongsoft.Tools.Packager@<assembly-version>`, independent of the application version. |
| `PackageName` | Application name with the optional Edition suffix. The main unit name is independent. |
| `PackageSize` | Sum of payload file sizes in bytes, including generated payload files and root-level files, excluding tar headers and `install.sh`/`uninstall.sh`; not filesystem disk usage. |
| `Version` | Final application version, matching the generated `.version`. |
| `Architecture` | Target CPU architecture from `--architecture` (default `x64`), using the same lowercase value as the filename, such as `x64`, `arm64`, `x86`, or `arm`. |
| `Manufacturer` | Software manufacturer; defaults to `Zongsoft` when null or empty, while whitespace-only values are retained. |
| `Maintainer` | Package maintainer, separate from the generator identity in `Packager` and software manufacturer in `Manufacturer`. |
| `Homepage` | Project home page. |
| `License` | Application license expression or name. |
| `Summary` | Summary, falling back to the title and then the application name when blank. |
| `Description` | Full description, falling back to the effective summary when blank; Unicode and line breaks are preserved through the text escaping described below. |
| `InstallPath` | Default installation path; installation-time overrides still apply where supported. |
| `Dependencies` | Validated dependency declarations in the shared input syntax, with required groups separated by `; `; informational only. |
| `Category` | Explicit package category, without Debian or RPM default categories. |

Blank optional values (`License`, `Homepage`, `Maintainer`, `InstallPath`, `Dependencies`, and `Category`) are omitted. PackageSize includes the generated .bindings file (38 bytes for the empty document). No `BuildTime` attribute is written.

The .NET PAX writer rejects literal line breaks in attribute values. `Summary` and `Description` therefore escape backslashes, carriage returns, and line feeds as `\\`, `\r`, and `\n`, respectively; readers must decode these sequences to restore the original text. Other attributes retain their existing plain-text representation.

Inspect the contents:

```bash
tar -tzf ./.packages/Zongsoft.Hosting.Web@1.0.0-x64.tar.gz
```

> 🚨 **Warning:** The installation commands below use `sudo` to run the generated installer, which can write system paths and manage services. Stage with `DESTDIR` or test on a staging host first.

| Action | Command |
| --- | --- |
| One-step install | `sudo sh ./.packages/Zongsoft.Hosting.Web@1.0.0-x64.sh` |
| Extract and install | `tar -xzf ./.packages/Zongsoft.Hosting.Web@1.0.0-x64.tar.gz && sudo ./install.sh` |
| Install into a staging directory | `DESTDIR=/tmp/stage ./install.sh` |
| Override the install path | `sudo env INSTALL_PATH=/srv/zongsoft/web ./install.sh` |
| Uninstall | `cd /opt/zongsoft/hosting/web && sudo ./uninstall.sh` |

Overriding the install path applies only to packages without migration artifacts. With migration artifacts the install path is fixed when the package is built; set `--install-path` at packaging time instead.

### `.deb`

Inspect the metadata and payload:

```bash
dpkg-deb --info ./.packages/Zongsoft.Hosting.Web@1.0.0-x64.deb
dpkg-deb --contents ./.packages/Zongsoft.Hosting.Web@1.0.0-x64.deb
```

> 🚨 **Warning:** Installing with `dpkg` runs package lifecycle scripts as a privileged operation. Review the scripts and test on a staging host first.

```bash
sudo dpkg -i ./.packages/Zongsoft.Hosting.Web@1.0.0-x64.deb
```

Root-level entries under `/etc/` are written to Debian `conffiles` metadata.

### `.rpm`

Inspect the metadata, payload, and lifecycle scripts:

```bash
rpm -qip ./.packages/Zongsoft.Hosting.Web@1.0.0-x64.rpm
rpm -qlp ./.packages/Zongsoft.Hosting.Web@1.0.0-x64.rpm
rpm -qp --scripts ./.packages/Zongsoft.Hosting.Web@1.0.0-x64.rpm
```

> 🚨 **Warning:** Installing with `rpm` runs package lifecycle scripts as a privileged operation. Review the scripts and test on a staging host first.

```bash
sudo rpm -Uvh ./.packages/Zongsoft.Hosting.Web@1.0.0-x64.rpm
```

Root-level entries under `/etc/` are marked as RPM configuration files.

### Application metadata

`--homepage` identifies the application's home page. `--manufacturer` identifies the software manufacturer, while `--maintainer` identifies the package maintainer. The variables `homepage`, `manufacturer`, and `maintainer` follow the usual defaults → environment → source `.env` (including explicit imports) → explicit options order. Manufacturer values that resolve to null or an empty string use `Zongsoft`; a value consisting only of whitespace does not use the default.

| Application field | tar.gz PAX global attribute | deb control field | rpm main-header tag |
| --- | --- | --- | --- |
| Package name | `PackageName` | `Package` | `NAME` (1000) |
| Application version | `Version` | `Version` | `VERSION` (1001) |
| Generator identity | `Packager` | `Packager` (custom) | `RPMVERSION` (1064) |
| Payload bytes | `PackageSize` | `PackageSize` (custom); also `Installed-Size` in KiB | `SIZE` (1009), or `LONGSIZE` (5009) above the 32-bit limit |
| CPU architecture | `Architecture` | `Architecture` | `ARCH` (1022) |
| Manufacturer | `Manufacturer` | `Manufacturer` (custom) | `VENDOR` (1011) |
| Maintainer | `Maintainer` | `Maintainer` | `PACKAGER` (1015) |
| Homepage | `Homepage` | `Homepage` | `URL` (1020) |
| License | `License` | `License` (custom) | `LICENSE` (1014) |
| Summary | `Summary` | First line of `Description` | `SUMMARY` (1004) |
| Full description | `Description` | Continuation lines of `Description`; synopsis if absent | `DESCRIPTION` (1005) |
| Default installation path | `InstallPath` | `InstallPath` (custom) | Application string tag `1000003`; legacy `DEFAULTPREFIX` (1056) retained |
| Dependencies | `Dependencies` | `Depends` | `REQUIRENAME` / `REQUIREFLAGS` / `REQUIREVERSION` (1049 / 1048 / 1050) |
| Category | `Category` | `Section` | `GROUP` (1016) |

Summary selects the first nonblank value from `Summary`, `Title`, and application name in every format. A blank description falls back to that summary. Debian writes a single-line synopsis and a separate long description when it differs; multiline summaries are flattened to one line. Long descriptions normalize line endings to LF, preserve internal indentation, and encode blank lines as ` .`. Tar uses the escaping described above; RPM retains literal text.

Architecture names follow the target format: for example, `x64` / `amd64` / `x86_64`, and `arm64` / `arm64` / `aarch64`. `PackageSize` always means payload file bytes, not compressed package size or filesystem allocation. Debian retains its native `Installed-Size` estimate, rounded up to KiB with a minimum of 1; the additional byte field avoids losing precision, including the generated .bindings file. RPM size queries should use `%{LONGSIZE}`, which also reads packages storing the 32-bit `SIZE` tag.

Blank license and homepage values are omitted in every format. Debian requires `Maintainer` and uses `Unknown` when blank; tar and RPM omit a blank maintainer. A blank category is omitted in tar, while Debian uses `utils` and RPM uses `Applications/System`. These defaults and Debian whitespace normalization are format differences.

Dependencies express the same input constraints through each format's syntax; RPM also records package-manager capabilities as `rpmlib(...)` requirements. Tar declarations are informational and have no dependency solver. Native `Provides`/`Conflicts` and Debian `Replaces`/`Breaks`/`Recommends`/`Suggests` retain their existing format-specific semantics.

RPM additionally records `RELEASE`, `OS`, `BUILDTIME`, `BUILDHOST`, file digests, payload details, and integrity headers; Debian has `Priority` and `conffiles`; tar has PAX entry attributes and installer scripts. These container and package-manager fields are not duplicated across formats. No `BuildTime` is added to tar or Debian. Application name and Edition remain in the generated `.version`; `Title` supplies the summary fallback, while `Framework` is not a separate package-header field.

The current RPM `newc` payload supports at most `4 GiB - 1` bytes per file and rejects larger files before publication. Total payload and archive sizes use 64-bit RPM tags when necessary. This limit belongs to the selected payload encoding, not a lack of 64-bit size metadata in RPM.

`dpkg-deb --info` and `rpm -qip` are formatted summaries. Inspect the full Debian stanza with `dpkg-deb -f <package.deb>`; inspect registered RPM fields with `--queryformat`. The unregistered RPM installation-path tag requires a header reader that knows application tag `1000003`; listener bindings are read from the payload's .bindings file. Modern RPM does not recognize the deprecated `DEFAULTPREFIX` name in queries. These path fields describe the built-in installation path and do not mark the package as relocatable.

Debian text fields follow the existing normalization rules: surrounding whitespace is trimmed, and a whitespace-only manufacturer field is omitted. Tar and RPM retain the manufacturer value. These fields are format metadata and add no installed files.

### Packager version metadata

Every package records the identity of the packager that built it, logically `Packager:Zongsoft.Tools.Packager@<assembly-version>`. The value is read from the packager's own assembly, is independent of the application version, and needs no extra option.

| Format | Location | How to read |
| --- | --- | --- |
| tar.gz | PAX global extended attribute `Packager` | A PAX-aware reader, e.g. Python `tarfile` `pax_headers["Packager"]` |
| deb | `Packager` field of `control` in `control.tar.gz` | `dpkg-deb -f <package.deb> Packager` |
| rpm | `RPMVERSION` string tag (1064) in the main header | `rpm -qp --queryformat '%{RPMVERSION}\n' <package.rpm>` |

The RPM `PACKAGER` tag (1015) holds the `--maintainer` value. This metadata lives in format headers; it adds no install-directory files and does not change `.version` or `migration.json`.

## Recommended workflow

1. **Prepare the application.** Build the application and deploy its plugins, use the application directory itself as `--source`, and select the required binaries, configuration, plugins, and static files with positional arguments; no staging directory is needed. When packaging every file, keep the output directory outside the source so older packages cannot become payload.
2. **Choose the payload.** Without positional entries, every file under `--source` is included. For a smaller, reviewable package, list files and directories explicitly and use `--exclude` for files that must stay out.
3. **Verify the package identity.** Check `--name`, `--version`, the optional `--edition`, platform, and architecture; confirm the generated service identifier, `--install-path`, and application listener configuration match the target environment.
4. **Inspect the output.** Use `tar -tzf`, `dpkg-deb --info`/`--contents`, or `rpm -qip`/`-qlp`/`-qp --scripts`; for service-managing packages, also review lifecycle scripts and the systemd unit.
5. **Validate in staging.** Test installation, service startup, configuration paths, and removal, using `DESTDIR` with tar packages or a disposable host. Record environment-specific configuration instead of relying on production-only conditions.
6. **Release to production carefully.** Back up application data and confirm recovery steps first. With `--migration`, installation runs migrations that may change databases and Amazon S3 buckets; keep the same migration state directory across package versions.

> 💡 **Tip:** `--overwrite` only replaces existing package files in the output directory; it never overwrites or updates an installed application.

> 🚨 **Warning:** A successful build only means the package files were created. It does not prove the package installs on the target or that the application starts.

## Troubleshooting

| Message | Cause and fix |
| --- | --- |
| `The '<path>' directory does not exist.` | After variable expansion and normalization, `--source` points to a missing location. |
| `The source path '<path>' does not exist.` | A positional entry matched no existing file, directory, or glob. |
| `A valid nonzero --version or selected source version is required. Source: <path>` | No valid command-line version number or version number from the source `.edition` manifest or `.version` identifier, or the version number is zero; text that is not a version number fails after expansion, before selecting a version from the source `.edition` manifest or `.version` identifier. |
| `The daemon host location failed.` | No startup command was supplied and .NET host lookup failed. Specify `--daemon-command`, include an existing unit with `--daemon:<file.service>`, or disable the service with `--daemon:none`. |
| `The output file '<path>' already exists. Use --overwrite to replace it, or choose another --output directory.` | Names the conflicting package or tar installer. Add `--overwrite` to replace it, or choose another `--output`; without overwrite, existing artifacts stay unchanged. |

## Building from source

Run these commands from the `packager` directory of the tools repository.

| Task | Command |
| --- | --- |
| Restore and build | `dotnet restore Zongsoft.Tools.Packager.slnx`<br>`dotnet build Zongsoft.Tools.Packager.slnx -c Release` |
| Run regression tests | `dotnet test test/Zongsoft.Tools.Packager.Tests.csproj` |
| Cake build (includes local packing) | `dotnet cake --target=build --compilation=Release` |
| Cake test (default target) | `dotnet cake --target=test --compilation=Release` |

- Cake passes the same `--compilation` configuration to restore, build, and test.
- Debug references the local [Zongsoft.Core](https://github.com/Zongsoft/framework/tree/main/Zongsoft.Core) build output; Release uses the [NuGet package](https://www.nuget.org/packages/Zongsoft.Core) declared by the project, and the test project follows the main project.
- See the [repository guide](../AGENTS.md#代码规范检查) for code style checks and resource generation.

## Related documents

- [Web configuration guide](docs/web.md): full `web.profile` syntax, Nginx mapping, and installation behavior.
- [Implementation notes](docs/implementation.md): internal design, packaging pipeline, and format-level details.
- [migrator tool](../migrator/README.md): builds migration archives and launcher scripts.

## License

This project is licensed under the [MIT](https://github.com/Zongsoft/tools/blob/main/LICENSE) license.

<a id="application-bindings"></a>

## Application network bindings

Declare configured listeners with `<?zongsoft.tools.binding ...?>` in the `.option` files you ship. Web ingress can discover these declarations, and Containerizer can use them to publish host ports. The instruction does not start servers or change application listeners.

The generated `.bindings` file is UTF-8 JSON. Combined protocols appear as readable text such as `grpc+http2`, with the `+` sign preserved literally.

### Web and gRPC

This configuration declares an ordinary Web root and an OTLP gRPC region:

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

| Value | Origin and use |
| --- | --- |
| `8069`, `4317` | The runtime URLs specify the Web and OTLP receiver ports. |
| `*` | An IPv4 wildcard; declare `[::]` separately for IPv6. |
| `/`, `/opentelemetry` | The Web URL defaults to the root; the OTLP URL supplies its literal base path. |
| `http1`, `grpc+http2` | Each item's `Protocols`; the latter declares only gRPC, without ordinary HTTP routes. |
| Default aliases | `kestrel/endpoints/http` and `kestrel/endpoints/telemetry`, from the configuration paths. |
| Named aliases | `name=kestrel` also adds `kestrel` and `kestrel/http` or `kestrel/telemetry`. Selecting the shared alias may be ambiguous. |

Use this `web.profile` to route both request categories automatically:

```ini
[api]
host = api.example.test
bind = http://*:8080
nginx:http2 = on
```

Ingress port `8080` comes from the profile and is independent of application ports `8069` and `4317`. Ordinary HTTP reaches Web; gRPC requests under `/opentelemetry/<full-service-name>/<method>` reach the receiver. Paths and query strings are preserved. Unmatched gRPC does not fall back to Web. A plugin with its own listener supplies its own declaration; Controllers, OpenAPI and SignalR sharing the host listener need no separate binding.

Set `server = kestrel/http` to select a unique alias, or `server = https://upstream.example.test:9443/orders` for a remote HTTP upstream. Remote gRPC uses `grpc://` or `grpcs://` with an explicit port. See [Web hosting](docs/web.md) for ingress, certificates, paths and upstream policies.

### Instruction attributes

| Attribute | Usage |
| --- | --- |
| `path` | Required. An exact configuration path or trailing `/*` for immediate children. `/` selects the root. This is neither XPath nor recursive expansion. |
| `template` | Required. A complete listener URL template, such as `${this.Url}`. |
| `protocols` | Optional. A capability template such as `${this.Protocols}`, or a constant such as `tcp`. Omission does not add HTTP versions. |
| `name` | Optional additional alias. Collection selections also add `name/child-key`; configuration path aliases remain available. |
| `filter` | Optional. Select candidates before reading addresses and protocols. |
| `separators` | Address-result separator characters, default `,;\|`. An explicit nonempty value replaces the defaults. Protocol lists always use commas. |
| `required` | Default `false` allows no results; `true` requires at least one valid result from this declaration. Both reject errors in selected items. |

The instruction name is case insensitive; examples use the complete lowercase name. It can appear at the file level or inside an XML element. `path` always starts at the configuration root. Unknown or duplicate attributes, missing selected fields, invalid URLs, empty address items, unresolved expressions, conflicting protocols and invalid Settings text stop packaging.

### Templates, settings and filters

`this` is the read-only view of the current item selected by `path` and accepted by `filter`, using this file's configuration after its explicit imports finish. The only template root variable is `this`, matched case-insensitively.

| Expression | Source |
| --- | --- |
| `${this.Url}` | The current candidate's `Url`. |
| `${this.Network.Address}` | Its `Network/Address` child. |
| `${this['/Network/Address']}` | The root of this file and its explicit imports. |
| `${this.Settings['urls']}` | The `urls` key parsed from its `Settings` text. |
| `${this.Settings[this.Key]}` | Read the current item's `Key`, then use its value as a key in that item's `Settings` text. |
| `tcp://${this.Value['address']}` | The `address` setting in `Value`, prefixed with `tcp://`. |

Quote fixed settings keys, as in `['urls']`. Expressions read only the selected configuration view; they do not read the build machine's environment or missing fields from unrelated packaged files.

Filters use the [deployer syntax](../deployer/README.md#filtering): `Enabled` tests presence, `Enabled:true` tests a value, `!Enabled | Enabled:true` enables missing values, and `Driver:prometheus,custom` accepts either value. `&` and `|` evaluate left to right, without grouping parentheses. Write `&amp;` inside XML attributes. Filter field references also support `/Server/Enabled` and `Settings[enabled]`.

In `.option.template`, escape expressions intended for Packager as `\${this.Url}` or `\${this.Protocols}`. Deployer removes that escape and produces `${...}` in the final `.option`. Deployment variables in the runtime configuration are evaluated normally:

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

`${web:url#xml}` comes from deployment variables and is escaped for an XML attribute. `\${this.Url}` survives in the generated configuration for packaging to read that final value. Do not ship an unevaluated `.option.template` as a finished configuration.

### Prometheus, multiple addresses and non-HTTP listeners

Prometheus reads complete scrape URLs from the same runtime settings:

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

`Driver` selects the exporter. Settings quotes retain the semicolon inside `urls`; the evaluated value then splits into two addresses. Both `9464` and `/metrics` come from the URLs; `http1` explicitly describes this scrape server. These are alternative addresses for one service, not two load-balancing instances. `totalSuffix` and `cacheDuration` do not affect bindings. Outbound OTLP targets are not listeners. Container access requires a listener reachable on the container network.

The following fields and instructions must match the shipped server configuration. Ports are example configuration values, not tool-inferred defaults:

| Service and input | Instruction attributes | Result and boundary |
| --- | --- | --- |
| Garnet: `Externals/Garnet/default/Value=address=0.0.0.0:6379` | `name="garnet" path="Externals/Garnet/default" template="tcp://${this.Value['address']}" protocols="tcp" required="true"` | `6379/tcp`; the plugin must select settings named `default`. Authentication, TLS and persistence remain Garnet configuration. |
| MQTT: `Messaging/Mqtt/Server`, `enabled=true`, `url=tcp://0.0.0.0:1883` | `name="mqtt" path="Messaging/Mqtt/Server" filter="enabled:true" template="${this.Url}" protocols="tcp"` | `1883/tcp`; ship and enable the daemon plugin. This declares neither WebSocket nor TLS. |
| OPC UA: `Externals/Opc/Server`, `enabled=true`, `urls=opc.tcp://0.0.0.0:4840/FactoryA` | `name="opc" path="Externals/Opc/Server" filter="enabled:true" template="${this.Urls}" separators="," protocols="opc.tcp"` | `4840/tcp`, retaining `/FactoryA`. `Discovery` is a registration target, not a listener. |
| UDP: `Network/Receiver/Url=udp://0.0.0.0:9000` | `name="receiver" path="Network/Receiver" template="${this.Url}" protocols="udp"` | `9000/udp`; no extra TCP mapping or HTTP proxy. |

Declare ZeroMQ's four roles separately rather than combining their URLs:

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

Control, Incoming, Outgoing and Discovery supply the ROUTER, XSUB, XPUB and REP listener ports respectively. Reliable mode also requires the selected `Storage` factory. Broadcast-only mode can omit both Control and Storage. Discovery returns ports and clients reuse the discovery host, so all roles must be available through the same published host with unchanged port numbers; arbitrary NAT port translation is not implied.

### Protocol and path selection

| Declaration | Meaning |
| --- | --- |
| `http1,http2` | Two ordinary HTTP version capabilities. |
| `grpc` or `http2+grpc` | Equivalent to `grpc+http2`. |
| `http2,grpc` | Ordinary HTTP/2 and gRPC, matched separately. |
| `protobuf` | `protobuf+http`, without a concrete HTTP version; specify `protobuf+http1` etc. when needed. |
| An `https` URL with `http1,http3` | The same port requires TCP and UDP. HTTP/3 requires HTTPS. |
| A `tcp` URL with `protobuf+tcp` | Direct TCP, without automatic HTTP or gRPC conversion. |

Listener URLs support `http`, `https`, `tcp`, `udp` and `opc.tcp`. TCP/UDP require root paths; fixed ports range from 1 to 65535. HTTP/HTTPS default to ports 80/443; other schemes require an explicit port. Userinfo, queries, fragments and Unix socket declarations are rejected. Unknown capabilities are not guessed as TCP.

HTTP base paths match literal path segments, ignoring case and a non-root trailing slash: `/metrics` matches itself and `/metrics/...`, not `/metrics-extra`. The longest range wins within a request category; independent backends claiming the same range conflict. Ordinary HTTP and gRPC match separately. Protobuf encoding does not create a third request category or business path.

### Input scope, imports and diagnostics

Each final packaged `.option` independently reads its explicit `<?import ...?>` chain. Names and directories do not establish runtime-environment precedence. Relative imports use the installed declaring file's directory; absolute imports use the virtual installation filesystem root. In `/opt/demo/web.option`, `./shared.option` and `/opt/demo/shared.option` identify the same file. Excluding it prevents packaging from reading a leftover build-machine copy.

A shared file can supply values, with the binding in its final consumer. If both a base file and an override file contain declarations and are packaged independently, both contribute results: 8069 and 8070 remain two listeners. Equivalent content merges aliases. An alias identifying multiple independent bindings is ambiguous when selected.

Diagnostics identify the declaration file, line/column, configuration path and attribute. Keep credentials out of addresses. Correct the configuration and package again. The generated `.bindings` file is installed at the application root in all three formats, with mode `0644` and a 1 MiB limit. Even no declarations produce a valid empty document. Do not supply a payload at that reserved path or edit generated files manually.

See [Containerizer publication](../containerizer/README.md#binding-publication) for host-port examples and the [implementation reference](docs/implementation.md#binding-document) for the file contract.
