using System.IO;
using System.Text;
using System.Formats.Tar;
using System.IO.Compression;
using System.Threading.Tasks;
using System.Collections.Generic;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class PlanningTest
{
	[Theory]
	[InlineData("api.tar.gz", "java", "java -Xmx128m -jar ./missing.jar", "missing.jar")]
	[InlineData("api.deb", "python", "python3 -u missing.py", "missing.py")]
	[InlineData("api.rpm", "py", "python /opt/zongsoft/api/bin/missing.pyz", "missing.pyz")]
	[InlineData("api.deb", "dotnet", "dotnet missing.dll", "missing.dll")]
	[InlineData("api.rpm", "aspnet", "dotnet exec ./missing.dll --flag", "missing.dll")]
	[InlineData("api.tar.gz", "node", "node --require helper.js missing.mjs", "missing.mjs")]
	[InlineData("api.rpm", "provided", "java -jar missing.jar", "missing.jar")]
	[InlineData("api.tar.gz", "provided", "java -jar worker", "worker")]
	[InlineData("api.rpm", "provided", "python manage", "manage")]
	[InlineData("api.deb", "provided", "node app.js", "app.js")]
	[InlineData("api.rpm", "provided", "node --require ./helper.js -- ./worker", "worker")]
	[InlineData("api.tar.gz", "provided", "dotnet exec missing.dll", "missing.dll")]
	public async Task EntryFilesMustExistBeforePublishingOrOpeningTheEngineAsync(string package, string runtime, string command, string name)
	{
		var framework = runtime == "aspnet" ? "Microsoft.AspNetCore.App" : "Microsoft.NETCore.App";
		PackageFixtures.Write(Path.Combine(_root, package), "api", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["api.service"] = $"[Service]\nWorkingDirectory=/opt/zongsoft/api/bin\nExecStart={command}\n",
			["bin/helper.js"] = "preload",
			["bin/missing.runtimeconfig.json"] = $$$$"""{"runtimeOptions":{"framework":{"name":"{{{{framework}}}}","version":"10.0.0"}}}""",
			["bin/" + name.ToUpperInvariant()] = "different case",
			[name] = "different directory",
		}, installPath: "/opt/zongsoft/api");
		var input = this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\n[api]\npackage={package}\nruntime={runtime}\n");
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var error = Assert.Throws<ContainerizationException>(() => builder.Plan(manifest));
		Assert.Equal(2, error.Code);
		Assert.Contains("/opt/zongsoft/api/bin/" + name, error.Message);
		Assert.False(File.Exists(manifest.ManifestPath));

		var make = ManifestFactory.Create(CreateContext(input), make: true);
		error = await Assert.ThrowsAsync<ContainerizationException>(() => builder.BuildAsync(make, TestContext.Current.CancellationToken));
		Assert.Equal(2, error.Code);
		Assert.Contains("/opt/zongsoft/api/bin/" + name, error.Message);
	}

	[Theory]
	[InlineData("java", "java -jar current/app.jar", "app.jar")]
	[InlineData("python", "python3 -u current/main.py", "main.py")]
	[InlineData("node", "node current/main.js", "main.js")]
	[InlineData("dotnet", "dotnet exec current/app.dll", "app.dll")]
	public void EntryFilesFollowPackageLinksAndKeepTheOriginalArguments(string runtime, string command, string file)
	{
		var input = this.WriteLinkedEntry(runtime, command, file, "payload", TarEntryType.RegularFile);
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		var draft = builder.Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		var app = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(draft), make: true)));
		Assert.Equal("current/" + file, app.Entry.File);
		Assert.Equal(command.Split(' '), app.Plan.Entrypoint);
	}

	[Theory]
	[InlineData("missing", TarEntryType.RegularFile)]
	[InlineData("payload", TarEntryType.Directory)]
	[InlineData("payload", TarEntryType.Fifo)]
	[InlineData("app.jar", TarEntryType.RegularFile)]
	[InlineData("/opt/api2/payload", TarEntryType.RegularFile)]
	public void EntryFilesRejectBrokenCyclicEscapingAndNonRegularTargets(string target, TarEntryType type)
	{
		var input = this.WriteLinkedEntry("java", "java -jar current/app.jar", "app.jar", target, type);
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var error = Assert.Throws<ContainerizationException>(() => new ContainerBundleBuilder(new RejectRunner()).Plan(manifest));
		Assert.Equal(2, error.Code);
		Assert.Contains("current/app.jar", error.Message);
		Assert.False(File.Exists(manifest.ManifestPath));
	}

	[Fact]
	public async Task EntryFilesAreRecheckedWhenReplayingADraftAsync()
	{
		var input = this.WriteRuntimePackage("api.deb", "java -jar api.jar", "runtime=java");
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		var draft = builder.Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		var original = File.ReadAllText(draft);

		PackageFixtures.Write(Path.Combine(_root, "api.deb"), "api", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["api.service"] = "[Service]\nWorkingDirectory=/opt/api\nExecStart=java -jar api.jar\n",
		});
		var manifest = ManifestFactory.Create(CreateContext(draft), make: true);
		var error = await Assert.ThrowsAsync<ContainerizationException>(() => builder.BuildAsync(manifest, TestContext.Current.CancellationToken));
		Assert.Equal(2, error.Code);
		Assert.Contains("/opt/api/api.jar", error.Message);
		Assert.Equal(original, File.ReadAllText(draft));
	}

	[Theory]
	[InlineData("python -m app.tasks", "runtime=python")]
	[InlineData("/usr/bin/worker --serve", "")]
	[InlineData("worker --serve", "runtime=provided")]
	[InlineData("java -jar /srv/shared/app.jar", "runtime=provided")]
	public void EntryFilesLeaveEnvironmentLookupsToTheImage(string command, string settings)
	{
		var input = this.WriteRuntimePackage("api.deb", command, settings, framework: null);
		var app = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input), planning: true)));
		Assert.Equal(command.Split(' '), app.Plan.Entrypoint);
	}

	private string WriteLinkedEntry(string runtime, string command, string file, string target, TarEntryType type)
	{
		using(var output = File.Create(Path.Combine(_root, "api.tar.gz")))
		using(var gzip = new GZipStream(output, CompressionLevel.Fastest))
		using(var writer = new TarWriter(gzip))
		{
			writer.WriteEntry(new PaxGlobalExtendedAttributesTarEntry(new Dictionary<string, string>
			{
				["PackageName"] = "api",
				["Version"] = "1.0",
				["Architecture"] = "x64",
				["InstallPath"] = "/opt/api",
			}));
			var unit = $"[Service]\nWorkingDirectory=/opt/api\nExecStart={command}\n";
			WriteFile(".bindings", """{"version":1,"bindings":[],"sites":[]}""");
			WriteFile("api.service", unit);
			WriteFile(".application", PackageFixtures.Application("/opt/api", "api.service", unit));
			WriteFile("bin/app.runtimeconfig.dev.json", "unrelated");
			WriteFile("bin/payload.runtimeconfig.json", """{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}""");
			WriteFile(".root/opt/api2/payload", "outside");
			WriteFile("bin/launcher", "#!/bin/sh\n");
			writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, ".root/srv/current") { LinkName = "/opt/api/bin" });
			writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "current") { LinkName = "bin" });
			writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "bin/" + file) { LinkName = target });

			if(type == TarEntryType.RegularFile)
				WriteFile("bin/payload", "entry");
			else
				writer.WriteEntry(new PaxTarEntry(type, "bin/payload"));

			void WriteFile(string name, string value)
			{
				using var stream = new MemoryStream(Encoding.UTF8.GetBytes(value));
				writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = stream });
			}
		}

		this.Write("api.sh", "fixture");
		return this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\n[api]\npackage=api.tar.gz\nruntime={runtime}\n");
	}
}
