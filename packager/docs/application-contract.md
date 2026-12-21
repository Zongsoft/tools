# Application runtime requirements and package handoff

[English](application-contract.md) | [简体中文](application-contract.zh-Hans.md)

[Packager](../README.md) records the main service and its requirements. [Containerizer](../../containerizer/README.md) checks these declarations against the installed files and the application component in the manifest during planning and image preparation.

## Declarations and ownership

| Input | Owner | Meaning |
|---|---|---|
| `--runtime:java@21` | Packager | Declare a language runtime and an optional version constraint. |
| `--libraries:libstdc++;openssl@3` | Packager | Declare extra native libraries and optional ABIs, including plugins and late loading. |
| `--dependencies` | Packager | Declare relationships for the target system package manager. |
| `runtime`, `libraries` | Containerizer | Select a runtime within the package constraints, add libraries and prepare and verify the distribution-specific image. |
| `dependencies` | Containerizer | Set component startup order and readiness conditions. |

Packager validates the command, installed paths, runtime family, framework metadata and ELF architecture offline and ships the requirements. A standalone installation relies on its target environment to satisfy them. Distributions and standalone archives supply runtimes differently, so declaring Java does not automatically add a distribution-specific JRE package dependency. Containerizer owns artifact downloads, hashes, caching, system library mapping and final version probes.

## File and identity

All three formats store `.application` as a regular UTF-8 JSON file with mode `0644` at the installation root when a service is present. The file is independent of [`.bindings`](implementation.md#binding-document) and uses the same limits of 1 MiB and 32 levels. Payload collisions, links, duplicate properties, unknown fields or versions and explicit `null` values are invalid.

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

- Generated and existing services use the same model. Write the file for a service. Omit the file for packages without a service and reject service-only requirements for those packages.
- `service` names the main unit relative to the installation root. The main unit uses UTF-8 with or without a BOM. Packager preserves the original bytes of a supplied unit. Both tools skip a leading BOM when reading its directives. The example uses `@` as part of the systemd instance name. Package metadata supplies package identity and the manifest section names the container component. Validate all three independently. Auxiliary units do not participate in main entry selection.
- `directory` is a normalized installation-relative path. Use `.` for the root. Reject traversal and escaping links. `command` contains the complete ordered argument array parsed with the shared rules. The consumer verifies it and the directory against the selected unit’s `ExecStart` and `WorkingDirectory`. A mismatch fails. The unit and manifest continue to supply account, environment and stop signal settings.
- Both `runtime` and `libraries` are optional. Store canonical names and explicit constraints. Omit build host versions, default artifacts, environment values, credentials and download locations. Reject `file!` mounts over this document.

The required fields are `version` (integer `1`), `service`, `directory` and `command`. Optional `runtime` is a string and `libraries` is a nonempty array of strings. The writer normalizes aliases, merges compatible duplicate libraries and sorts them by name. The main unit must contain exactly one working directory and one foreground command in its `[Service]` section. Rebuild older packages without this document before using them as `package` applications.

The account, group, environment variables and stop signal stay in the main unit. Both tools use the same [service parser](../../.shared/ApplicationDocument.Service.cs). Packager preserves supplied units. Containerizer checks whether the account and environment declarations can be used in a container during planning. These directives add no fields to `.application`.

Select an ordinary main unit or an instance such as `worker@east.service`. A template such as `worker@.service` needs an instance. The parser replaces an unescaped trailing backslash with a space and skips intervening `#` and `;` comment lines before reading directives. Text such as `ExecStart=` or `User=` on a continuation belongs to the preceding directive. A dangling continuation fails validation. Container environment assignments still require a single line.

For each installed entry that Packager checks when generating `.application`, validation and archive encoding read the same snapshot. A supplied unit keeps its original bytes, including the BOM and line endings. RPM file digests use the same bytes as the CPIO payload. Snapshots last for one packaging operation and add no fields to the document.

Runtimes and libraries have separate [name and alias tables](../../.shared/ApplicationDocument.Requirements.cs). Package creation, package reading and manifest planning use the same case-insensitive lookup for each category. The document and draft store canonical names. For example, `JRE@21` becomes `java@21`, and `cpp` and `stdc++` merge into `libstdc++`. `provided` selects the application or base image as the runtime supplier and takes no version. Alias resolution leaves executable names, ELF shared object filenames and distribution package names unchanged.

`command[0]` and the first token of the main unit’s `ExecStart` must match and must be an absolute path or a program name without `/`. Readers never prepend `WorkingDirectory` to the program. When generating a unit from `--daemon-command`, Packager expands `./worker` and writes the absolute path in both places. A supplied unit is preserved verbatim and can keep `./app.py` as an argument in `python ./app.py`. Both tools reject program paths ending in `/` or `/.` before normalization.

When the main unit directly launches a packaged program by path, Packager applies the [file mode rules](../README.md#file-modes) to that entry for both supplied and generated units. The package entry carries the mode. `.application` does not store a separate copy.

On Linux, a directly launched package entry must be an ELF file with an executable entry address or a script with a valid `#!` line. Explicit file paths cannot denote the installation root or a directory, or end in `/` or `/.`. Built-in interpreter location checks normalize absolute paths while preserving the original service arguments.

For a program name without `/`, both tools search the package in Linux `PATH` order. Empty elements denote the working directory. Relative elements start there. Packager reads `Environment=PATH=…` from the main unit. Containerizer gives precedence to the manifest’s `environment!PATH`. Both use the tool-defined system search path by default, preserve the original command and ignore the build machine’s `PATH`. The search skips same-name directories, including those implied by the parent paths of package entries.

Both tools use the [same entry model](../../.shared/ApplicationEntry.cs) for the selected package executable, entry file, framework configuration path or Python module. Identified files under the installation root must ship in the package. Packager snapshots each selected installation entry, including automatically discovered DLLs and files from explicit commands or supplied units. When the runtime is omitted or `provided`, the target environment may supply a file outside the root if the package leaves its path and parent directories available. Ordinary arguments to custom commands do not imply files.

<a id="java-entry"></a>

### Java launch commands

Declaring or selecting built-in Java requires the executable JAR mode of the [Java launcher](https://docs.oracle.com/en/java/javase/21/docs/specs/man/java.html). Use `java [options] -jar file.jar [args]`. The JAR path can be absolute or relative to the working directory and must end in the case-sensitive suffix `.jar`.

- `-cp`, `-classpath` and `-p` take a separate value. `--class-path`, `--module-path`, `--upgrade-module-path`, `--add-modules`, `--limit-modules`, `--add-exports`, `--add-opens`, `--add-reads`, `--patch-module` and `--enable-native-access` accept a separate value or `=value`. Separate values and JAR paths cannot start with `-` or `@`.
- Options such as `-Dprofile=prod`, `-Xmx256m`, `-XX:+UseG1GC`, `-javaagent:agent.jar`, `-ea` and `--enable-preview` each occupy one argument. See [JavaEntry](../../.shared/JavaEntry.cs) for the full set of recognized forms. The tools do not expand `@argfiles` or validate individual JVM settings against the target version.
- Class, module and source-file launches, help, version queries and `--dry-run` do not qualify. An unrecognized option or a missing option value before the entry fails validation.
- In `java -jar app.jar -jar data.jar`, the entry is `app.jar`. The `command` array retains the following `-jar data.jar` as application arguments.

### .NET host commands

When the main unit launches a program named `dotnet`, the accepted forms of `command` are `dotnet <assembly.dll> [application arguments…]` and `dotnet exec <assembly.dll> [application arguments…]`. Both tools check this grammar when reading the main unit, even when the package omits `runtime` or uses `provided`. Assembly paths can be absolute or relative to the working directory. The `.dll` extension check ignores case and the path retains its original spelling. Prefix a filename starting with `-` or `@` with `./` to identify it as a path.

Host options, other subcommands and a `--` separator before the assembly are unsupported. After the assembly, `--info`, `--runtimeconfig` and other DLL names are application arguments. Built-in .NET and ASP.NET Core use the matching `.runtimeconfig.json` beside the entry assembly for framework requirements.

When launching a Linux apphost directly, resolve the [bound assembly](../../.shared/DotnetEntry.AppHost.cs) relative to the actual host directory. The package must include the main DLL even when the runtime is omitted or set to `provided`. Renaming the host preserves the binding. Single-file hosts embed the assembly and need no external DLL. Both tools use the ELF binding first, then recognize interpreter commands. For an ELF program with no recognized binding or interpreter name, a matching framework configuration triggers a same-name DLL check. Recognized `#!` scripts skip this fallback. Built-in shared frameworks require the configuration beside the main DLL.

For built-in shared frameworks, both tools reject `.runtimeconfig.dev.json` beside the main assembly and any configuration combining `framework` or `frameworks` with `includedFrameworks`. Other deployments can include the development configuration. Containerizer protects both configuration paths against `file!` mounts even when the development file is absent.

The last `Type=` assignment in the main service takes effect. Packager preserves the unit contents. Containerizer requires a foreground process and rejects `oneshot` and `forking`. Service type, candidate paths and framework probe results do not add fields to `.application`.

Both tools skip one leading UTF-8 BOM when checking framework configuration. A `rollForward` setting on `framework` or an item in `frameworks[]` overrides `runtimeOptions.rollForward`. Values are case-insensitive. `Disable` requires an exact patch. An omitted value, `Minor` and `LatestPatch` require at least the declared patch within the same major and minor version. The tools reject other values, legacy `applyPatches` and `rollForwardOnNoCandidateFx` settings, and duplicate properties.

Packager validates the packaged configuration. For built-in .NET and ASP.NET Core, Containerizer merges the main unit environment with manifest overrides. A nonempty `DOTNET_ROLL_FORWARD` overrides every framework and global policy. Supported values are `Disable`, `Minor` and `LatestPatch`. An empty value uses the configuration, which must still meet the rules above. Installation, cache checks and locked replay use the effective policy. With `provided`, the actual host interprets this variable.

## Resolution and failures

1. The manifest still selects managed runtimes explicitly. Package metadata cannot supply a missing selection. Native programs without an external language runtime can omit `runtime`. An explicit `provided` selects the package or base image as the supplier and conflicts with built-in provisioning.
2. Normalize aliases, require the same family and intersect version constraints. A package requiring `java@21` limits a manifest selecting `java` to the 21 line. Selecting `java@17` fails. For runtime archives, one or two components match a prefix of complete numeric components. Three or four components require exact equality. Ignore the build suffix after `+`. The requirements `java@21.0.13` and `java@21.0.13.1` are disjoint in either order. Use the profile default only when neither side supplies a version. Preserve every shared framework minimum from the entry’s `runtimeconfig.json` for .NET and ASP.NET Core.
3. Combine explicit library requirements from both inputs. An explicit ABI narrows an unversioned requirement of the same name. Reject incompatible constraints, unknown names and ABIs unavailable for the target distribution at planning time. Check ELF and runtime library requirements independently. A static executable can omit both fields.
4. Keep actual version and digest locks in the completed manifest. Reread the package on replay and reject any constraint conflicting with a lock.

## Handoff verification

Both makers link [ApplicationDocument](../../.shared/ApplicationDocument.cs), [requirement validation](../../.shared/ApplicationDocument.Requirements.cs), the command and path parsers and the [ELF reader](../../.shared/ElfFile.cs). They build and ship independently. The [cross-tool regression](../../containerizer/test/verify-packages.sh) builds real packages and replans their drafts. [Producer tests](../test/PackageCommandTest.Application.cs), [consumer tests](../../containerizer/test/PlanningTest.Application.cs) and [replay tests](../../containerizer/test/ContainerBundleBuilderTest.Runtime.cs) cover invalid input, tampering and replacement packages.
