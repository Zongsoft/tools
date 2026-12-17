# Zongsoft Containerizer

![License](https://img.shields.io/github/license/Zongsoft/tools)
![NuGet Version](https://img.shields.io/nuget/v/Zongsoft.Tools.Containerizer)
![NuGet Downloads](https://img.shields.io/nuget/dt/Zongsoft.Tools.Containerizer)
![GitHub Stars](https://img.shields.io/github/stars/Zongsoft/tools?style=social)

[English](README.md) | [简体中文](README.zh-Hans.md)

Terminal colors distinguish warnings, errors and success messages. Redirected output remains plain text on its original stream.

Run `dotnet-containerize --help` or `-h` for commands; individual commands also provide help. Creation prints elapsed time on success or failure; the exit code indicates the outcome.

`dotnet-containerize` packs applications and infrastructure services into a **container bundle for one Linux host**: a single `.tar.gz` that carries its Compose configuration, its images and its own native executor. Installing, upgrading, stopping, recovering and uninstalling the whole stack on the target is then one command per step — and the host needs neither the .NET SDK nor this tool.

The maker runs on Windows or Linux and uses Docker or Podman. A bundle targets Ubuntu 22.04, Debian 12/13 or RHEL-family 9, on x64 or ARM64.

> 🚨 **Warning:** `dotnet-containerize` itself only writes local files. Running `install.sh` on a host installs the container engine, imports images, starts containers, executes migrations and can change databases. Rehearse with `run` and read the bundle README before touching a production host.

## Contents

- [Features](#features)
- [Basic concepts](#basic-concepts)
- [Requirements](#requirements)
- [Installation](#installation)
- [Quick start](#quick-start)
- [Command reference](#command-reference)
- [Configuration](#configuration)
- [Built-in services](#built-in-services)
- [Local preview](#local-preview)
- [Target operations](#target-operations)
- [Registry mirrors and caches](#registry-mirrors-and-caches)
- [Reference examples](#reference-examples)
- [Related documents](#related-documents)

## Features

- **One host, one archive:** applications, infrastructure services, ingress, migrations, bootstrap packages and images travel together as `name[-tag]@version-architecture.tar.gz`.
- **Review before you build:** `plan` writes an editable `.container` manifest without connecting to an engine; `make` turns a reviewed manifest into a bundle.
- **Thirty built-in services:** Redis, MySQL, MariaDB, PostgreSQL, MongoDB, Kafka, Nacos, RustFS, nginx and more, each configured with a one-line `settings` value; custom templates extend the set.
- **Application sources** include Packager packages and existing container images. Both can ship together and share the same upgrade and recovery workflow.
- **Automatic Web ingress:** an application that ships Packager's `.web/nginx` handoff assets gets a managed nginx ingress with rendered sites, ports and certificates; several applications can share it.
- **Ordered migrations:** Migrator archives run in ascending version order during installation and preview, with per-version state and explicit retry instead of automatic re-execution.
- **Offline or online acquisition:** images and system dependencies can be carried in the archive, or fetched on the target from digests recorded at build time.
- **Rehearsal on the maker:** `run` installs the real bundle inside a disposable Linux container and prints the addresses that actually answered.
- **Lifecycle without the SDK:** the bundle's Native AOT executor performs every target operation, including maintenance, recovery and cleanup.
- **Registry mirrors:** an optional `.mirrors` file redirects image downloads without changing pinned digests or platforms.
- **Bilingual by default:** console output, generated READMEs and this documentation ship in English and Simplified Chinese.

## Basic concepts

| Term | Meaning |
| --- | --- |
| **Container bundle** | Everything needed to install one application stack on one Linux host: the `.tar.gz` archive, its `.container` manifest and the assets inside it. |
| **Application package** | A Linux package from [Packager](../packager/README.md) holding a program, its configuration and its startup metadata. |
| **Infrastructure service** | An image-based service such as Redis or MySQL, described by a built-in or custom template. |
| **Ingress service** | A proxy that receives Web requests. Applications with nginx handoff assets add nginx automatically. |
| **`name`** | The installation identity on the target host. Two bundles with the same name are the same deployment. |
| **`tag`** | An optional bundle label. It distinguishes builds but does not change installation identity. |
| **`version`** | The release version of the bundle, independent of application and image versions. |
| **`.settings`** | Shared per-service defaults in the output directory, used when planning or building from a component list. |
| **`.container`** | The editable build manifest. `plan` writes a draft; a completed build records the effective configuration and image identities. |
| **Executor** | The native `containerizer` program inside the bundle; it performs all target-side operations. |

A bundle is produced in this order:

1. Prepare existing images or package applications with [Packager](../packager/README.md). Prepare any migrations with [Migrator](../migrator/README.md).
2. Write a `.container` manifest or generate a draft from a component list. Declare existing application images directly in the manifest.
3. **Review** the shared `.settings` defaults and edit the manifest for this release.
4. **Make** the bundle: images are resolved and built, assets are collected, checksums are written, and the archive is published.
5. **Rehearse** the archive locally with `run`.
6. **Ship** the archive to a matching host, extract it and run `./install.sh`.

| Containerizer does | Containerizer does not |
| --- | --- |
| Package applications, pin image identities and record bundle checksums | Build application packages or migration archives — Packager and Migrator do that |
| Generate Compose configuration, bootstrap dependencies and lifecycle commands | Build, deploy or configure application business code |
| Render nginx sites from Packager's handoff assets and publish their ports | Issue certificates, change DNS, or rewrite application callbacks and redirects |
| Run migrations in order and keep per-version state | Parse SQL or decide whether a failed migration may be retried |
| Install, upgrade, stop, start, recover and uninstall on one host | Coordinate several hosts; an operator sequences those steps |

## Requirements

- **Maker:** the tool installed as a .NET global tool, plus the .NET 10 or .NET 11 runtime. Invoke it as `dotnet containerize` or `dotnet-containerize`.
- `plan` needs only local inputs. `make`, direct builds and preview require a running Docker or Podman engine with a Compose provider; the first preparation of images, runtimes and system dependencies usually needs network access.
- **Target host:** a Linux distribution and architecture matching the bundle, driven from a root session. Bootstrap prepares the container engine and its dependencies.
- **Accepted targets:** Ubuntu 22.04, Debian 12/13 and RHEL/Rocky/AlmaLinux 9, on x64 or ARM64. RHEL requires an imported bootstrap dependency collection prepared for that system.

These are the implemented target configurations; the observed runtime evidence is narrower. See [Platform and verification boundaries](docs/implementation.md#platform-and-verification-boundaries). A template declaration or a successful ARM64 compilation is not target acceptance.

If image builds need a network proxy, set `HTTP_PROXY`, `HTTPS_PROXY` and `NO_PROXY` in the maker process (lowercase names are also accepted). The proxy must be reachable from the build container; with a remote engine, `localhost` refers to that remote environment. These values apply to build requests and are not written into the bundle manifest or application environment.

## Installation

Install, update, check and uninstall as a .NET global tool:

```console
# Install
dotnet tool install -g Zongsoft.Tools.Containerizer

# Update
dotnet tool update -g Zongsoft.Tools.Containerizer

# Check
dotnet tool list -g
dotnet-containerize --help

# Uninstall
dotnet tool uninstall -g Zongsoft.Tools.Containerizer
```

### Installing from local source

A `.nupkg` built from source can be installed for testing without publishing to [nuget.org](https://nuget.org). The tool package embeds two Native AOT executor payloads, so a full local build first prepares them; the commands and the dedicated AOT environment are documented in the [developer guide](SKILL.md#构建与验证). To package from a checkout and install into an isolated tool directory:

```powershell
dotnet cake --target build --compilation Release

$toolVersion = dotnet msbuild src/Zongsoft.Tools.Containerizer.csproj -getProperty:Version -p:Configuration=Release -nologo
dotnet tool install Zongsoft.Tools.Containerizer --tool-path ./.cache/tool --version $toolVersion --source ./src/bin/Release --no-http-cache
./.cache/tool/dotnet-containerize --help
```

`--source` restricts the installation to the local directory so a same-named NuGet.org package is not selected, and `--no-http-cache` disables the download cache. Use `-g` instead of `--tool-path` to replace the current user's global tool.

> 🚨 **Warning:** Do not run the Cake `pack` task for local testing; it pushes the package to NuGet.org.

## Quick start

This walkthrough uses the real [Zongsoft hosting](https://github.com/Zongsoft/hosting) repository, which delivers the `zongsoft.daemon` and `zongsoft.web` hosts together with Redis, MySQL, RustFS and nginx on one Debian 13 host. The same steps apply to any project; the hosting repository simply provides ready-made inputs.

> 💡 **Tip:** The hosting repository wraps every command below in [containerize.cmd](https://github.com/Zongsoft/hosting/blob/main/containerize.cmd), an interactive menu that fixes the source to the hosting root and the output to `.containerized`. The direct commands shown here are what the wrapper finally calls, and they work in any project.

### Step 1: Prepare applications and migrations

Build, deploy and package the hosts as described in the [hosting README](https://github.com/Zongsoft/hosting/blob/main/README.md#installation-and-migration-packages). From the hosting root, [deploy.cmd](https://github.com/Zongsoft/hosting/blob/main/deploy.cmd) builds and deploys the selected host; then run [pack.cmd](https://github.com/Zongsoft/hosting/blob/main/pack.cmd) separately and choose `deb` to package its existing output. The result is:

```text
daemon/.packages/zongsoft.daemon@1.0.0-x64.deb
web/default/.packages/zongsoft.web@1.0.0-x64.deb
```

Then create the migration archive from the hosting root with [migrate.cmd](https://github.com/Zongsoft/hosting/blob/main/migrate.cmd):

```text
.migration/zongsoft(migrate)@1.0.0_linux-x64.tar.gz
.migration/zongsoft(migrate)@1.0.0_linux-x64.sh
```

Containerizer never compiles hosts or generates migrations; it consumes these artifacts.

For a container bundle, Containerizer runs migrations after infrastructure is ready. Do not embed the same migration through Packager's `--migration`: leave Migration empty in hosting's `pack.cmd` and select `.migration` in `containerize.cmd`. Use Packager-integrated migrations when installing the application package directly.

### Step 2: Declare shared service defaults

Service defaults live in `output/.settings` and are shared by every bundle of the project. The hosting repository keeps its versioned defaults in [.containerized/.settings](https://github.com/Zongsoft/hosting/blob/main/.containerized/.settings); the entries used by this bundle are:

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

The `${___}` references read the hosting root's [.env](https://github.com/Zongsoft/hosting/blob/main/.env) through the shared variable pipeline, so no credential is written into `.settings`. See [Service defaults and variables](#service-defaults-and-variables) for the full rules.

### Step 3: Plan the manifest

Run the following from the hosting root. A bare name that matches a built-in service selects that service; a file or directory is treated as an application package input:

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

| Argument or option | Effect |
| --- | --- |
| `daemon`, `web/default` | Host directories; each is searched for a package matching the bundle name, distribution and architecture. |
| `redis mysql rustfs nginx` | Built-in infrastructure and ingress services. `nginx` is optional here: an application with complete `.web/nginx` handoff assets adds it automatically, and declaring it explicitly pins its tag and port mapping. |
| `--name:zongsoft` | Installation identity; it also prefixes the package search and the migration archive name. |
| `--version:1.0` | Release version of this bundle. Omitting it uses a date version, which is why the hosting project's own bundles are named like `zongsoft@26.10.6-x64.tar.gz`. |
| `--distribution:debian@13` | Target distribution; `debian` alone means `debian@13`. |
| `--migration:.migration` | Directory searched for `zongsoft(migrate)@<version>_linux-<arch>` archives with their launchers. |
| `--output:.containerized` | Destination for the manifest and, later, for the bundle archive. |

### Step 4: Review the manifest

`plan` writes `.containerized/zongsoft@<version>-x64.container` and stops there — no engine contact, no image download. The draft for this bundle looks like:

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

`source` and `output` are stored relative to each other. Missing required service parameters appear as warnings while the draft is still saved; the bundle is edited here, not regenerated. See [Manifest fields](#manifest-fields) and [Web handoff and publication](#web-handoff-and-publication).

### Step 5: Make the bundle

```cmd
dotnet-containerize make .containerized/zongsoft@1.0-x64.container
```

`make` resolves and pins existing images, builds images for application packages, collects bootstrap packages, migrations and configuration, verifies checksums and publishes:

```text
.containerized/zongsoft@1.0-x64.container
.containerized/zongsoft@1.0-x64.tar.gz
```

The archive contains the same completed manifest, so what ships is exactly what was reviewed. Existing bundles are never overwritten; build the next release with `make FILE.container --version:1.1`. Use `--refresh` when the shared application runtime environments must be rebuilt from updated operating-system bases or runtime patches.

### Step 6: Rehearse locally

```cmd
dotnet-containerize run .containerized/zongsoft@1.0-x64.tar.gz
```

`run` verifies the archive, executes its original `install.sh` inside a disposable Linux container, and prints the addresses that actually answered. Keep the window open and press **Ctrl+C** to remove the environment and its test data. See [Local preview](#local-preview) for what is checked and what the exit codes mean.

### Step 7: Install on the host

Copy the archive to a matching Linux host, extract it into its own directory and run the launcher from a root session:

```sh
mkdir zongsoft-bundle
tar -xzf zongsoft@1.0-x64.tar.gz -C zongsoft-bundle
cd zongsoft-bundle
./install.sh
containerizer status --name zongsoft
```

From this point on, status and lifecycle commands work independently of the extraction directory. See [Target operations](#target-operations).

## Command reference

### Syntax

```text
dotnet containerize <components...> [options]
dotnet containerize plan <components... | file.container> [options]
dotnet containerize make <file.container> [options]
dotnet containerize      <file.container> [options]     # shorthand for make
dotnet containerize run  <archive.tar.gz> [--engine:auto|docker|podman]
```

`dotnet-containerize` is an equivalent entry point for every form. Write options as `--option:value`; maker commands exit with `0` on success, `2` for invalid input, and `130` when cancelled. Other codes identify the failing phase — see the [exit categories](docs/implementation.md#platform-and-verification-boundaries).

### Components

Positional components are resolved in the order they are written:

| Component | Interpretation |
| --- | --- |
| `service[@tag]` | A built-in service name (see [Built-in services](#built-in-services)), optionally with the image tag to pin. A value containing `/` or `\` is never a service name. |
| Package file | An application package: `.deb`, `.rpm`, or `.tar.gz` together with its `.sh` launcher. |
| Directory | Searched directly and in its `.packages/` subdirectory for a package matching the bundle's name prefix, distribution and architecture; several candidates prompt for selection, and file dates never pick a version. |
| `FILE.container` | Must be the only argument; plans or builds that manifest instead of a component list. |

### Options

All options below belong to the component-list forms; with a `.container` input only `version`, `source`, `output`, `engine` and `refresh` may be overridden, and everything else is edited in the manifest.

| Option | Default | Meaning |
| --- | --- | --- |
| `--name:<name>` | **Required** | Installation identity. It starts with an ASCII letter or digit, may continue with ASCII letters, digits, dots, underscores or hyphens, and cannot contain two consecutive dots. |
| `--distribution:<dist[@version]>` | **Required** | Target distribution. `ubuntu` means `ubuntu@22.04` and `debian` means `debian@13`; `debian@12`, `rhel@9`, `rocky@9` and `almalinux@9` are also accepted, and `redhat` resolves to `rhel`. |
| `--version:<version>` | Date version | Nonzero numeric release version with 2–4 parts. An omitted version uses the date and increments a fourth part when the output name is taken. |
| `--tag:<tag>` | empty | Optional bundle label, following the name rules; it is independent of service image tags. |
| `--architecture:<x64\|arm64>` | `x64` | Target architecture. |
| `--source:<directory>` | invocation directory | Working source directory. |
| `--output:<directory>` | final source | Directory receiving the manifest and the archive. |
| `--engine:<auto\|docker\|podman>` | `auto` | Container engine used by the maker and by `run`. |
| `--imaging:<offline\|online>` | `offline` | Infrastructure images: carried in the bundle, or fetched on the target from pinned digests. Application images are always carried. |
| `--bootstrap:<offline\|online>` | `offline` | System dependencies: carried in the bundle, or downloaded on the target — both install the versions, sources and checksums recorded at build time. |
| `--migration:<directory>` | none | Directory searched for Migrator archives and their launchers; omitting it adds no migrations. |
| `--refresh[:boolean]` | `false` | Rebuild the shared application runtime environments needed by this build and resolve their operating-system bases again. |
| `--title:<text>`, `--description:<text>` | empty | Descriptive manifest metadata. |

A bare `--refresh` enables refresh. The command line takes precedence over the source `.env`, the system environment and the default. You can use a template such as `--refresh:${rebuild}`. Accepted values are `true/false`, `1/0`, `yes/no`, `on/off`, `enable/disable` and `enabled/disabled`. Empty or invalid values fail before planning or building writes any output.

With a `.container` input, `plan` does not refresh, and `--refresh` never changes infrastructure image tags, bootstrap packages or preview caches.

### Paths and output names

`--source` itself resolves against the invocation directory. Every managed local input and output, including `./` and `../`, resolves against the **final source**; absolute paths keep their meaning. A manifest's own `source` resolves against the file that declares it, and a template's companion files resolve against the template directory. `run` has no source option and resolves its archive against the invocation directory.

Deliveries are named `name[-tag]@version-architecture.container` and `name[-tag]@version-architecture.tar.gz`. An existing archive is never overwritten, a failed build keeps the reviewed draft, and a successful build replaces its own draft in place. See [Paths, variables and output](docs/implementation.md#profiles-variables-and-paths) for the complete path contract.

### Examples

Plan and build an infrastructure-only bundle, then rehearse it:

```console
dotnet-containerize plan redis --name:example --distribution:debian --version:1.0 --output:.containerized
dotnet-containerize make .containerized/example@1.0-x64.container
dotnet-containerize run .containerized/example@1.0-x64.tar.gz
```

Build a bundle in one step instead of planning first, pinning the image tag inline (the output defaults to the source directory):

```console
dotnet-containerize redis@8.10.2 --name:example --distribution:debian --version:1.0
```

Deliver a Web application with its certificate, keeping HTTPS internal:

```ini
[example-web]
package=./packages/example-web.deb
probe-host!tenant=demo.example.com

[nginx]
settings=port=80:18080,443:none
file!/etc/ssl/example/fullchain.pem=./certs/fullchain.pem
file!/etc/ssl/example/key.pem=./certs/key.pem
```

## Configuration

### Service defaults and variables

The tool explicitly enables Core variable fallback: named references search their namespace, its parents and global, querying every source in priority order at each level before allowing declared option defaults. Unqualified references remain `${name}`, and a found null or empty value stops fallback.

Core `Variables.Environments()` reads the default namespace live without rewriting environment names or values. Environment names ignore case on Windows and are case-sensitive on Unix/Linux; configuration and command-option names ignore case.

`output/.settings` holds shared defaults, with one section per component accepting `tag`, `repository`, `template` and `settings`:

```ini
[redis]
tag=latest
settings=port=16379;storage=persistent;persistence=both;password=${redis:password}

[mysql]
tag=latest
settings=root-password=${mysql:root_password};database=example

[prometheus]
template=.containerized/templates/prometheus.template
```

A section never selects its service; only the component list or the manifest does that. Values merge per parameter, and explicit component values win over `.settings`, which wins over template defaults. A default image tag is the literal `latest` — the tool does not search for the newest stable release.

`template` selects a built-in template name or a custom template path for a selected service. A custom path resolves against the final `source`, including `./` and `../`; absolute paths keep their meaning. Its `${...}` references are evaluated when selecting the template, including during `plan`. An omitted template uses the service name; an empty value or a missing/invalid selected template is an error. Companion configuration files still resolve relative to the template directory.

These defaults apply only to component-list commands. The selected template is recorded in the generated `.container`; handwritten manifests and saved-manifest replay never merge `.settings`. Edit the manifest or generate a new plan to change an existing selection. Both application sources bypass service template defaults. A managed Web ingress must retain the built-in `nginx` template.

`plan`, failed builds and manifest replay never rewrite `.settings`. Only a **successful complete build from a component list** fills in missing service tags; existing tags, repositories, templates and settings are left alone.

Variables come from the environment, the source directory's `.env` and its explicit imports, and command options. Only source's direct `.env` loads automatically; parent and child directories are not searched. Use `#@import ../.env` to include a parent file explicitly; import paths are relative to their declaring file and later declarations override earlier ones. References use `${name}`; `\${name}` keep a literal reference. Names that merely match a parameter are not bound automatically — the only built-in bindings are MySQL's `mysql:root_password` and RustFS's `rustfs:access_key` and `rustfs:secret_key`. Any other value must be set explicitly, as the hosting example does.

Service parameters use single-line Core `Settings` syntax. Quoted values use backslash escapes, not doubled quotes; for example, `password='=abc=='` preserves a leading equals sign. For example:

```ini
settings=port=16379;password='a;b="c"'
```

Parameters are split before individual values are evaluated, so a semicolon inside a password variable never starts a new parameter. Both `password` and `password=` are explicit empty values that block fallback; `false` and `0` are valid values; an empty whole `settings=` means "no explicit parameters", leaving template defaults and variable bindings in charge.

> 🚨 **Warning:** A completed manifest records evaluated values, which may include credentials. Treat it as configuration with secrets and manage its access and version control accordingly.

### Manifest fields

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

Root fields are `name`, `tag`, `version`, `engine`, `distribution`, `architecture`, `bootstrap`, `imaging`, `source`, `output`, `title` and `description`, plus the tool-maintained `stage=plan|complete` and the ordered `migration#1`, `migration#2`, … archive paths. A handwritten manifest may omit `stage`.

| Component field | Use |
| --- | --- |
| `package` | Packager package path. Mutually exclusive with `image`. |
| `image` | [Existing application image](#using-an-existing-application-image). A name and tag are enough. |
| `publish!<binding-id-or-alias>` | Application direct publication: auto, none, or semicolon-separated transport://IP:port values. Variables remain in drafts; missing values produce a planning warning and must be supplied before make. |
| `health` | JSON command array starting with `CMD` or `CMD-SHELL`. By default `package` checks process liveness and `image` uses the image’s `HEALTHCHECK`. |
| `tag`, `repository`, `imaging` | Infrastructure image selection and an optional per-service bundle mode. |
| `settings` | Infrastructure parameters, listed under [Built-in services](#built-in-services). |
| `template` | Built-in template name or custom template path; defaults to the component name. See the [template reference](docs/templates.md). |
| `environment!NAME` | Explicit container environment value. An application may override package service values; an infrastructure component must not contradict a parameter mapping. |
| `dependences` | Application declarations of `nginx[@tag]` or `runtime-*`; runtimes must match the package metadata. This is not a general service dependency list. |
| `probe-host!SITE` | Concrete probe hostname for a Web site that declares only wildcard names. |
| `file!/absolute/container/path` | Maker-side path to a read-only configuration file for an image application or an extra nginx resource. |
| `digest`, `identity`, `timestamp`, `size` | Image identity recorded by the tool, plus optional display metadata, as described in [Image identities and caches](docs/implementation.md#image-identities-and-caches). |


### Using an existing application image

Declare a Docker or Podman image in `example.container`. This example assumes the image provides `/app/worker` with a `health` subcommand that checks readiness.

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

`plan` checks the manifest and local configuration files, retains tags and leaves the engine untouched. `make` looks for a local image first and resolves a missing name through the registry. Omitting the tag selects `latest`. The container keeps the image’s entrypoint, arguments, working directory and user. `environment!` overrides individual variables. `file!` copies the file unchanged from the final `source` directory and mounts it read-only. Protect bundles containing sensitive files.

Omit `health` if the image already provides a valid `HEALTHCHECK`. An explicit check takes precedence. The build fails if neither exists. Application images always travel in the bundle, even with `imaging=online`.

**Repeat a build** with the completed manifest and a separate output directory. Its `image` value pins a repository digest or a local image ID, so moving a tag cannot change the selection. You can also supply `repository@sha256:FULL_DIGEST` or `sha256:FULL_LOCAL_ID` directly. The latter must exist on the maker. **Upgrade** by selecting the new image in the source manifest and incrementing the bundle version. When reusing a tag, build or pull its new image locally first.

Different components in one manifest can use `image` and `package`. Both follow the application maintenance, upgrade and recovery workflow. Image applications skip service templates, `settings`, `dependences` and package bindings. The tool never publishes host ports from `EXPOSE`. Managed nginx ingress, `publish!` and `probe-host!` require a `package` with the corresponding handoff assets.

### Web handoff and publication

An application with sites in the installation-root JSON .bindings and complete .web/nginx/<package-name>.conf plus .conf.template assets joins a managed nginx ingress automatically. Several applications can share it. Root .bindings is required for all three package formats, including applications without Web assets.

Nginx TCP/UDP ports come from the packaged bindings and are published on 127.0.0.1 at the same port by default; a numeric override applies to both transports when both are declared. UDP is not probed as TCP/HTTP. Remap or disable them with a `container-port:host-port` list:

```ini
[zongsoft.web]
package=web/default/.packages/zongsoft.web@1.0.0-x64.deb

[nginx]
settings=port=80:18080,443:none
file!/etc/ssl/zongsoft/fullchain.pem=./certs/fullchain.pem
file!/etc/ssl/zongsoft/key.pem=./certs/key.pem
```

Here container port 80 prefers host port 18080 and container port 443 stays internal. A published wildcard-only site also needs a matching concrete `probe-host!SITE` name, and the site name and certificate paths must match the package content. External file declarations belong to the nginx component that uses them, and the ports are fixed when the manifest is written — editing `.settings` later does not change a saved bundle. Containerizer does not guess sites, issue certificates, or rewrite application callbacks and redirects.

### Migrations

Migrations come from [Migrator](../migrator/README.md) as `<name>(migrate)@<version>_linux-<architecture>.tar.gz` archives with matching `.sh` launchers, selected by `--migration:<directory>` while planning or listed as `migration#N` fields in a manifest. Selected versions must be unique and run in ascending order.

Building only collects the files; target installation and local preview execute them. Rebuild the migration package after changing its connection settings.

Migration connections must use addresses and published ports reachable from the installation host. For databases or object storage included in the bundle, use the host loopback address. Application-container service names are not migration connection addresses. During local preview, the installation host is the isolated validation container, whose network differs from the maker machine.

## Built-in services

Every service provides `port`; services with data mounts also provide `storage=persistent|temporary`, defaulting to persistent. Ports bind to `127.0.0.1` by default. An asterisk marks a required parameter; parameters without a stated default are optional.

| Service | Default host ports | Specific settings |
| --- | --- | --- |
| caddy | 80 | — |
| clickhouse | 8123 | `native-port` |
| consul | 8500 | — |
| elasticsearch | 9200 | `password*` |
| emqx | 1883 | `dashboard-port`, `websocket-port` |
| etcd | 2379 | — |
| grafana | 3000 | `admin-password*` |
| haproxy | 80 | — |
| influxdb | 8086 | — |
| kafka | 9092 | — |
| loki | 3100 | — |
| mariadb | 3306 | `root-password*`, `database`, `user`, `password` |
| memcached | 11211 | — |
| mongodb | 27017 | `root-user*`, `root-password*` |
| mosquitto | 1883 | — |
| mysql | 3306 | `root-password*`, `database`, `user`, `password` |
| nacos | 8848 | `mode=standalone`, `auth-token*`, `identity-key*`, `identity-value*`, `console-port`, `grpc-port` |
| nats | 4222 | `monitoring-port` |
| nginx | From Web bindings | Mapping lists such as `port=80:18080,443:none` |
| opensearch | 9200 | `password*` |
| otel | 4317 | `http-port` |
| postgresql | 5432 | `password*`, `user=postgres`, `database=postgres` |
| prometheus | 9090 | — |
| rabbitmq | 5672 | `user*`, `password*`, `management-port` |
| redis | 6379 | `persistence=both`, `password`, `maxmemory`, `maxmemory-policy` |
| rustfs | 9000, 9001 | `access-key*`, `secret-key*`, `console-port=127.0.0.1:9001` |
| sqlserver | 1433 | `password*`, `accept-eula*`; x64 only |
| tdengine | 6041, 6060 | `console-port=127.0.0.1:6060` |
| valkey | 6379 | Same as Redis |
| zookeeper | 2181 | — |

Except for nginx mapping lists, a port parameter accepts `16379` (loopback), `192.0.2.10:16379`, `[::1]:16379` or `none`. It changes host publication only, never the container listener; `none` keeps the port reachable from inside the bundle only. Auxiliary ports stay unpublished by default, except the RustFS and TDengine consoles. nginx, haproxy, memcached and otel have no data mounts and reject `storage`.

`temporary` storage uses anonymous volumes: data survives stopping, starting or restarting the same container and is removed when the tool deletes that container. Starting infrastructure never implicitly recreates existing containers. Persistent directories survive an ordinary uninstall and require an explicit purge; changing settings does not migrate old data.

Redis and Valkey accept `both`, `rdb`, `aof` or `none` for `persistence`; AOF syncs every second and RDB uses the default snapshot schedule. `password` defaults to empty and, when set, configures both authentication and the matching health check. `maxmemory` and `maxmemory-policy` use the syntax accepted by the selected image, and storage is independent of persistence.

Parameters do not activate management features that an image lacks, and they never rewrite credentials in an existing database. SQL Server's `accept-eula` must be set by the operator according to its license. Caddy and haproxy are standalone ingress templates that do not consume applications' nginx assets, so their configuration must come from the selected image or a custom template. See the [template reference](docs/templates.md) for repositories, auxiliary ports and parameter mappings.

## Local preview

`run` validates a bundle and executes its original `install.sh` inside an isolated Linux container, covering bootstrap, image import, migrations, application startup and health checks. The selected Docker or Podman runs the outer container, an independent Docker runs inside it, and the bundle must match the outer engine's native architecture. Outer Compose is not required.

- Every session starts from fresh installation state and test data; clean base environments and verified infrastructure and ingress images can be reused.
- Requested ports are preferred, free ports are allocated on conflicts, and the addresses that actually answered are printed. Web entries publish on all IPv4 interfaces while ordinary TCP services publish on loopback, so LAN reachability still depends on firewalls and virtual-machine networking.
- Direct application TCP addresses include a binding alias or configuration path, for example `zongsoft.daemon: 127.0.0.1:32102  (zeromq/outgoing)`. Label text inside the parentheses appears in dark yellow in the terminal. Short aliases that distinguish bindings within the application are preferred; shared publications list distinct labels together. Labels follow binding references even when host ports change. Addresses without aliases retain their original display.
- A required Web probe failure fails the preview. A local forwarding failure for a non-Web TCP port is reported as a warning, while installation or service health failures still prevent readiness. Ordinary application ports do not require Web entry metadata.
- Domain probes connect to the local port while preserving Host and SNI, and HTTPS validates certificates. Hosts files, DNS and trust stores are left untouched, so opening a domain in a browser still needs suitable name resolution. Redirect targets are reported without being followed.
- **Ctrl+C** after readiness returns `0` when cleanup succeeds; cancelling during startup returns `130`. An installation or probe failure keeps the established environment until you press Ctrl+C, and the failing status is retained.
- A pre-existing preview environment for the same application blocks a second session. Force-terminating the process can leave resources behind; inspect the reported ownership before removing them.

> 🚨 **Warning:** A preview really executes the packaged applications and migrations, so use test-appropriate configuration. Containers share the host kernel and never replace acceptance on a real target machine.

## Target operations

Copy the bundle to a matching Linux host and extract it into its own directory. Run the following from a root session:

```sh
mkdir example-bundle
tar -xzf example@1.0-x64.tar.gz -C example-bundle
cd example-bundle
./install.sh
containerizer status --name example
```

The installer saves every required asset into managed locations and installs or reuses `/usr/local/bin/containerizer`. Status, lifecycle, recovery and removal then work independently of the extraction directory.

Target options are space-separated, and `BUNDLE` means a bundle archive or an extracted directory:

| Command | Effect |
| --- | --- |
| `containerizer install BUNDLE [--name NAME] [--no-start]` | Installs an archive or extracted directory. An existing deployment with the same name goes through the upgrade checks. |
| `containerizer prepare BUNDLE --name NAME` | Saves assets and prepares the engine and images, stopping at `Prepared`; it neither stops applications nor runs migrations. |
| `containerizer upgrade BUNDLE --name NAME [--no-start]` | Upgrades an existing deployment. |
| `containerizer list` | Lists installation records. |
| `containerizer status --name NAME` | Prints the installation state as JSON. |
| `containerizer logs [COMPONENT] --name NAME [--tail 100] [--follow]` | Shows or follows container logs. |
| `containerizer stop --name NAME` | Enters maintenance and stops applications and ingress; infrastructure keeps running. |
| `containerizer start --name NAME` | Starts prepared applications and ingress, and leaves maintenance once health checks pass. |
| `containerizer restart [COMPONENT] --name NAME` | Restarts applications and ingress, or the named component; rejected during maintenance or a pending transaction. |
| `containerizer recover --name NAME [--retry-migration VERSION]` | Continues the original failed or interrupted transaction and leaves the installation ready for an explicit start. |
| `containerizer uninstall --name NAME [--purge]` | Uninstalls; `./uninstall.sh [--purge]` identifies the same installation from a bundle directory. |

`--no-start` still starts infrastructure and runs migrations, leaving applications and ingress at `ReadyToStart`. Being in maintenance before the command also suppresses automatic application startup.

### What the archive contains

| Path | Content |
| --- | --- |
| `install.sh`, `uninstall.sh` | Thin root launchers for the bundled executor. |
| `containerizer`, `zh-Hans/` | Native AOT executor and its localized resources. |
| `name[-tag]@version-arch.container` | The completed manifest identical to the external copy. |
| `containerizer.json`, `checksums.sha256` | Execution plan and file checksums; the plan's hash identifies the release content. |
| `compose.yaml`, `config/` | Generated runtime configuration and read-only runtime assets. |
| `images/`, `packages/`, `migration/` | Offline images, bootstrap packages and migration archives, present when used. |
| `README.md`, `README.zh-Hans.md` | Bundle-specific instructions, including the recommended migration order. |

### Files on the host

| Location | Content |
| --- | --- |
| `/var/lib/containerizer/apps/NAME/` | Installation records, release assets and migration state. |
| `/var/lib/containerizer/data/NAME/` | Persistent service data. |
| `/var/log/containerizer/NAME/` | Migration attempt result logs. |
| `/var/cache/containerizer/NAME/` | Bootstrap downloads and staging. |

An ordinary uninstall removes this application's containers, anonymous volumes and networks while retaining data, release assets, migration records and images for diagnosis, reinstallation or a later purge. A purge additionally removes verified, owned local assets and exclusive images, deleting the registration last; an interrupted cleanup can simply be repeated. The shared executor, Docker and Compose, the original bundle media and remote data stay outside the purge scope.

### Upgrades and migrations

An upgrade accepts application, application-configuration and ingress changes. It rejects changes to infrastructure image identities, effective configuration or the bootstrap package set — an ordinary uninstall followed by a reinstall cannot bypass those checks.

A failure keeps the maintenance state and the diagnostics without automatically starting the previous release or re-running failed SQL. Investigate, then run `recover`; specify a failed migration version from the current transaction only when a retry is genuinely appropriate, and finally start explicitly.

Operators sequence multi-host maintenance: prepare and stop every host, upgrade the designated hosts with `--no-start`, then start each host once all required migrations have succeeded.

## Registry mirrors and caches

The `.mirrors` file redirects container image registries only. It does not replace Debian/RPM package repositories or download sites such as `download.docker.com`; preparing offline bootstrap packages and runtime images still needs access to those sites, directly or through the maker process's proxy.

Put an optional `.mirrors` file in the final output directory. `run` reads the one beside the selected archive, while `plan` does not read it at all:

```ini
docker.io=mirror.example.com/docker.io
mcr.microsoft.com=mirror.example.com/mcr
```

Values are trusted `host[:port][/path-prefix]` endpoints, optionally separated by semicolons; they must not include a scheme, tag, digest, credentials or a trailing slash. The tool reuses a verified cache first, then tries the mirrors in order and finally the original registry, and no fallback can change a pinned digest or platform. These rules never enter the bundle: an ordinary target installation uses the engine's own configuration. See the [hosting registry mirrors](https://github.com/Zongsoft/hosting/blob/main/README.md#registry-mirrors) for a full list of public mirror entries. The complete resolution and cache rules are in [Registry mirrors](docs/implementation.md#registry-mirrors).

Shared application runtime environments are cached under `%LOCALAPPDATA%/Zongsoft/containerizer` on Windows or `~/.cache/Zongsoft/containerizer` on Linux, where an absolute `XDG_CACHE_HOME` replaces the Linux cache base. They contain neither application packages nor application data. Use `make --refresh` to update operating-system bases or runtime patches; [Image identities and caches](docs/implementation.md#image-identities-and-caches) describes the cache layers and the boundaries for manual cleanup.

## Reference examples

- The Zongsoft hosting project
	- [Container bundle](https://github.com/Zongsoft/hosting/blob/main/README.md#container-delivery) — script workflow, image delivery options and Nginx ports
	- [`containerize.cmd`](https://github.com/Zongsoft/hosting/blob/main/containerize.cmd) — interactive plan/make/run wrapper
	- [`.containerized/.settings`](https://github.com/Zongsoft/hosting/blob/main/.containerized/.settings) — shared service defaults for every bundle
	- [`.containerized/.mirrors`](https://github.com/Zongsoft/hosting/blob/main/.containerized/.mirrors) — registry mirrors used by builds and preview
	- [`.env`](https://github.com/Zongsoft/hosting/blob/main/.env) — variables referenced by service defaults
	- [`migrate.cmd`](https://github.com/Zongsoft/hosting/blob/main/migrate.cmd) — migration archive generation
	- [`pack.cmd`](https://github.com/Zongsoft/hosting/blob/main/pack.cmd) — application packages
	- [The Web host](https://github.com/Zongsoft/hosting/tree/main/web/default) — `.web/nginx` handoff assets and `web.profile`

- Related tools
	- [Packager](../packager/README.md) — application packages and their [Web hosting configuration](../packager/docs/web.md)
	- [Migrator](../migrator/README.md) — migration archives and launchers
	- [Deployer](../deployer/README.md) — plugin deployment into the hosts these packages carry

## Related documents

- [Implementation](docs/implementation.md): maker data flow, Web handoff, bundle protocol, installation state, caches and verification boundaries.
- [Template reference](docs/templates.md): built-in repositories, ports, parameter mappings and the custom template format.
- [Developer guide](SKILL.md): code maintenance, builds, tests and isolated validation.

<a id="binding-publication"></a>

### Publish application bindings

Application packages require Packager's root `.bindings`; Web applications also need complete proxy assets. See [Packager declarations](../packager/README.md#application-bindings). Add overrides to an existing application component whose package supplies aliases `web`, `garnet` and `receiver`:

```ini
[application]
publish!web = auto
publish!garnet = tcp://127.0.0.1:16379
publish!receiver = udp://0.0.0.0:19000
health = ["CMD-SHELL","kill -0 1"]
```

This is a field fragment: retain the existing component name and package source rather than replacing the complete manifest.

| Setting | Origin and result |
| --- | --- |
| `publish!web=auto` | `web` is a package alias. Proxied bindings remain internal; other bindings publish their original port on host loopback. |
| `publish!garnet=tcp://127.0.0.1:16379` | Choose host port 16379; container port, e.g. 6379, comes from the declaration. TCP must already be declared. |
| `publish!receiver=udp://0.0.0.0:19000` | Publish UDP 19000 on all host IPv4 interfaces to the declared UDP port, e.g. 9000, without a TCP mapping. |
| `publish!garnet=none` | Disable direct publication for that binding while retaining existing proxy routes. |
| `health` | Explicit process health; omission also defaults to PID 1 liveness. Supply a concrete command for business readiness. |

Selectors can also use full binding IDs and must resolve uniquely. Overriding one binding through both ID and alias fails. Separate multiple host mappings with semicolons, e.g. `tcp://127.0.0.1:18443;udp://127.0.0.1:18443` when both transports are declared. TCP/UDP can share a port. Split a source binding containing different container ports into explicit declarations before overriding publication.

The generated container network is IPv4, so cross-container connections and direct publication require a `0.0.0.0` listener. Loopback, fixed IP, DNS and IPv6-only declarations do not establish reachability. Host publication can separately use literal IPv4/IPv6 addresses. The tool does not rewrite application listeners, startup arguments or protocol advertisement addresses. Nginx ingress still uses the earlier `port=80:18080,443:none` settings; ingress and application-binding publication are separate choices.

Metrics, gRPC reflection and `/opentelemetry` are not automatically business-health endpoints. UDP publication does not prove TCP/HTTP probe success. Validate ports, protocol exchange and business responses separately.
