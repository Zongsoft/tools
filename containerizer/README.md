# Zongsoft Containerizer

![License](https://img.shields.io/github/license/Zongsoft/tools)
![NuGet Version](https://img.shields.io/nuget/v/Zongsoft.Tools.Containerizer)
![NuGet Downloads](https://img.shields.io/nuget/dt/Zongsoft.Tools.Containerizer)
![GitHub Stars](https://img.shields.io/github/stars/Zongsoft/tools?style=social)

[English](README.md) | [简体中文](README.zh-Hans.md)

Terminal colors distinguish warnings, errors and success messages. Redirected output remains plain text on its original stream.

Run `dotnet-containerize --help` or `-h` for commands; individual commands also provide help. Creation prints elapsed time on success or failure; the exit code indicates the outcome.

`dotnet-containerize` packs applications and infrastructure services into a **container bundle for one Linux host**: a single `.tar.gz` that carries its Compose configuration, its images and its own native executor. Installing, upgrading, stopping, recovering and uninstalling the whole stack on the target is then one command per step — and the host needs neither the .NET SDK nor this tool.

The maker runs on Windows or Linux and uses Docker or Podman. Bundles target x64 or ARM64 Linux hosts. With Docker and Compose already available, a bundle can span distributions.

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
- **Built-in services** include Redis, MySQL, MariaDB, PostgreSQL, MongoDB, Kafka, Nacos, RustFS and nginx. Configure them with a single `settings` line or add custom templates.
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
- **Target host:** run as root on Linux with the matching architecture. If the manifest specifies a distribution, the host must meet its release conditions. Bootstrap can reuse Docker and the Compose plugin or provide engine packages from the bundle or a download.
- See [built-in distributions](#built-in-distributions) for available versions, aliases and engine package preparation.

The maker and the executor display messages in Simplified Chinese for all Chinese locales, including `zh-TW` and `zh-HK`. Other locales use English. The executor reads the first nonempty value of `LC_ALL`, `LC_MESSAGES` and `LANG`, in that order. To request English diagnostics for one command, run `LC_ALL=C containerizer list`.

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

Containerizer runs each migration once its required infrastructure is ready. For container delivery, omit Packager's `--migration` option. In hosting, leave `Migration` empty in `pack.cmd` and select `.migration` in `containerize.cmd`. Reserve Packager's embedded migrations for direct installation.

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
| `daemon`, `web/default` | Search each host directory by name prefix and upstream, then filter package headers by architecture. Payloads for other architectures are skipped. |
| `redis mysql rustfs nginx` | Built-in infrastructure and ingress services. `nginx` is optional here: an application with complete `.web/nginx` handoff assets adds it automatically, and declaring it explicitly pins its tag and port mapping. |
| `--name:zongsoft` | Installation identity; it also prefixes the package search and the migration archive name. |
| `--version:1.0` | Release version of this bundle. Omitting it uses a date version, which is why the hosting project's own bundles are named like `zongsoft@26.10.6-x64.tar.gz`. |
| `--distribution:debian@13` | Target distribution; `debian` alone means `debian@13`. |
| `--migration:.migration` | Directory searched for `zongsoft(migrate)@<version>_linux-<arch>` archives with their launchers. |
| `--output:.containerized` | Destination for the manifest and, later, for the bundle archive. |

### Step 4: Review the manifest

`plan` writes `.containerized/zongsoft@<version>-x64.container` without contacting the engine or downloading images. Fill in `runtime` for the two applications as in this example.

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
runtime=dotnet

[zongsoft.web]
package=web/default/.packages/zongsoft.web@1.0.0-x64.deb
runtime=aspnet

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
| Directory | Search this directory and then `.packages/` by name prefix and architecture. At each level, try the upstream's package format (both DEB and RPM if omitted), then tar. Multiple matches require a selection. |
| `FILE.container` | Must be the only argument; plans or builds that manifest instead of a component list. |

### Options

All options below belong to the component-list forms; with a `.container` input only `version`, `source`, `output`, `engine` and `refresh` may be overridden, and everything else is edited in the manifest.

| Option | Default | Meaning |
| --- | --- | --- |
| `--name:<name>` | **Required** | Installation identity. It starts with an ASCII letter or digit, may continue with ASCII letters, digits, dots, underscores or hyphens, and cannot contain two consecutive dots. |
| `--upstream:<dist[@version]>` | By package format | Build environment for application packages. DEB and TAR default to `debian@13`, RPM to `rocky@9`. |
| `--distribution:<dist[@version]>` | Conditional | Target host distribution. Required unless `bootstrap=existing`. Choose a [built-in distribution](#built-in-distributions) or a [custom distribution](#custom-distributions). |
| `--version:<version>` | Date version | Nonzero numeric release version with 2–4 parts. An omitted version uses the date and increments a fourth part when the output name is taken. |
| `--tag:<tag>` | empty | Optional bundle label, following the name rules; it is independent of service image tags. |
| `--architecture:<x64\|arm64>` | `x64` | Target architecture. |
| `--source:<directory>` | invocation directory | Working source directory. |
| `--output:<directory>` | final source | Directory receiving the manifest and the archive. |
| `--engine:<auto\|docker\|podman>` | `auto` | Container engine used by the maker and by `run`. |
| `--imaging:<offline\|online>` | `offline` | Infrastructure images: carried in the bundle, or fetched on the target from pinned digests. Application images are always carried. |
| `--bootstrap:<offline\|online\|existing>` | `existing` without `distribution`, `offline` with it | `offline` includes engine packages, `online` downloads and verifies the recorded packages on the target, and `existing` requires Docker and the Compose plugin on the target. |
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
runtime=aspnet
probe-host!tenant=demo.example.com

[nginx]
settings=port=80:18080,443:none
file!/etc/ssl/example/fullchain.pem=./certs/fullchain.pem
file!/etc/ssl/example/key.pem=./certs/key.pem
```

### Built-in distributions

Use the same identifiers for `distribution` and `upstream`. Omitting `@version` selects the version in **bold**. For example, `--distribution:ol` selects `oracle@9` and `--upstream:ubuntu@24.04` selects the Ubuntu 24.04 build image.

| Distribution | Identifier | Versions | Aliases | Engine packages |
| --- | --- | --- | --- | --- |
| Debian | `debian` | **13**, 12 | — | Automatic collection |
| Ubuntu | `ubuntu` | **22.04**, 24.04, 26.04 | — | Automatic collection |
| Rocky Linux | `rocky` | **9**, 10 | — | Automatic collection |
| AlmaLinux | `almalinux` | **9**, 10 | — | Automatic collection |
| CentOS Stream | `centos` | **9**, 10 | `centos-stream` | Automatic collection |
| Red Hat Enterprise Linux | `rhel` | **9**, 10 | `redhat` | Import in advance |
| Oracle Linux | `oracle` | **9**, 10 | `ol`, `oraclelinux` | Import in advance |
| Alibaba Cloud Linux | `alinux` | **4** (4.0.x RPM), 3 (3.2104) | — | Import in advance |
| Amazon Linux | `amazon` | **2023** | `amzn`, `amazonlinux` | Import in advance |
| TencentOS Server | `tencentos` | **4** | — | Import in advance |
| openEuler | `openeuler` | **24.03**, 22.03 | — | Import in advance |
| Anolis OS | `anolis` | **23**, 8 | `anolisos` | Import in advance |
| Fedora | `fedora` | **45**, 44 | — | Import in advance |

- All listed profiles accept `bootstrap=existing`, which skips engine package preparation. Setting only `upstream` does not require engine packages.
- Both `offline` and `online` use a collection for the target distribution and architecture. For rows marked “Import in advance”, follow the [import example](#alibaba-cloud-linux-4). Use the canonical identifier in paths and import arguments, for example `amazon@2023_x64`. If the host has Docker and Compose, use `dotnet-containerize redis --name:example --distribution:amzn --bootstrap:existing`.
- Linux x64 and ARM64 each ship one static executor. Hosts using glibc and musl on the same architecture run the same file. The executor needs no system libc, OpenSSL or ICU. HTTPS downloads still require trusted CA certificates. Applications and migration bundles retain their own dependencies. Alpine testing covers the executor only. There is no Alpine profile, APK installation or OpenRC integration. See [platform and verification boundaries](docs/implementation.md#platform-and-verification-boundaries).

### Delivery across distributions

When the target already has Docker and the Compose plugin, you can omit both `distribution` and `bootstrap`. For example, `dotnet-containerize redis --name:example` defaults to `existing`, skips engine package collection and leaves the host distribution unrestricted.

Specifying `distribution` changes the default to `offline`. For example, `dotnet-containerize redis --name:example --distribution:debian` prepares offline engine packages for Debian. To constrain the host and use its existing engine, also specify `--bootstrap:existing`. Explicit `offline` and `online` modes require `distribution`.

The manifest below combines two package formats and an existing image. Packages are installed into their respective images during the build. The host can use a different package manager. Replace the image name and health command to match your application.

```ini
name=example
version=1.0
architecture=x64
upstream=debian@13

[orders]
package=./packages/orders.deb
runtime=java

[payment]
package=./packages/payment.rpm
runtime=nodejs
upstream=rocky@9

[worker]
image=registry.example.com/team/worker:stable
health=["CMD","/app/probe"]
```

The component's `upstream` takes precedence over the root value, followed by the package format default. DEB requires APT, RPM requires DNF and TAR uses the companion script. The build environment must provide all required application dependencies. To limit delivery to Alibaba Cloud Linux 4.0.x, for example, set both `distribution=alinux@4` and `bootstrap=existing` at the root to keep using the existing engine without changing either application's base image.

### Custom distributions

Use one file per distribution. Save this example under the working source directory as `.containerizer/distributions/lab.profile`. Adjust the image and release fields to match your system. The file stem `lab` identifies the distribution. The optional `aliases` field accepts a comma-separated list. Keep names and aliases distinct across [built-in profiles](templates/distributions) and project profiles.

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

`versions` lists the available versions. The first is the default. Both `distribution=lab` and `distribution=lablinux@42` select `lab@42`. Set `upstream=lab@41` in the same manifest to build applications on `registry.example.com/legacy/linux:41`. The maker rejects unlisted versions before building.

`${version}` refers only to the selected distribution version. Separate section levels with spaces. Versions share the root, `[release]` and `[bootstrap]` fields. Override individual fields in `[versions 41]`, `[versions 41 release]` or `[versions 41 bootstrap]`. In this example, version 41 keeps the common Compose package name and accepts only `docker-ce` as the engine package.

All `[release]` fields must match the host's `os-release`. Selecting `lab@42` accepts version 42 or 42.x of the server variant. With `collection=import`, import matching packages in advance when supplying the engine. Pass `-Engine` and `-Compose` to the import script if package names differ from its defaults. See [distribution profiles](docs/implementation.md#distribution-profiles).

### Alibaba Cloud Linux 4

For Alibaba Cloud Linux 3.2104 or Anolis OS 8 hosts with Docker and Compose, use the example below with `distribution=alinux@3` or `distribution=anolis@8` and keep `bootstrap=existing`. To supply engine packages, import a separate collection for the selected distribution, version and architecture.

Use `alinux@4` for the [Alibaba Cloud Linux 4.0.x RPM edition](https://help.aliyun.com/zh/alinux/getting-started/differences-between-alinux-4-and-3). The 4.2404.x DEB edition is outside this profile. If `docker version` and `docker compose version` work on the target, save the following as `example.container`, substitute your image and its health command, and run `dotnet-containerize make example.container`.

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

`bootstrap=existing` works across all target distributions. The maker skips engine package collection. The executor checks the Docker daemon, Compose plugin and `compose up` command. If a check fails, it stops without installing packages or starting Docker. The maker still needs Docker or Podman to handle application images. On the target host, deleting managed directories requires `findmnt` with JSON support. If the bundle includes migrations, provide `sh`, `tar`, `gzip`, `mktemp`, `dirname`, `wc` and `cat` as well.

To supply the engine, choose `bootstrap=offline` (the default with a target distribution) or `online`. Both require a matching RPM import. A missing collection fails the build. The maker never selects RHEL 9 repositories for this profile. If the base image repositories lack the .NET runtime your application needs, use an application image that includes the runtime.

Collect the RPMs and dependencies for the target architecture, `metadata.tsv`, `requirements.txt` and `repodata/` as described in the [collection format](docs/implementation.md#bootstrap-and-bundle-protocol). Run this example from the tool's `containerizer` source directory. Set `$resolver` to the local image reference used for collection, and `$collection` and `$source` to the absolute paths of the collection and the manifest's working source directory. Use `alinux@4_arm64` for ARM64. The import destination must be new.

```powershell
$profileName = 'alinux@4_x64'
$reference = podman image inspect $resolver --format '{{index .RepoDigests 0}}'
& ./build/Import-Bootstrap.ps1 -Collection $collection -Profile $profileName `
	-BaseImageReference $reference -Destination "$source/.containerizer/bootstrap/$profileName"
```

## Configuration

### Service defaults and variables

The tool explicitly enables Core variable fallback: named references search their namespace, its parents and global, querying every source in priority order at each level before allowing declared option defaults. Unqualified references remain `${name}`, and a found null or empty value stops fallback.

Core `Variables.Environments()` reads the default namespace live without rewriting environment names or values. Environment names ignore case on Windows and are case-sensitive on Unix/Linux; configuration and command-option names ignore case.

`output/.settings` holds shared defaults, with one section per component accepting `tag`, `repository`, `template` and `settings`:

```ini
[redis]
settings=port=16379;storage=persistent;persistence=both;password=${redis:password}

[mysql]
tag=latest
settings=root-password=${mysql:root_password};database=example

[prometheus]
template=.containerized/templates/prometheus.template
```

The component list or manifest selects the services. `.settings` provides per-parameter defaults. Explicit component values take precedence.

For a component list, the image tag comes from `service@tag`, then the service’s `tag` in `.settings`, then the [service template](docs/templates.md#root-fields) root `tag`. With a `.container` file, the service section’s `tag` takes precedence over the template’s `tag`. If all applicable values are absent, the tool uses the literal `latest`. In the example above, Redis inherits the template default and MySQL explicitly selects `latest`. An existing `tag=latest` in `.settings` also overrides the template. Remove that line to use the template default again. The tool never searches the registry for the newest stable release. The command-line `--tag` only affects the release name.

Built-in services take their case-insensitive names from `.template` files directly under the tool’s [templates](templates) directory. For example, `redis.template` provides `redis`. Use `template=redis` to select it for a differently named service.

Select a project template explicitly with `template=PATH`. Relative paths, including `./` and `../`, resolve against the final `source`. Absolute paths keep their meaning. The tool evaluates `${...}` in template paths during selection, including during `plan`. An omitted template uses the service name; an empty value or a missing/invalid selected template is an error. Companion configuration files still resolve relative to the template directory.

A template parameter can [reference a service on the same node](docs/templates.md#service-references). Suppose the `cache` parameter declares `reference=redis` and `port=default`, and the manifest names a Redis service `store`. Setting `settings=cache=store` adds a startup dependency on `store` and passes `store:6379` to the mapped environment variable or command argument. This address stays the same even if `store` sets `port=none`. Omitting the parameter’s `port` field passes only `store`.

If the client requires a connection URL, add [`format=redis://${address}/1`](docs/templates.md#formatting-a-service-reference) to the same reference parameter. The client receives `redis://store:6379/1` and the manifest keeps `cache=store`.

Only component-list commands read `.settings`. The generated `.container` records the selected template and image tag. On replay the recorded tag takes precedence even if the template default changes. Edit the manifest or generate a new plan to change an existing selection. Both application sources bypass service template defaults. A managed Web ingress must retain the built-in `nginx` template.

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

Root fields are `name`, `tag`, `version`, `engine`, `distribution`, `upstream`, `architecture`, `bootstrap`, `imaging`, `source`, `output`, `title` and `description`, plus the tool-maintained `stage=plan|complete` and the ordered `migration#1`, `migration#2`, … archive paths. A handwritten manifest may omit `stage`.

| Component field | Use |
| --- | --- |
| `package` | Packager package path. Mutually exclusive with `image`. |
| `image` | [Existing application image](#using-an-existing-application-image). A name and tag are enough. |
| `publish!<binding-id-or-alias>` | Application direct publication: auto, none, or semicolon-separated transport://IP:port values. Variables remain in drafts; missing values produce a planning warning and must be supplied before make. |
| `user` | [Application user and group](#application-users-and-writable-directories). Packages default to a service account or the built-in account. Existing images retain their own user by default. |
| `writable` | `package` only. Separate paths under the installation root with semicolons. A single `*` selects the entire application directory. |
| `health` | JSON command array starting with `CMD` or `CMD-SHELL`. By default `package` checks process liveness and `image` uses the image’s `HEALTHCHECK`. |
| `tag`, `repository`, `imaging` | Infrastructure image selection and an optional per-service bundle mode. |
| `settings` | Infrastructure parameters, listed under [Built-in services](#built-in-services). |
| `template` | Built-in template name or custom template path; defaults to the component name. See the [template reference](docs/templates.md). |
| `upstream` | Overrides the root build environment for a `package` component only. |
| `environment!NAME` | Explicit container environment value. An application may override package service values; an infrastructure component must not contradict a parameter mapping. |
| `dependencies` | Local startup dependencies for infrastructure services and [applications](#application-startup-dependencies) (`package` or `image`). Separate `component`, `component:healthy` or `infrastructure-service:initialized` entries with semicolons. See [Migrations](#migrations). |
| `runtime` | `package` only. Select an [application runtime](#application-runtimes) such as `java`, `node@24`, `python`, `dotnet`, `aspnet` or `provided`. |
| `libraries` | `package` only. Additional [native libraries](#native-libraries) separated by semicolons, such as `openssl@3;zlib`. |
| `probe-host!SITE` | Concrete probe hostname for a Web site that declares only wildcard names. |
| `file!target` | [Mount external files](#mounting-external-files) read-only for applications, infrastructure services or managed nginx. Only `package` accepts relative targets. An exact match replaces a template configuration file. |
| `data!/absolute/container/path` | An infrastructure service or managed nginx declares a shared directory with `name`. Readers use `service:name`. See [Shared data directories](docs/templates.md#shared-data-directories). |
| `digest`, `identity`, `timestamp`, `size` | Image identity recorded by the tool, plus optional display metadata, as described in [Image identities and caches](docs/implementation.md#image-identities-and-caches). |


For `package` applications, `plan` and `make` compare installed Linux paths case-sensitively. They treat `bin/server`, `bin//server` and `bin/./server` as the same location for architecture and library checks. Rebuild the package if an installation path contains `..`, multiple files resolve to one location or a file occupies a directory path. Manifest entries for `writable` and `file!` still follow their own path syntax.

Finish writing the package before running `plan` or `make`. For a `.tar.gz` file, place the matching `.sh` script alongside it. If a selected file has changed or cannot be read when Containerizer verifies its contents, the command exits with code 2. Check the files and retry.

Before connecting to the container engine, Containerizer takes a temporary snapshot for this build. Replacing the originals after that point leaves the image, Web resources and package digest unchanged for the current build. The manifest retains the original `package` path. Each invocation reads the inputs again, so a `plan` draft does not pin file contents for a later `make`.

Each `package` application needs Packager’s [`.application`](../packager/docs/application-contract.md) at the installation root. Rebuild older packages that lack this file. Its `service` selects the main unit, such as `backend@worker.service`. Other units may coexist. The package name, service name and component section name are independent. The main unit must supply one `WorkingDirectory` and one foreground `ExecStart` matching the document. A `file!` mount cannot replace either file.

`plan` and `make` read `Type=`, `User=`, `Group=`, `Environment=` and `KillSignal=` from the main unit’s `[Service]` sections. They ignore directives with the same names in other sections. The default stop signal is `SIGTERM`. Set `KillSignal=SIGINT` in the main unit to use `SIGINT`. Signal names are case-insensitive and the `SIG` prefix is optional. You can also use Linux signal numbers 1–31 and 34–64 or real-time names such as `RTMIN+1`. Empty, repeated or malformed directives and invalid signals fail planning.

The main service must keep running in the foreground. Both `plan` and `make` reject `Type=oneshot` and `Type=forking`. Configure the application to run in the foreground and update the service type accordingly.

The `.application` and `.bindings` files at the installation root and the main unit named by `service` must each be a nonempty regular UTF-8 file of at most 1 MiB. Links are invalid. If any of these files is empty, `plan` and `make` report its installed path and exit with code `2`. Documents with the same names in subdirectories and other `.service` files are ordinary payload. For example, `templates/.application` may be empty and `templates/other.service` need not follow the main unit format.

Choose an ordinary main unit or a concrete instance such as `worker@east.service`. A template such as `worker@.service` may ship as an auxiliary file. Program paths cannot end in `/` or `/.`. Supplied units use logical lines. A trailing unescaped backslash makes the next line part of the same directive.

Both `plan` and `make` check the main unit’s `ExecStart` and the `command` array in `.application`. Each must start with an absolute path or a program name without `/`, such as `publish`, `refresh` or `finish`. Separate arguments with spaces. Relative script arguments such as `./app.py` in `python ./app.py` and options such as `--config=./settings.json` are allowed.

If an older package uses `ExecStart=./worker --start`, change the program to its installed absolute path (for example, `/opt/zongsoft/server/bin/worker`) and rebuild the package. Setting `WorkingDirectory` does not make a relative program path valid. When generating a unit with Packager, you can use `--daemon-command:"./worker --start"` to expand the program path during packaging.

Start the program directly. Shell programs, `.sh` entry points, standalone `..` or `../file` references, pipes, redirection, command separators, quotes, backslashes, `$` and `%` are unsupported.

### Environment variables in packaged services

Containerizer reads `Environment=` from the main unit’s `[Service]` section. You can set multiple variables on one line. If a value contains spaces, enclose the entire `NAME=value` assignment in single or double quotes.

```ini
[Service]
Environment="FOO=one" "BAR=two" 'LABEL=two words'
Environment=FOO=last EMPTY=
```

The last assignment wins. Here `FOO` ends up as `last` and `EMPTY` is an empty string. A standalone `Environment=` clears earlier service assignments. An application manifest entry such as `environment!FOO=manifest` takes precedence and sets `FOO` to `manifest`.

- Names use ASCII letters, digits and underscores and cannot start with a digit. Manifest keys are case-insensitive, so one application cannot use both `FOO` and `foo`.
- Values can contain equals signs and literal `$` characters. Write `%%` for a percent sign, `\\` for a backslash, and `\"` or `\'` for the corresponding quote.
- Both `plan` and `make` reject unclosed quotes, quotes around just the value, leading or trailing whitespace in values, control characters, line continuations, other escapes and systemd specifiers such as `%i`. Replace `EnvironmentFile=`, `PassEnvironment=` and `UnsetEnvironment=` with explicit assignments or manifest settings.

The completed manifest and Compose file contain the final environment values. Protect both files accordingly.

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

`plan` checks the manifest and local configuration files, retains tags and leaves the engine untouched. `make` looks for a local image first and resolves a missing name through the registry. Omitting the tag selects `latest`. The container keeps the image’s entrypoint, arguments and working directory. Omitting `user` also retains the original user. `environment!` overrides individual variables. `file!` copies the file unchanged from the final `source` directory and mounts it read-only. Protect bundles containing sensitive files.

Omit `health` if the image already provides a valid `HEALTHCHECK`. An explicit check takes precedence. The build fails if neither exists. Application images always travel in the bundle, even with `imaging=online`.

**Repeat a build** with the completed manifest and a separate output directory. Its `image` value pins a repository digest or a local image ID, so moving a tag cannot change the selection. You can also supply `repository@sha256:FULL_DIGEST` or `sha256:FULL_LOCAL_ID` directly. The latter must exist on the maker. **Upgrade** by selecting the new image in the source manifest and incrementing the bundle version. When reusing a tag, build or pull its new image locally first.

Different components in one manifest can use `image` and `package`. Both follow the application maintenance, upgrade and recovery workflow. Image applications skip service templates, `settings`, `runtime` and package bindings. The tool never publishes host ports from `EXPOSE`. Managed nginx ingress, `publish!` and `probe-host!` require a `package` with the corresponding handoff assets.

### Application runtimes

Select one `runtime` in each `package` component that needs a language runtime. This includes .NET and ASP.NET Core. A draft created directly from an installation package leaves `runtime=` blank and warns when the entry requires a selection. Fill it in before `make`. A manifest with a missing required selection or an empty value fails validation. A standalone native executable can omit the field.

| Declaration | Entry in `ExecStart` | Version selection |
|---|---|---|
| `java` or `jre` | `java -jar /opt/api/api.jar` | Eclipse Temurin JRE. The [Java profile](templates/runtimes/java.profile) sets the default and lists the available builds. |
| `nodejs` or `node` | `node /opt/worker/server.mjs` | The [Node.js profile](templates/runtimes/nodejs.profile) sets the default and lists the available builds. Supports `.js`, `.cjs` and `.mjs` entry files. |
| `python`, `py` or `python3` | `python -m myapp` | [Python applications](#python-applications) support scripts, modules and ZIP applications. See the [Python profile](templates/runtimes/python.profile) for versions. |
| `dotnet` or `net` | `dotnet /opt/daemon/daemon.dll` | The application’s `runtimeconfig.json` specifies the minimum .NET patch. |
| `aspnetcore` or `aspnet` | `dotnet /opt/web/web.dll` | Select ASP.NET Core when the configuration includes `Microsoft.AspNetCore.App`. |
| `provided` | The original package entry | The package or its base already provides the runtime. No version suffix or additional language runtime installation. |

The package can constrain the manifest selection. With `--runtime:jre@17`, the manifest still needs `runtime=java` or a compatible version. Omitting the selection, choosing `java@21` or switching to `provided` fails. A package declaring `provided` requires that same choice. A static native program can omit both declarations. For Java, Node.js and Python, one or two components select a version line. Three or four require an exact match. For example, `java@21.0.13` and `java@21.0.13.1` are incompatible.

Both `plan` and `make` check the main service’s entry file. For built-in runtimes, include the launch JAR, Node.js main script, Python script or `.pyz`, or the main DLL for `dotnet` or `dotnet exec` in the package. A `runtimeconfig.json` alone cannot supply the DLL. The same check applies when the manifest alone selects the runtime.

When launching a .NET apphost directly, include its bound main DLL. A recognized `#!` script can share its name with a `.runtimeconfig.json` file without requiring a DLL. After renaming `worker` to `launcher`, the entry remains `worker.dll`. For `ExecStart=launcher`, include the host directory in the unit’s `PATH` or set `environment!PATH=/opt/zongsoft/server/bin:/usr/bin:/bin` in the manifest. The manifest takes precedence. The tools follow the search order without adding the working directory automatically.

With `environment!PATH=${app_path}`, `plan` uses an available `.env` value to locate the executable and keeps the expression in the draft. If the variable is missing, `plan` reports it and `make` checks the resolved path. The search skips known package directories with the same name. For `node node/server.js`, you can mount `file!node/settings.json` even if `PATH` includes `.`.

The same variable rules apply to `PYTHONPATH`, `PYTHONSAFEPATH`, `LD_LIBRARY_PATH` and runtime locations such as `JAVA_HOME`, `PYTHONHOME` and `DOTNET_ROOT`. In `LD_LIBRARY_PATH`, `:` and `;` separate directories. Empty elements denote the working directory. Environment values from the unit file remain literal.

For built-in shared frameworks, place `worker.runtimeconfig.json` beside `worker.dll`. Even with `runtime=provided`, a `file!` mount cannot replace the host, main DLL or its framework configuration. A single-file publish embeds its assembly and needs no external DLL. Use `runtime=provided` when relying on a runtime in the base image.

Give the application user read access to the main DLL and the required framework configuration. For built-in frameworks, exclude the matching `worker.runtimeconfig.dev.json` and avoid combining `framework` or `frameworks` with `includedFrameworks`. A `file!` mount cannot add the development configuration even if the package omits it.

Relative paths start at `WorkingDirectory` and are case-sensitive. For example, with `/opt/zongsoft/server/bin` as the working directory, `java -jar server.jar` needs `bin/server.jar` in the package. Package symlinks must resolve to a regular file. An entry under the installation root must stay inside it. Missing files, directories, special files, dangling links and cycles fail planning. A `file!` mount cannot supply a missing entry.

`runtime=provided` also checks identifiable package entries, including `java -jar worker`, `node worker` and `python manage`. Files supplied by the base image outside the installation root, system commands and modules run with `python -m` depend on the target environment. Planning does not require those files in the package.

With package `--libraries:cpp;openssl@3` and manifest `libraries=libgcc;openssl`, the draft records `libraries=libgcc;libstdc++;openssl@3`. Planning rejects conflicting or unavailable ABIs. Runtime and ELF requirements are checked separately. Replay rereads the package and checks the constraints against the recorded versions and hashes.

`runtime` and `libraries` accept the same names and aliases as [Packager](../packager/docs/application-contract.md). `plan` writes `runtime=NODE` and `libraries=CPP;stdc++` as `runtime=nodejs` and `libraries=libstdc++` in the draft and preserves those names on replay. The main unit still runs `node server.mjs`. Distribution package names such as `libstdc++6` are invalid in `libraries`.

Names and aliases are case-insensitive. You can omit the version after choosing the runtime. For example, `runtime=java` with no package version constraint uses the default in the profile. `runtime=java@21` and `runtime=node@24` select a major line. A minor line or exact release must match a listed build for the target architecture. The maker rejects unsupported versions. It never selects a different major line. For .NET, the major and minor in `runtime=aspnet@10.0` must match `Microsoft.AspNetCore.App`. A full version must match that framework’s declared minimum patch.

Packaged applications launched through `dotnet` support `dotnet app.dll` and `dotnet exec app.dll`. Absolute paths are also supported. Both `plan` and `make` reject host options such as `--runtimeconfig`, `--fx-version` and `--info` and other subcommands before the assembly. Arguments after the DLL reach the application in their original order. The same entry rules apply with `runtime=provided`. A `file!` mount cannot replace the main assembly.

When `runtimeconfig.json` declares both `Microsoft.AspNetCore.App` and `Microsoft.NETCore.App`, specify `runtime=aspnet` once. The file may start with a UTF-8 BOM. The `make` command also checks the .NET requirement of the selected ASP.NET Core patch. A conflicting .NET patch lock stops the build. Omitting `rollForward` or selecting `Minor` or `LatestPatch` permits newer patches within the same major and minor version. With `Disable`, the requested patch must be available or the build fails. Framework settings override `runtimeOptions.rollForward`. Other policies and legacy roll-forward fields are unsupported.

Built-in .NET and ASP.NET Core use the effective `DOTNET_ROLL_FORWARD`. For example, `environment!DOTNET_ROLL_FORWARD=Disable` overrides the main unit’s value and each configured framework policy. An empty value uses the configuration file. Only the three policies above are supported. With `runtime=provided`, the supplied host handles this variable.

```ini
[api]
package=./packages/api.tar.gz
runtime=java

[worker]
package=./packages/worker.deb
runtime=node@24
dependencies=api:healthy
```

Ship the executable JAR or the Node.js application with its production dependencies, including any native modules built for the target. The maker runs no Maven, Gradle or npm build. Java, Node.js and Python use verified Linux archives. Native DEB and RPM package requirements still have to resolve through the distribution’s repositories. Custom distribution profiles are optional.

To run an executable JAR on Java 8, set `runtime=java@8` or `runtime=jre@8` in the application section. For example, package the application with `--runtime:java@8 "--daemon-command:java -jar fixture.jar"` and select `java@8` in the container manifest. The maker installs the Eclipse Temurin JRE for the target architecture. You can use the built-in distribution without supplying a JRE or a custom template. Use `8` as the major version even though `java -version` displays `1.8`.

`runtime=java` and `runtime=jre` require an executable JAR. In `java -Xmx256m -jar server.jar -jar data.jar`, the entry is `server.jar` and the application receives `-jar data.jar`. Both `plan` and `make` reject `java com.example.Main -jar server.jar` because it launches a class. With `runtime=provided`, `file!` mounts require an identifiable Java entry. See [Java launch options](../packager/docs/application-contract.md#java-entry).

For `node --require ./helper.js --import ./setup.mjs ./server.mjs`, the main script is `./server.mjs`. Include it in the package and keep it clear of `file!` mounts. Use `--` to end interpreter options. Arguments after the script are passed through. An unknown option before the script or a missing main script fails planning with the built-in Node.js runtime. See the [supported option forms](docs/implementation.md#node-entry).

For built-in runtimes, prefer `java`, `node`, `python` or `dotnet` on the image’s default `PATH`. If you override `PATH` in the service or through `environment!PATH`, keep the selected runtime reachable. For example, `environment!PATH=/opt/java/bin:/usr/bin:/bin` works with `runtime=java`. Keep `JAVA_HOME` at `/opt/java` if set. Use `runtime=provided` for a bundled launcher such as `/opt/zongsoft/server/bin/java`. The maker checks the selected program without starting the application. If an earlier executable on `PATH` shadows the selected package program or built-in runtime, the final image check fails.

The completed manifest records the canonical selection, the verified `runtime-id` and, for binary archives, `runtime-sha256`. For multiple shared frameworks, the manifest records each installed version, for example `runtime-id=aspnetcore@10.0.8;dotnet@10.0.9`. Replay requires an exact match for every recorded version, even with `--refresh`. Run `plan` on the completed manifest if the lock is incomplete or you need to select new versions. Existing `image` components keep their own runtimes. Configure the managed nginx tag in `[nginx]`. Web package metadata adds the ingress automatically.

#### Python applications

Select `runtime=python`, `py` or `python3` on a `package` component. Without a more specific package constraint, both `runtime=python@3` and an omitted version select the major and minor line specified by `default` in the [Python profile](templates/runtimes/python.profile). Use `runtime=python@3.13` to select a minor line. An exact version must match a listed archive. Pin the minor line when shipping native extensions.

```ini
[server]
package=./packages/server.rpm
runtime=python
environment!PYTHONPATH=/opt/server/vendor
```

The package can use the following service entry.

```ini
[Service]
WorkingDirectory=/opt/server
ExecStart=python -m uvicorn server:app --host 0.0.0.0 --port 8080
```

Use standard CPython with a glibc-based Linux image. The interpreter is installed under `/opt/python` and takes precedence on `PATH`. System Python stays intact. `py` is a manifest alias. Launch with `python`, `python3` or a matching versioned name such as `python3.13`. The corresponding absolute paths under `/opt/python/bin/` also work. Select `runtime=provided` to use `/usr/bin/python3` or an interpreter in a bundled virtual environment.

| Example `ExecStart` | What the maker checks |
|---|---|
| `python3 -u main.py` | The script is readable relative to the working directory or at its absolute path. |
| `python -m myapp.worker` | The search path contains a runnable module or a package with `__main__.py`. |
| `python worker.pyz` | The ZIP application contains a top-level `__main__.py`. |
| `python --check-hash-based-pycs always app.py` | The [Python option](https://docs.python.org/3/using/cmdline.html#cmdoption-check-hash-based-pycs) takes a separate value (`default`, `always` or `never`). The entry script is `app.py`. |

Managed Python rejects application entries using `python -c` or standard input. `make` does not start the application or import the `server:app` argument passed to Uvicorn. Listener and publication settings still come from `.bindings` in the installation root.

**Bundle production dependencies.** Prepare them in a build environment matching the target Linux architecture, Python ABI and system libraries. For example, run `python -m pip install -r requirements.txt --target ./publish/vendor` during the application build. Package `publish/vendor` as `vendor` under the installation root. The example points `PYTHONPATH` at that directory. You can also ship packages alongside the entry script. Avoid copying a development machine’s `.venv`. Containerizer never runs `pip install` or contacts PyPI. Use [`libraries`](#native-libraries) to supply system libraries required by native extensions.

Managed Python defaults to `PYTHONUNBUFFERED=1` for prompt logging and `PYTHONDONTWRITEBYTECODE=1` to avoid bytecode writes in the application directory. Service environment settings and `environment!NAME` can override these defaults. The maker leaves `PYTHONHOME`, `PYTHONPATH` and `VIRTUAL_ENV` unset. Interpreter options such as `-E` and `-I` affect environment handling and module lookup.

For `python -m app.worker`, `file!` cannot replace the module, a package initializer or `__main__`, or introduce a same-name extension module that could take precedence. `plan` checks `.py`, standalone `.pyc`, `.so` and `.abi3.so` files. For built-in Python it also checks the standard library ZIP archive and entry candidates in the standard library, `lib-dynload` and enabled `site-packages` directories. Conflicts involving interpreter-specific extension suffixes or `__pycache__` files are reported during `make` using the Python installed in the image. For example, with `runtime=python@3.13`, `file!/opt/python/lib/python3.13/lib-dynload/app/worker.py` conflicts with this entry.

Even without `file!`, `plan` reports missing variables in `PYTHONPATH` and `PYTHONSAFEPATH` expressions used for module lookup and preserves the expressions in the draft. `-E` and `-I` ignore both variables, `-P` and `-I` skip the default working directory, and `-S` disables directories added by `site`.

### Native libraries

Go, Rust, C and C++ applications can omit `runtime`. For a Linux ELF executable launched directly from the package, `plan` checks the architecture and lists detected dependencies. Both conventional static executables and static PIEs can omit `libraries`. Without explicit library requirements, `make` checks executable permissions and skips the final image library scan. They still use the selected `upstream` for application installation, account setup and health probes.

```ini
[gateway]
package=./packages/gateway.tar.gz

[engine]
package=./packages/engine.rpm
libraries=openssl@3;zlib

[worker]
package=./packages/worker.deb
runtime=node
libraries=libunwind
dependencies=gateway:healthy
```

Directly launched package files such as `/opt/zongsoft/server/bin/server` must be Linux ELF executables or scripts with an absolute `#!` interpreter line, for example `#!/usr/bin/env python3` with LF line endings. Plain text, Windows binaries and a missing packaged program fail `plan`, including with `runtime=provided`. The foreground command restrictions still apply. `make` checks that the application user can read and execute the script and execute its interpreter. For `#!/usr/bin/env python3`, `make` only checks execute access to `/usr/bin/env`. Ensure the image can find `python3` on `PATH` and provides the dependencies of the script. When using `file!`, put the program name immediately after `env -S`, as in `#!/usr/bin/env -S python3 -u`. If options, assignments or quotes obscure the program name, `plan` rejects the mount.

Only `package` components accept `libraries`. Separate case-insensitive names with semicolons. These libraries supplement the entrypoint and runtime requirements, for example for `dlopen` plugins, JNI or native Node.js extensions. With `runtime=provided` the package or base image supplies the language runtime. You can still request shared libraries. `dependencies` controls component startup order independently.

| Built-in names | Purpose |
|---|---|
| `glibc` | Use the GNU C library and loader from the base image. The maker never forces a glibc replacement. |
| `libgcc`, `libstdc++`, `libatomic`, `libunwind` | Compiler runtime, C++ standard library, atomic operations and stack unwinding. `stdc++` and `cpp` are aliases for `libstdc++`. |
| `openssl`, `zlib`, `zstd`, `icu` | TLS and cryptography, compression and internationalization. |

The [built-in profiles](templates/libraries) map logical names to packages for the build distribution. Use `@` to require a known ABI, such as `openssl@3`. Arbitrary package names, installation commands and undefined versions are rejected. Packages must be available in the selected repositories for the target architecture. The package manager still resolves the application’s own DEB or RPM requirements.

Before writing the archive, `make` checks the loader, shared libraries and available symbol version information in the image. If a required `GLIBC_` or `GLIBCXX_` version is missing, select a compatible `upstream` or rebuild for that target. Dynamically linked musl programs need a matching loader and libraries. Ship unlisted libraries with the application and set the appropriate search path, or provide them in the base image. See [native library resolution and verification](docs/implementation.md#native-library-resolution-and-verification) for coverage limits.

### Application users and writable directories

For a `package`, Containerizer selects the process identity in the following order. Installation still runs as root during the build. The account lives inside the application image.

1. The explicit `user` setting on the component.
2. Static `User=` and optional `Group=` in the `[Service]` section of the main `.service` file selected by `.application`.
3. The built-in `app:app` account with UID and GID `12001`, login disabled and home directory `/home/app`.

Save the main service file as UTF-8 with or without a BOM. Both `plan` and `make` read and validate the account even when `[Service]` is the first line. They reject `DynamicUser=yes`, duplicate identity directives, missing values and `Group=` without `User=`. A manifest’s explicit `user` still requires valid account directives in the main unit.

```ini
[api]
package=./packages/api.deb
runtime=aspnet
user=21001:21002
writable=cache;uploads/data

[upgrader]
package=./packages/upgrader.rpm
runtime=provided
writable=*

[worker]
image=team/worker:1
user=worker:staff
```

- For packages, `user=UID:GID` selects numeric IDs for the built-in `app:app` account. Conflicts involving the account, group or home directory fail the build. For an existing image, the override only sets the process identity. It creates no accounts and leaves the image unchanged.
- `user=worker:staff` selects an existing user and group. `user=worker` or a single UID selects the primary group of that account. `make` looks up accounts after package installation or in the existing image. Missing or ambiguous entries fail the build. The generated `user-id` in the completed manifest verifies the mapping on replay.
- Use `user=root` or `user=0:0` only when root privileges are required. Both produce a warning. Replay of a `stage=complete` package manifest without `user` follows the same order and uses `12001:12001` when the main unit specifies no user. Infrastructure services and managed nginx keep their template settings.

The working directory must be within the package installation root. Containerizer prepares `logs` under the working directory by default and preserves the installed permissions of other application files. Paths in `writable` are relative to the installation root. Containerizer creates missing directories and grants the process user recursive read and write access. With `/opt/api` as the installation root and `/opt/api/bin` as the working directory, the example grants access to `/opt/api/bin/logs`, `/opt/api/cache` and `/opt/api/uploads/data`. Absolute paths, `.`, `..`, empty path segments, links and special files are invalid.

**Reserve `writable=*` for applications that need to update themselves.** Use it alone to include the installation root, all subdirectories and hidden files. This allows changes to executables and configuration and produces a warning. `writable=/` is invalid. This setting creates no host mounts. Changes affect only this application container, disappear when it is recreated and do not update other containers.

### Mounting external files

Declare `file!target=source-file` on the component that reads the file. A `package` application can omit the installation root (`InstallPath`) from the target. For a package installed in `/opt/zongsoft/server` with `/opt/zongsoft/server/bin` as its working directory, the following manifest mounts three read-only files.

```ini
[gateway]
package=./packages/gateway.deb
writable=config
file!appsettings.json=./conf/prod.json
file!./config/database.json=./conf/database.json
file!/etc/gateway/ca.crt=../certs/ca.crt
```

| Target in the container | Source on the build machine |
| --- | --- |
| `/opt/zongsoft/server/appsettings.json` | `./conf/prod.json` |
| `/opt/zongsoft/server/config/database.json` | `./conf/database.json` |
| `/etc/gateway/ca.crt` | `../certs/ca.crt` |

- **The target** uses Linux paths. Both `config/database.json` and `./config/database.json` resolve against the installation root declared by the package. If another package installs in `/opt/acme/server/api`, relative targets follow that root. Absolute targets stay fixed. Existing images, infrastructure services and managed nginx require absolute targets.
- **The source** must be a readable regular file on the build machine. Relative paths resolve against the final `source` directory. You can use `./`, `../`, `${...}` variables or absolute paths. Several targets can share a source. The draft produced by `plan` preserves literal `${...}` and backslashes in source paths. `plan` checks local files. `make` copies the bytes into the bundle without expanding variables in the contents. Protect bundles containing sensitive information.
- You can mount a new file without creating a placeholder. Mounting over a regular file makes the external copy visible in the container. It stays read-only even in a writable directory or with `writable=*`. Remove the declaration, rebuild and upgrade to expose the original file in the image again.
- For a `package` application, **`file!` cannot replace startup files**. These include the startup program, its `#!` interpreter, the program selected by `env`, recognized DLLs, JARs, Node.js or Python entry files, and executables of the selected built-in runtime. The check still applies with `runtime=provided`, `user=root` or `writable=*`. If the example above starts with `java -jar ./gateway.jar`, both `plan` and `make` reject `file!bin/gateway.jar`. Rebuild the application package to update its entrypoint.
- With `runtime=provided`, even entries without a filename extension are protected. When the working directory is the installation root, `python bin/manage` blocks `file!bin/manage` and `java -jar bin/worker` blocks `file!bin/worker`. You can still mount `file!settings.json` for either command. If Containerizer recognizes the interpreter but cannot identify the entry, as with `python -c ...`, it rejects any `file!` mount. Use an explicit entry file or omit `file!`.
- Targets cannot contain `..`, empty segments or an interior `.`. Targets on the same component cannot coincide or nest. A mount cannot replace a directory, traverse a package link or override package metadata such as `.bindings`. The source and its ancestors must be free of symbolic links. Linux targets are case-sensitive. Manifest keys are case-insensitive, so use distinct spellings such as `file!config/A.json` and `file!./config/a.json` for targets that differ only in case.

The host mounts files from the verified release directory and needs no access to the build machine. Rebuild and upgrade to deploy changes to the source files.

### Application startup dependencies

Both `package` and `image` applications can declare `dependencies`. To start a packaged gateway once the `worker` above is healthy, add this section to the same manifest.

```ini
[gateway]
package=./packages/gateway.deb
runtime=aspnet
dependencies=worker:healthy
```

For a gateway image with a built-in health check, replace both `package` and `runtime` with `image=team/gateway:release`. Keep `dependencies`.

`worker` and `worker:healthy` mean the same thing. The target can be another application (`image` or `package`) or an infrastructure service anywhere in the manifest. A packaged application's default health check only verifies that its process is alive. Set `health` on the upstream when the gateway needs to wait for it to accept requests.

Only infrastructure services can be the target of `initialized`. If the gateway also needs a database initialized by a [migration](#migrations), use `dependencies=worker:healthy;store:initialized` and declare `migration#1.provides=store:initialized` on the migration.

Each component’s `dependencies` can specify only one state per target. Target names are case-insensitive, so `store;STORE:healthy` creates one health dependency. Both `plan` and `make` reject `store:healthy;store:initialized` in either order. A component can still override the default state from a template or service reference with one explicit declaration.

`plan` rejects missing targets, cycles, invalid states, missing initialization providers and dependencies on managed ingress. Applications still start after all migrations finish and all infrastructure is healthy. The executor rechecks direct dependencies before each gateway start or restart. A failed check blocks the operation. Restarting the gateway alone leaves its upstreams running. Supply connection addresses through application configuration.

### Web handoff and publication

An application with sites in the installation-root JSON .bindings and complete .web/nginx/<package-name>.conf plus .conf.template assets joins a managed nginx ingress automatically. Several applications can share it. Root .bindings is required for all three package formats, including applications without Web assets.

Nginx TCP/UDP ports come from the packaged bindings and are published on 127.0.0.1 at the same port by default; a numeric override applies to both transports when both are declared. UDP is not probed as TCP/HTTP. Remap or disable them with a `container-port:host-port` list:

```ini
[zongsoft.web]
package=web/default/.packages/zongsoft.web@1.0.0-x64.deb
runtime=aspnet

[nginx]
settings=port=80:18080,443:none
file!/etc/ssl/zongsoft/fullchain.pem=./certs/fullchain.pem
file!/etc/ssl/zongsoft/key.pem=./certs/key.pem
```

Here container port 80 prefers host port 18080 and container port 443 stays internal. A published wildcard-only site also needs a matching concrete `probe-host!SITE` name, and the site name and certificate paths must match the package content. External file declarations belong to the nginx component that uses them, and the ports are fixed when the manifest is written — editing `.settings` later does not change a saved bundle. Containerizer does not guess sites, issue certificates, or rewrite application callbacks and redirects.

### Migrations

Migrations come from [Migrator](../migrator/README.md) as `<name>(migrate)@<version>_linux-<architecture>.tar.gz` archives with matching `.sh` launchers, selected by `--migration:<directory>` while planning or listed as `migration#N` fields in a manifest. Selected versions must be unique and run in ascending order.

Both `plan` and `make` reject tar, deb and rpm application packages with an embedded migration (exit code 2), even if the manifest also declares a migration. Rebuild the application package without Packager's `--migration` option. Keep the migration archive and matching `.sh` outside the application package and point a `migration#N` field in the manifest's root section to the archive.

You may store application packages and standalone migration archives named by Migrator in the same directory. Automatic package selection skips these archives. Do not set `package` to a migration archive.

During the build, Containerizer collects the migration files without executing SQL. Target installation and local preview execute the migrations. Rebuild the migration package after changing its connection settings.

Migration connections must use addresses and published ports reachable from the installation host. For databases or object storage included in the bundle, use the host loopback address. Application-container service names are not migration connection addresses. During local preview, the installation host is the isolated validation container, whose network differs from the maker machine.

#### Waiting for database initialization

Suppose `client` needs tables in MySQL and a healthy Redis instance. The custom `client.template` supplies the connection settings. The migration package connects to MySQL at `127.0.0.1:13306` on the installation host.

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

1. Start `store` and `redis`. Both `store:healthy` and `store` require the container health check to pass.
2. Run the first migration once `store` is healthy. Success followed by a passing `check` satisfies `store:initialized`.
3. Recheck the health of both `store` and `redis` before starting `client`. Use `dependencies` for ordering and [service references](docs/templates.md#service-references) for addresses and ports.

`migration#N.dependencies` lists the infrastructure required by a migration and can request `initialized` from earlier migrations. Each `migration#N.provides` entry must have the form `service:initialized`. Its target automatically joins the health checks for that migration. Both fields accept semicolon-separated lists and can be used independently. Only one migration may provide each initialization state. Use manifest section names, including aliases. A component can override the state for a given template dependency in its own `dependencies` field.

Omitting both fields preserves the requirement that all infrastructure be healthy before the migration. Check for cycles when combining both forms. Edit explicitly scheduled archives and dependencies in the manifest. The `--migration` option cannot replace them. Missing providers, unknown services, invalid states and cycles fail the build. For a database initialized outside the bundle, specify `store:healthy` on the component.

`initialized` uses the migration success record and local `check`. It does not query tables or accounts. After replacing, restoring or clearing a database, verify the actual data and its corresponding migration state separately.

## Built-in services

Services with a default listener provide `port`. Services with writable data mounts also provide `storage=persistent|temporary`, defaulting to persistent. Ports bind to `127.0.0.1` by default. An asterisk marks a required parameter; parameters without a stated default are optional.

| Service | Default host ports | Specific settings |
| --- | --- | --- |
| caddy | 80 | — |
| canal-server | 11111 | `mysql*=mysql`, `destination*=example`, `user*=canal`, `password*`, `server-id`, `filter`, `exclude`, `metrics-port` |
| clickhouse | 8123 | `native-port` |
| consul | 8500 | Standalone development mode |
| consul-client | 8500 | `server*=consul-server`, `datacenter*=dc1`, `node` |
| consul-server | Unpublished | `datacenter*=dc1`, `node` |
| elasticsearch | 9200 | `password*` |
| emqx | 1883 | `dashboard-port`, `websocket-port` |
| etcd | 2379 | — |
| filebeat | Unpublished | `logstash=logstash`, `elasticsearch`, `path*=/logs/*.log` |
| grafana | 3000 | `admin-password*` |
| haproxy | 80 | — |
| influxdb | 8086 | — |
| kafka | 9092 | — |
| kibana | 5601 | `elasticsearch*=elasticsearch`, `user*=kibana_system`, `password*`, `language=en` |
| logstash | 5044 | `elasticsearch*=elasticsearch`, `user*`, `password*`, `api-port` |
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
| rocketmq-broker | 10911 | `namesrv*=rocketmq-namesrv`, `remoting-port`, `grpc-port` |
| rocketmq-dashboard | 8082 | `namesrv*=rocketmq-namesrv`, `proxy=rocketmq-broker` |
| rocketmq-namesrv | 9876 | — |
| rustfs | 9000, 9001 | `access-key*`, `secret-key*`, `console-port=127.0.0.1:9001` |
| sqlserver | 1433 | `password*`, `accept-eula*`; x64 only |
| tdengine | 6041, 6060 | `console-port=127.0.0.1:6060` |
| valkey | 6379 | Same as Redis |
| xxl-job-admin | 8080 | `mysql*=mysql`, `database*=xxl_job`, `user*`, `password*`, `language=zh_CN`, `retention=30` (x64 only) |
| zipkin | 9411 | `sampling=1.0` |
| zookeeper | 2181 | — |

Except for nginx mapping lists, a port parameter accepts `16379` (loopback), `192.0.2.10:16379`, `[::1]:16379` or `none`. It changes host publication only, never the container listener; `none` keeps the port reachable from inside the bundle only. Auxiliary ports stay unpublished by default, except the RustFS and TDengine consoles. Services without writable data directories reject `storage`. Filebeat collects files without publishing a port.

[Canal and XXL-JOB](docs/templates.md#canal-and-xxl-job) wait for MySQL initialization by default. [Elastic log collection](docs/templates.md#elastic-log-collection) covers HTTPS certificates, service accounts, shared nginx logs, pipeline replacement and direct Filebeat output. [Zipkin](docs/templates.md#zipkin) uses in-memory storage by default.

`temporary` storage uses anonymous volumes: data survives stopping, starting or restarting the same container and is removed when the tool deletes that container. Starting infrastructure never implicitly recreates existing containers. Persistent directories survive an ordinary uninstall and require an explicit purge; changing settings does not migrate old data.

Redis and Valkey accept `both`, `rdb`, `aof` or `none` for `persistence`; AOF syncs every second and RDB uses the default snapshot schedule. `password` defaults to empty and, when set, configures both authentication and the matching health check. `maxmemory` and `maxmemory-policy` use the syntax accepted by the selected image, and storage is independent of persistence.

Run `dotnet-containerize plan consul-server consul-client --name:example --version:1.0` for a single-node Consul deployment. The Server stays on the container network by default. Once the Client joins it, applications use `consul-client:8500` and the host uses `127.0.0.1:8500`. For a Server alone, declare `consul-server` and set `settings=port=8500` to publish its HTTP API. See the [Consul example](docs/templates.md#consul) for custom service names.

`consul` retains standalone development mode. Its in-memory key/value data and service catalog disappear on restart, even with `storage=persistent`. Use `consul-server` for durable state.

For a single-node RocketMQ setup, run `dotnet-containerize plan rocketmq-namesrv rocketmq-broker --name:example --version:1.0`. Declare both services. The Broker waits for the NameServer’s health check and starts with the embedded Proxy. In the bundle network, use `rocketmq-namesrv:9876` for name resolution or `rocketmq-broker:8081` for gRPC. See the [RocketMQ example](docs/templates.md#rocketmq) for custom service names and host access.

To generate a plan with the optional console, run `dotnet-containerize plan rocketmq-namesrv rocketmq-broker rocketmq-dashboard --name:example --version:1.0`. Once deployed, Dashboard connects to the NameServer and the Broker’s embedded Proxy over the container network. Open `http://127.0.0.1:8082` on the host. The template leaves login disabled by default. Restrict access to trusted users.

Parameters do not activate management features that an image lacks, and they never rewrite credentials in an existing database. SQL Server's `accept-eula` must be set by the operator according to its license. Caddy and haproxy are standalone ingress templates that do not consume applications' nginx assets, so their configuration must come from the selected image or a custom template. See the [template reference](docs/templates.md) for repositories, auxiliary ports and parameter mappings.

## Local preview

`run` starts with a clean system and rejects `bootstrap=existing` bundles. Build a preview bundle with `offline` or `online`.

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

All installations on a host share `/usr/local/bin/containerizer`. The `install`, `prepare` and `upgrade` commands check the system executor, even when you reinstall the same bundle. They update it automatically when the bundled executor is newer and compatible with all registered installations.

If `containerizer --protocol` omits `version`, use the new bundle's executor for the first update. Run `./install.sh` from the extracted bundle, or use `./containerizer prepare BUNDLE --name NAME` or `./containerizer upgrade BUNDLE --name NAME` there. The old system command still follows its original rules. Run `containerizer --protocol` again to verify the installed version.

On first installation or reinstallation after ordinary uninstall, the executor starts infrastructure services in dependency order. If `client` depends on `store` through a [service reference](docs/templates.md#service-references) or `dependencies`, the executor waits for the container health check on `store` to pass before starting `client`. An explicit `containerizer restart client --name example` also checks the infrastructure service’s direct dependencies first. Upgrades reuse running infrastructure.

The executor checks the prerequisites of each explicitly scheduled migration and checks all infrastructure before starting applications. An infrastructure health failure or timeout during installation returns exit code `6` and preserves maintenance mode and the original transaction. After fixing the cause, run `containerizer recover --name example`, then `containerizer start --name example` to start applications and ingress.

### What the archive contains

| Path | Content |
| --- | --- |
| `install.sh`, `uninstall.sh` | Thin root launchers for the bundled executor. |
| `containerizer` | Native AOT executor with embedded English and Simplified Chinese resources. |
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

On Linux, `--purge` removes symbolic links inside verified service data directories, including dangling links, without following them to their targets. The managed directory itself, its ancestors and the `.containerizer-owner` marker must not be links. If ownership cannot be verified or a nested mount is present, cleanup stops with exit code `9` and retains the `CleanupFailed` state. Verify ownership, resolve the problem and run `containerizer uninstall --name NAME --purge` again.

### Upgrades and migrations

Upgrades allow changes to applications, application configuration and ingress. Keep the target system constraints, infrastructure image identities, effective infrastructure configuration and bootstrap package set unchanged. Upgrades cannot switch into or out of `bootstrap=existing`. An ordinary uninstall followed by a reinstall still runs these checks.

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

Application packages require Packager's root `.application` and `.bindings` files. Web applications also need complete proxy assets. See [Packager declarations](../packager/README.md#application-bindings). Add overrides to an existing application component whose package supplies aliases `web`, `garnet` and `receiver`:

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
