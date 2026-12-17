# The Zongsoft Deployment Tool

![License](https://img.shields.io/github/license/Zongsoft/Zongsoft.Tools.Deployer)
![NuGet Version](https://img.shields.io/nuget/v/Zongsoft.Tools.Deployer)
![NuGet Downloads](https://img.shields.io/nuget/dt/Zongsoft.Tools.Deployer)
![GitHub Stars](https://img.shields.io/github/stars/Zongsoft/Zongsoft.Tools.Deployer?style=social)

[English](README.md) | [简体中文](README.zh-Hans.md)

Terminal colors distinguish warnings, errors and success messages. Redirected output remains plain text on its original stream.

Run `dotnet deploy --help` or `dotnet deploy -h` for common options: the command name is bold cyan, option names are cyan, and placeholders and candidate values are green. Help returns `0` without reading `.env` or processing input files. Once deployment starts, it ends with one elapsed-time line, with the command name and seconds in bold cyan. Failed operations also report elapsed time; timing alone does not indicate success.

-----

## Abstraction

This is an application deployment tool that instructs the deployment tool to copy specific files to the destination location by specifying the deployment file.

It is recommended to define a default deployment file named `.deploy` in the deployment project directory, and the deployment file is a plain text file in `.ini` format.

## Format Specification

The deployment file is a plain text file in `.ini` format, and its content consists of **Section**(`Paragraph`) and **Entry**(`Entry`) enclosed in square brackets, the **Section** part represents the destination directory of deployment.

Sections specify structural directory levels. Entry source and output paths support Core `${...}` template expressions; variables come from command options, environment variables, the source directory's `.env` and its explicit imports and output appsettings.

Each entry consists of **KEY** and **VALUE** parts separated by an equal sign _(`=`)_, and the **VALUE** part is optional.

- The **KEY** part consists of _Parser-Name_ and _Parser-Argument_, separated by a colon _(`:`)_;
	- Omit **_Parser-Name_**, leave it empty, or specify `path` to use the default path parser. Other parsers are `template`, `nuget`, and `delete`/`remove`.
	- **_Parser-Argument_**: Parsed by the specified parser, please refer to _**P**arser **A**rgument_ below for details.

- The **VALUE** part consists of _Output_ and _Filtering_.
	- **_Output_**: Indicates the destination path for deployment. If missing, the destination directory is specified by the **Section**, and the destination file name is the same as the source file.
	- **_Filtering_**: Indicates the preconditions for parsing, please refer to _**F**iltering_ below for details.

### Resolver options

List options in parentheses after the resolver name using `resolver(option1,option2):argument = output <filter>`. Omit the parentheses when there are no options. Resolver and option names are case-insensitive. Options are flags and take no values.

Currently only `path` accepts an option, `required`. For entries that pass their filters, empty, misspelled or unsupported options fail preflight. For example, both `path(requird):app.option` and `delete(required):app.option` fail.

### Parser Argument

#### Path Parser

The default parser is named `path`, and its name can be omitted. It copies the source file indicated by the _Parser-Argument_ to the destination location.

The _Parser-Argument_ represents the path of the source file to be deployed, the source file path supports `*`, `?` and `**` wildcards, the `**` means multi-level directory matching.

For an absolute Windows source path, use `path:D:/dir/files.ext` or `path(required):D:/dir/files.ext`. Without the prefix, the resolver treats the drive letter in `D:/...` as its name. Alternatively, use a path relative to the deployment file or expand the absolute path from a variable.

```ini
[plugins zongsoft data]
path:D:/Zongsoft/framework/Zongsoft.Data/src/Zongsoft.Data.plugin

[plugins zongsoft data mysql]
drivers/mysql/src/Zongsoft.Data.MySql.plugin
```

The `path:` prefix selects the default path resolver; the source path starts after its colon. Relative paths can also use this prefix, such as `path:drivers/mysql/src/Zongsoft.Data.MySql.plugin`. This example references existing plugin files in [framework](https://github.com/Zongsoft/framework/tree/main/Zongsoft.Data) and assumes the deployment file is located in `D:/Zongsoft/framework/Zongsoft.Data`. Adjust the checkout path for your environment.

> 💡 **Tip:** You should generally avoid absolute paths in `.deploy` files. Source paths are resolved relative to the directory containing the deployment file, while destination paths are resolved relative to the host directory or the target directory specified by the deployment options. See the deployment files in [framework](https://github.com/Zongsoft/framework), such as [Zongsoft.Data.deploy](https://github.com/Zongsoft/framework/blob/main/Zongsoft.Data/src/Zongsoft.Data.deploy), for examples.

##### Required and optional inputs

Plain paths and `path:` entries are optional by default. Prefix a path with `path(required):` to have CI check it. This manifest requires the configuration file, the child manifest and at least one plugin file. Deployment can proceed without `local.option`.

```ini
path(required):config/app.json = appsettings.json
path(required):plugins.deploy
path(required):plugins/**/*.plugin
path:local.option
```

`path(required):` uses the same variables, relative paths, renaming and filters as `path:`. For example, `path(required):debug.json = app.json <edition:Debug>` checks the file only when the filter matches. Entries in a child manifest declare their own requirements. Optional `#@import` behavior is unchanged.

Each required glob or directory must yield at least one deployable file or manifest. For `path(required):plugins/*/main.dll`, a match in any one subdirectory is enough. Empty directories, `.env` and zero-byte `_._` placeholders do not count.

#### Template Parser

`template:` reads text and evaluates it with this deployment's Core `TemplateEvaluator`. It uses the same relative paths, glob search, section destinations, and filters as `path:`. An explicit destination name wins; otherwise the final `.template` suffix is removed. Ordinary path copies do not evaluate file content.

```ini
# hosting/daemon/.deploy
template:../.deploy/.shared/app.option.template = Zongsoft.Hosting.Daemon.option

[plugins zongsoft externals aliyun]
template:../.deploy/.shared/Zongsoft.Externals.Aliyun.option.template
```

Templates use Core syntax, with no separate variable or conditional language. `${mysql:server}` inserts raw text; `${mysql:server#xml}` escapes XML text and attributes. `${title#json}` produces a complete JSON value, including quotes for strings; do not add surrounding quotes. `.env` values are strings and `#json` does not infer numeric or Boolean types. There is no general INI/YAML escaping: structure content for the target format. `\${runtime}` emits literal `${runtime}` and `\\` emits one backslash.

```xml
<connection value="${mysql:connection#xml}" />
```

Templates are read as UTF-8 with UTF BOM detection and written as UTF-8 without BOM, preserving line endings. All templates are evaluated before any write or deletion. A missing explicit template, undefined variable, cycle, invalid expression, or changed source prevents execution. A glob with no matches produces no operation.

For templates, default `newest` compares generated content: different content is updated regardless of destination timestamps; identical content is `Unchanged` and keeps its timestamp. `never` preserves existing targets and `alway` writes every time. Ordinary copies still use modification time for `newest`.

`.env` supplies variables only and is excluded from file payloads, including directory searches. Use `*.template` as the template suffix.

#### Delete Parser

The parser name is `delete` or `remove`, which means delete the specified destination file.

The _Parser-Argument_ represents the destination file to be deleted, and the full path of the destination file is a combination of the directory specified in the **Section** and the _Parser-Argument_.

> 🚨 **Note:** This parser does not support the _Output_ part, so this part cannot be defined.

##### Examples

Delete the `Zongsoft.Messaging.Mqtt.option` file from the `~/plugins/zongsoft/messaging/mqtt` directory in the target location.

```ini
[plugins zongsoft messaging mqtt]
nuget:Zongsoft.Messaging.Mqtt
delete:Zongsoft.Messaging.Mqtt.option
```

> 💡 **Tip:** The deployment file in the `nuget:Zongsoft.Messaging.Mqtt` package in the example contains a default configuration file(i.e. `Zongsoft.Messaging.Mqtt.option`), but it is not needed in the real project, so the configuration file is removed later.

#### NuGet Parser

The parser name is: `nuget`, which means download the NuGet package and perform the deployment, and that the dependencies of the specified package are also downloaded.

The format of _Parser-Argument_: `package@version/path`, where `@version` and `/{path}` parts are optional.
- An unspecified version or `latest` selects the latest stable release. Use `--prerelease:true` to include preview releases. An explicitly requested prerelease version is still accepted.
- If the path part is unspecified:
	- If the root directory contains a `.deploy` file, execute that manifest without additionally selecting default assets or downloading unused dependencies;
	- Otherwise resolve the dependency closure and select the nearest assets: use a compatible RID managed runtime group in preference to `lib/{framework}`, plus native and eligible content assets.
		> The `{framework}` indicates the version of the *target framework* nearest to the one declared by the `${Framework}` variable.

> 💡 **Tip:** _**Z**ongsoft_'s NuGet package usually has a deployment file named `.deploy` in it's root directory, and the `artifacts` directory in the package includes its plugin files(`*.plugin`)_(required, one or more)_, configuration files(`*.option`), the mapping files(`*.mapping`) for [_**Z**ongsoft.**D**ata_ ORM](https://github.com/Zongsoft/framework/tree/main/Zongsoft.Data), and other ancillary files.

> 💡 **Note:** The variable named `NuGet_Server` defines the NuGet package source for this parser.
> If undefined then `https://api.nuget.org/v3/index.json` is used as its default value.

##### Dependency Packages

_**N**uget_ by default ignores dependency packages whose names begin with `System.`, `Microsoft.Extensions.`, or `Zongsoft.`;
You can also specify the prefixes of dependency packages to ignore using the `--ignoreDependentPrefix` command-line option, multiple prefixes are separated by a comma(`,`), a semicolon(`;`), or a pipe(`|`). Matching is case insensitive and affects dependency edges, not explicitly requested root packages.

##### Examples

- Get the latest version of the `Zongsoft.Plugins` NuGet package and deploy the `Main.plugin` plugin file in it's `/plugins` directory to the destination `~/plugins` directory.
	> ```ini
	> [plugins]
	> nuget:Zongsoft.Plugins/plugins/Main.plugin
	> ```

- Get the `6.2.0` version of the `Zongsoft.Data` NuGet package and execute the `.deploy` deployment file in the package.
	> ```ini
	> [plugins zongsoft data]
	> nuget:Zongsoft.Data@6.2.0
	> nuget:Zongsoft.Data@6.2.0/.deploy
	> ```
	> **Note:** Since the root directory of the `Zongsoft.Data` package contains the `.deploy` file, the above two writing styles have the same effect.

- Deploy version 8.3.0 of the MySql. _(Assuming the value of the `Framework` variable is `net8.0`)_
	> ```ini
	> nuget:MySql.Data@8.3.0
	> ```

	> 1. First download the `MySql.Data@8.3.0` package and its dependencies _(ignore dependencies starting with `System.` and `Microsoft.Extensions.`)_:
	> ```
	> BouncyCastle.Cryptography     2.2.1
	> Google.Protobuf               3.25.1
	> K4os.Compression.LZ4.Streams  1.3.5
	> ZstdSharp.Port                0.7.1
	> ```
	> 2. Get the library files in the above dependency packages that are nearest to the `net8.0` *Target Framework* version specified by the `Framework` variable.
	> 3. Copy the library files from the downloaded NuGet package to the destination directory.

### Filtering

The part enclosed by `<` and `>` at the end of the entry is the filter condition, and entries that do not meet the filter criteria will be ignored.

Multiple conditions are supported. Each condition consists of a variable name and the comparison values, If the variable name starts with `!`, it means that the matching result of the condition is negated; If you are comparing multiple values, separate them with commas. As follows:

```plaintext
../.deploy/${scheme}/options/app.${environment}.option       = web.option    <application>
../.deploy/${scheme}/options/app.${environment}.option       = web.option    <!application>
../.deploy/${scheme}/options/app.${environment}-debug.option = web.option    <preview:A,B,C>
../.deploy/${scheme}/options/app.${environment}-debug.option = web.option    <!preview:X,Y,Z>
../.deploy/${scheme}/options/app.${environment}-debug.option = web.option    <application | debug:on>
../.deploy/${scheme}/options/app.${environment}-debug.option = web.option    <!application & !debug:on>
```

> 1. `<application>` means that there is a variable named `application` (*Regardless of its content*), then the result is true.
> 2. `<!application>` means that there is no variable named `application` (*Regardless of its content*), then the result is true.
> 3. `<preview:A,B,C>` means that the value of the variable named `preview` is any one of "`A`, `B`, `C`" (*Ignoring case*), then The result is true.
> 4. `<!preview:X,Y,Z>` means that the value of the variable named `preview` is not any one of "`X`, `Y`, `Z`" (*Ignoring case*), then the result is true.
> 5. `<application | debug:on>` indicates that there is a variable named `application` (*Regardless of its content*) **OR** a variable named `debug` is `on` (*Ignoring case*), the result is true.
> 6. `<!application & !debug:on>` means that there is no variable named `application` (*Regardless of its content*) **AND** the variable named `debug` is not `on`(*Ignoring case*), the result is true.

Supports matching and version comparison of *TargetFramework*. If *TargetFramework* ends with `^`, it means that the version of the current deployment *TargetFramework* must be greater than or equal to this version, as follows:

```plaintext
${NUGET_PACKAGES}/mysql.data/8.1.0/lib/netstandard2.1/*.dll     <framework:net7.0^>
${NUGET_PACKAGES}/mysql.data/6.10.9/lib/netstandard2.0/*.dll    <framework:net5.0,net6.0>
```

## Variables

The tool explicitly enables Core variable fallback: named references search their namespace, its parents and global, querying every source in priority order at each level. A missing variable is reported after all levels miss. Unqualified references remain `${name}`, and a found null or empty value stops fallback.

At each namespace, query command options, the destination application's `appsettings.json`, source `.env` (including explicit imports), then environment variables. The first match wins; an explicit null in `appsettings.json` also stops fallback to lower-priority sources. Configuration and command-option names ignore case. Core `Variables.Environments()` reads system values live in the default namespace without rewriting names or values; names are case-insensitive on Windows and case-sensitive on Unix/Linux.

All variables, including `framework`, use the first successful lookup: null, empty strings, false and zero never trigger fallback to a lower source. Only a missing value continues lookup. Operations requiring a valid value validate it and report an error when they cannot proceed.

Only source's direct `.env` is loaded automatically; parent, child and individual manifest directories are not searched. Use `#@import ../.env` to include a parent file explicitly. All manifests in one invocation share the resulting variables. Core `Profile.Load` reads these INI files, including `#@import`. Root entries use the default namespace; section levels form dot-separated namespaces and entry dots/hyphens become underscores: `[io rustfs]` with `access_key=example` creates `io.rustfs:access_key=example`. A root `environment=Development` creates `environment`. Missing `.env` files are skipped; read or parse failures stop initialization. Values expand only when used, and process environment variables are not modified.

Variable values may reference other values recursively, regardless of command-option order. Values expand when used; missing references, cycles, and chains longer than 64 levels fail. `output` may reference command options, environment variables and loaded `.env` values; its `appsettings.json` is loaded afterward.

- If a property named `ApplicationName` is defined in `appsettings.json`, you can use `application` as a variable alias for that property.
- The variable named `Framework` represents the .NET *TargetFramework* identity, which is defined in https://learn.microsoft.com/en-us/dotnet/standard/frameworks

NuGet-related parameters can be specified via command options, environment variables or `.env` files:
- `NuGet_Server` indicates the NuGet server information, the default value is: `https://api.nuget.org/v3/index.json`.
- `NuGet_Packages` sets the local package cache. It defaults to `%USERPROFILE%/.nuget/packages`.

On Windows, `NUGET_PACKAGES`, `NuGet_Server` and `USERPROFILE` accept literal paths such as `C:\build\packages`. Deployer converts their separators to `/` before template evaluation. Use `/` in expressions such as `${USERPROFILE}/.nuget/packages`.

### Source paths, imports, and hosting

`--source` itself is relative to the invocation directory and cannot depend on `.env` files that have not yet been loaded. Once source is fixed, the source directory's `.env` and its explicit imports are loaded and `--output` is evaluated. Relative local `.deploy` arguments, output, report, lockFile, previous, NuGet_Packages, and local NuGet_Server paths resolve against source, including `./` and `../`; absolute paths keep their meaning. Source paths inside `.deploy` and `#@import` paths remain relative to their declaring file.

Deployment APIs name the output-directory argument `outputDirectory`; `DeploymentContext.OutputDirectory` carries the current `.deploy` output directory. Entries and operations expose `Output`; report and lock JSON use `Operations[].Output` for the output path.

The tool gives scheme, environment, and network no special meaning. For example, `hosting/daemon/.env` explicitly selects a scheme:

```ini
#@import ../.env
#@import ../.deploy/${scheme}/.env

name=Zongsoft.Hosting.Daemon
title=Zongsoft Daemon
```

`hosting/.deploy/default/.env` may import `../.env` to reuse `hosting/.deploy/.env`. Other files load only through explicit `#@import` directives, with paths relative to their declaring file. Later declarations of the same key in one Profile override earlier ones, so `.env` declarations control project/scheme precedence. Import arguments may use command options, already-read entries in the current file (including completed imports), and system variables, but not later declarations. All `.deploy` files and templates share the invocation's variables; template directories do not reload variables.

From the hosting root, deploy daemon configuration and plugins:

```powershell
dotnet deploy --source:daemon --output:'bin/${edition}/${framework}' --scheme:default --environment:production --network:internal --edition:Release --platform:linux --architecture:x64 --prerelease:true
```

Root `deploy.cmd`/`pack.cmd` prompt for the host source directory. With no framework override, deployment and packaging use `.env`, while Cake uses its build.cake default; keep them aligned. deploy.cmd only builds and deploys; pack.cmd packages independently. Use the same explicit framework override in both scripts. Deployment edition selects the compilation directory; installation-package Edition is a separate identity. See [hosting README](https://github.com/Zongsoft/hosting/blob/main/README.md#deployment).

## Setup

- List tools

```bash
dotnet tool list
dotnet tool list -g
```

- Install tool

```bash
dotnet tool install -g zongsoft.tools.deployer
```

- Upgrade tool

```bash
dotnet tool update -g zongsoft.tools.deployer
```

- Uninstall tool

```bash
dotnet tool uninstall -g zongsoft.tools.deployer
```

### Installing a local source build for testing

Run `dotnet cake --compilation Release` to build Release, run the .NET 10/11 regression suites, and generate the local tool package without pushing to NuGet. Restore, build, and tests use the same configuration; Debug references the local Core DLL and Release uses the declared Core NuGet package.

Install the generated `.nupkg` directly without publishing it to NuGet.org. The following commands use the .NET 11 SDK and run from `D:/Zongsoft/tools/deployer`; use the corresponding directory for another checkout location.

The deployer enables `GeneratePackageOnBuild`, so a Release build also creates the tool package:

```powershell
dotnet build src/Zongsoft.Tools.Deployer.csproj -c Release
```

After the build succeeds and `src/bin/Release/Zongsoft.Tools.Deployer.<version>.nupkg` exists, install it for the first time:

```powershell
$toolVersion = dotnet msbuild src/Zongsoft.Tools.Deployer.csproj -getProperty:Version -nologo
dotnet tool install -g Zongsoft.Tools.Deployer --version "$toolVersion" --source ./src/bin/Release --no-http-cache
```

If the tool is already installed, especially when rebuilding the same version, uninstall it first, then repeat the local installation command above:

```powershell
dotnet tool uninstall -g Zongsoft.Tools.Deployer
```

The installation command reads the version from the project file; `<version>` in the package filename denotes that value. `--source` restricts installation to the local directory, avoiding a same-named package from NuGet.org; `--no-http-cache` disables the download cache. See the [.NET tool installation reference](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-tool-install). Check the installed version with `dotnet tool list -g`. Here, “local” describes the package source; `-g` still replaces the current user’s global tool. Do not run the Cake `pack` task for local testing: it pushes packages to NuGet.org.

## Deploy

- Execute the default deployment in the host(target) directory:
```bash
dotnet deploy --edition:Debug --framework:net10.0 --platform:win --architecture:x64
```

- You can specify one or more deployment files in place of the default `.deploy` in the source directory. The following example assumes `Zongsoft.Data@6.2.0` has been downloaded and extracted into the NuGet package directory:
```bash
dotnet deploy --edition:Debug --framework:net10.0 --platform:win --architecture:x64 "${NUGET_PACKAGES}/zongsoft.data/6.2.0/.deploy"
```

- For the convenience of deployment, you can create a corresponding edition of the deployment script files in the host(target) project, for example:
	- deploy-debug.cmd
		> `dotnet deploy --edition:Debug --framework:net10.0 --platform:linux --architecture:x64`
	- deploy-release.cmd
		> `dotnet deploy --edition:Release --framework:net10.0 --platform:linux --architecture:x64`

### Command options

The command supports redirected or piped output. Exit codes are 0 for success, 1 for validation/dependency/I/O failure, and 130 for cancellation. The complete plan is validated before target writes; skipped copies and deletions have separate counts.

Command-line entry manifests remain optional, including the default `.deploy`, explicit manifest arguments and the `.deploy` in a directory argument. As with ordinary source files (including optional files referenced by package manifests), a missing file counts as skipped and produces a warning. Processing continues even when an optional glob has no matches. Warnings appear even with `--verbosity:quiet` and remain in report diagnostics. Missing NuGet packages, invalid variables or syntax, broken source links, access errors and files lost after planning remain failures.

Use `path(required):` only inside a manifest. For example, `dotnet deploy app.deploy` warns and skips a missing `app.deploy`. If `app.deploy` exists and contains `path(required):plugins.deploy`, a missing `plugins.deploy` fails preflight.

If a [required input](#required-and-optional-inputs) in a manifest is missing, both preview and deployment exit with `1` before creating the destination or writing or deleting any deployment files across the entire invocation. An explicit report is still written with `Succeeded` set to `false`. The console and JSON `Diagnostics` identify the missing path or pattern. For manifest entries they also include the declaring file and line number. Keep the report outside the deployment destination.

```text
dotnet deploy [--option:value ...] [manifest-or-directory ...]
dotnet-deploy [--option:value ...] [manifest-or-directory ...]
```

The two entry points are equivalent and have no subcommands. With no positional arguments, the tool reads `.deploy` in source. Multiple manifests are processed in order; a directory selects its immediate `.deploy`. Relative .deploy arguments use source, sources inside a manifest use that manifest's directory, and destinations use `output`. `--key=value` also works; quote values with spaces according to the shell. Any other `--name:value` becomes a user variable for manifests and configuration. The table lists only options interpreted by the tool. Manifest entries use the `path`, `template`, `nuget` and `delete`/`remove` resolvers.

| Option | Default | Purpose |
| --- | --- | --- |
| `--source:<directory>` | Invocation directory | Existing working source; resolved against the invocation directory using command options and system variables only. |
| `--output:<directory>` | source | Target root; resolve using command options, environment variables and `.env` values before loading its `appsettings.json`. |
| `--verbosity:<level>` | `normal` | `quiet`, `normal`, or `detail`; unconvertible values fail. |
| `--overwrite:<policy>` | `newest` | `alway` (the existing enum spelling), `never`, or `newest`. This is not a Boolean switch. |
| `--expansion[:boolean]` | `false` | Preserve matched relative directory levels in target paths for directory wildcards; `false` keeps only wildcard captures. |
| `--ignoreDeploymentFile[:boolean]` | `false` | Copy a source `.deploy` as a regular file instead of recursively executing it. |
| `--ignoreDependentPrefix:<prefixes>` | Built-in prefixes | Skip dependency edges with matching prefixes; separate with `,`, `;`, or `|`. |
| `--offline[:boolean]` | `false` | Use only the local NuGet cache. |
| `--prerelease[:boolean]` | `false` | Include prereleases when selecting latest. |
| `--dry-run[:boolean]` | `false` | Build and validate the plan without modifying the target. |
| `--explain[:boolean]` | `false` | Print per-item plan and execution results. |
| `--report:<file>` | None | Atomically write the JSON plan and result. |
| `--lockFile:<file>` | None | Save a lock plan after successful deployment; read it with `locked`. |
| `--locked[:boolean]` | `false` | Require an existing lock plan to match this run. |
| `--previous:<file>` | None | Read the previous report to identify no-longer-selected files. |
| `--prune[:boolean]` | `false` | With `previous`, remove unchanged stale files; preserve modified files. |

Boolean options accept a bare switch, `true/false`, `1/0`, `yes/no`, `on/off`, or `enable(d)/disable(d)`, ignoring case and surrounding whitespace. Empty or unrecognized values fail before deployment planning, including invalid `--dry-run` values. `${name}` support Core identifiers, namespaces, and member/index access. Values expand lazily and recursively; missing, cyclic, or over-64-level references fail when used, before type conversion. Enum options follow Core conversion rules without an additional check that the enum member is defined; callers must supply a valid member. Unselected deployment branches are not expanded.

`NuGet_Server` and `NuGet_Packages` may be supplied as command options, environment variables or `.env` entries. `Framework`, `Platform`, `Architecture`, and `edition` are ordinary variables used by resolvers and manifests. Example:

```powershell
dotnet deploy --output:'bin/${edition}/${framework}' --edition:Release --framework:net10.0 --dry-run --report:deploy-plan.json .deploy extra.deploy
```

### NuGet Packages

Ordinary NuGet roots in one command share a dependency graph. Explicit root versions stay fixed; dependencies use the lowest available version satisfying all constraints. Unsatisfiable ranges, cycles, downgrade constraints, and conflicting package assets at the same target fail before writes. This strict deployment resolver does not execute MSBuild/buildTransitive and is not a full substitute for dotnet restore. Separate directories do not imply separate assembly load contexts; use separate calls only for genuinely isolated hosts. Package manifests and explicit package paths expand as file requests.

Identical package assets at the same destination are copied once; duplicate origins remain in the plan and are counted as skipped. An explicit delete ends the prior deduplication interval. DLLs are not moved or merged across plugin directories.

Explicit library paths inside the `NuGet_Packages` cache select the nearest applicable framework directory; `nuget:package@version/lib/framework/file` follows the same rule. A framework specified in the path takes precedence, such as `lib/net9.0/*.dll`; `lib/*.dll` uses the `Framework` variable. Matching preserves subsequent subpaths and the directory structure produced by wildcard expansion. Paths outside the cache root are not adjusted.

#### Nearest Matching

Assuming the `Framework` variable is `net9.0`, when a deployment file has the following deployment items:
```ini
${NUGET_PACKAGES}/mysql.data/8.3.0/lib/net9.0/*.dll
```

However, the above package library directory does not contains the `net9.0` framework version, so the tool will use the library file that is most applicable(*nearest*) to that framework version. The path will be redirected to:
```ini
${NUGET_PACKAGES}/mysql.data/8.3.0/lib/net8.0/*.dll
```

## Others

### Reference examples

- The NuGet Packages
	- [`Zongsoft.Data.deploy`](https://github.com/Zongsoft/framework/blob/main/Zongsoft.Data/src/Zongsoft.Data.deploy)
	⇢ [NuGet](https://www.nuget.org/packages/Zongsoft.Data)
	- [`Zongsoft.Data.MySql.deploy`](https://github.com/Zongsoft/framework/blob/main/Zongsoft.Data/drivers/mysql/src/Zongsoft.Data.MySql.deploy)
	⇢ [NuGet](https://www.nuget.org/packages/Zongsoft.Data.MySql)
	- [`Zongsoft.Security.deploy`](https://github.com/Zongsoft/framework/blob/main/Zongsoft.Security/src/Zongsoft.Security.deploy)
	⇢ [NuGet](https://www.nuget.org/packages/Zongsoft.Security)
	- [`Zongsoft.Security.Web.deploy`](https://github.com/Zongsoft/framework/blob/main/Zongsoft.Security/api/Zongsoft.Security.Web.deploy)
	⇢ [NuGet](https://www.nuget.org/packages/Zongsoft.Security.Web)
	- [`Zongsoft.Administratives.deploy`](https://github.com/Zongsoft/administratives/blob/main/src/Zongsoft.Administratives.deploy)
	⇢ [NuGet](https://www.nuget.org/packages/Zongsoft.Administratives)
	- [`Zongsoft.Administratives.Web.deploy`](https://github.com/Zongsoft/administratives/blob/main/src/api/Zongsoft.Administratives.Web.deploy)
	⇢ [NuGet](https://www.nuget.org/packages/Zongsoft.Administratives.Web)

- The hosting projects
	- [`daemon.deploy`](https://github.com/Zongsoft/hosting/blob/main/daemon/.deploy)
	- [`terminal.deploy`](https://github.com/Zongsoft/hosting/blob/main/terminal/.deploy)
	- [`web.deploy`](https://github.com/Zongsoft/hosting/blob/main/web/default/.deploy)

### Plans, locks, and cleanup

The default overwrite policy is `newest`. Unconvertible overwrite values, invalid filters, and undefined variables in active paths cause errors. Writes must stay within `output`, and linked write paths are rejected. Both nested manifests and `#@import` detect cycles. Combined filters use left-to-right evaluation. `**` matches zero or more directory levels; directory copies preserve their internal relative structure.

| Option | Behavior |
| --- | --- |
| `--dry-run:true` | Builds a plan without target writes or directory creation. Explicit reports still write; online resolution can populate the NuGet cache. |
| `--offline:true` | Uses only unpacked local packages with valid nuspec metadata; missing packages fail without network requests. |
| `--explain:true` | Prints operation results and package/file origins, preserving original messages and paths. |
| `--report:./deployment.json` | Saves success or failure, manifest origins, package versions/parents, hashes, duplicate/skipped operations and diagnostics. |
| `--lockFile:./deployment.lock.json` | Writes selected versions, package content and manifest/source hashes after a successful non-preview deployment. |
| `--locked:true` | Uses package versions from lockFile and validates the plan/content without updating the lock. Locks retain source manifest paths. |
| `--prerelease:true` | Includes prereleases for unpinned requests; dependencies explicitly requiring a preview lower bound can also select previews. |
| `--previous:./previous.json` | Compares a successful prior report for the same target root and lists obsolete files as Stale; keeps them by default. |
| `--prune:true` | Requires previous. Deletes only files whose last effective prior operation copied them, whose hashes are unchanged, and which are no longer selected. Modified, unowned and outside-root files are not automatically removed. |

Boolean options accept a bare name or `true/false`. A lock file is useful when reproducing the same deployment plan, especially with floating NuGet versions or dependencies. `--locked` checks versions and content; it is not an interprocess lock. Ordinary deployments need no lock file. Locks, reports, and cleanup are opt-in. Give reports/locks independent paths: they cannot overwrite known source manifests, source files, or planned targets. An execution-time I/O error stops subsequent operations; completed writes are not rolled back.

```powershell
dotnet deploy --framework:net10.0 --platform:win --architecture:x64 --offline:true --dry-run:true --report:./preview.json .deploy
dotnet deploy --framework:net10.0 --platform:win --architecture:x64 --lockFile:./deployment.lock.json --report:./completed.json .deploy
dotnet deploy --framework:net10.0 --platform:win --architecture:x64 --lockFile:./deployment.lock.json --locked:true .deploy
```

RID fallback uses the repository-pinned dotnet/runtime v10.0.0 graph through NuGet.RuntimeModel (see [implementation details](docs/implementation.md)), with aliases `windows→win`, `mac/macos→osx`, and `x32→x86`. `contentFiles/any/{tfm}` honors nuspec include/exclude, copyToOutput, and flatten; content without an output-copy rule is not deployed. The `content` directory is copied recursively. XML documentation in selected lib groups is included in deployment.

Package access, dependency resolution, asset selection, and RID fallback have separate implementations; framework and version models reuse NuGet/.NET types. See [implementation details](docs/implementation.md) for responsibilities and behavior.

Variables load from the environment, the source directory's `.env` and its explicit imports, the destination application's appsettings.json, and finally command options. Nested JSON keys support `${Database_Name}` and `${Items_0_Name}`; substitution preserves URL slashes.

Run regression tests without publishing:

```powershell
dotnet test test/Zongsoft.Tools.Deployer.Tests.csproj -f net10.0 -p:GeneratePackageOnBuild=false
```

Profile imports use Core: ImportDirective handles imports through a shared ProfileReader.Session; ProfileOptions.Loading records imported manifest hashes. See [implementation details](docs/implementation.md#profile-import-callbacks).

See [implementation details](docs/implementation.md#core-profile-declarations-and-saving) for Core Profile source/override rules and read/write responsibilities. Deployment does not save its manifests.

Local source searches and links follow [the implementation contract](docs/implementation.md#local-search-and-source-links).
See the [repository instructions](../AGENTS.md#代码规范检查) for editor configuration, resource generation and validation requirements.
