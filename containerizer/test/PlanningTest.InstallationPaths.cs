using System.IO;
using System.Collections.Generic;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class PlanningTest
{
	[Theory]
	[InlineData("api.tar.gz", "bin//server")]
	[InlineData("api.deb", "bin//server")]
	[InlineData("api.rpm", "bin//server")]
	[InlineData("api.tar.gz", "bin/./server")]
	[InlineData("api.deb", "bin/./server")]
	[InlineData("api.rpm", "bin/./server")]
	public void InstallationPathsKeepElfArchitectureAndLibraryChecks(string package, string path)
	{
		var input = this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\n[api]\npackage={package}\n");
		var files = new Dictionary<string, string>
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["api.service"] = "[Service]\nWorkingDirectory=/opt/api\nExecStart=/opt/api/bin/server\n",
		};
		var target = Path.Combine(_root, package);
		PackageFixtures.Write(target, "api", files, binaries: new() { [path] = ElfFixtures.Create(arm: true) });
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));
		Assert.Equal(2, error.Code);
		Assert.Contains("ELF arm64 / x64", error.Message);

		PackageFixtures.Write(target, "api", files, binaries: new() { [path] = ElfFixtures.Create("libc.so.6", loader: LOADER) });
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		var draft = builder.Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		var app = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(draft), make: true)));
		Assert.Contains("glibc", app.Libraries.Identity);
	}

	[Theory]
	[InlineData("api.tar.gz")]
	[InlineData("api.deb")]
	[InlineData("api.rpm")]
	public void InstallationPathsUnifyMetadataWorkingDirectoryAndMounts(string package)
	{
		this.Write("settings.json", "local");
		PackageFixtures.Write(Path.Combine(_root, package), "api", new()
		{
			[".//./.bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			[".application"] = """{"version":1,"service":"units/api.service","directory":"bin","command":["dotnet","./lib//./api.dll","--path=./a//b"]}""",
			["units//./api.service"] = "[Service]\nWorkingDirectory=/opt//zongsoft/./server/bin\nExecStart=dotnet ./lib//./api.dll --path=./a//b\n",
			["bin/./lib/api.dll"] = "assembly",
			["bin//lib/./api.runtimeconfig.json"] = """{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.3"}}}""",
			["config//settings.json"] = "old",
		}, installPath: "/opt/zongsoft//./server/");

		var input = this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\n[api]\npackage={package}\nruntime=dotnet\nwritable=cache\nfile!config/settings.json=settings.json\n");
		var app = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input), planning: true)));
		Assert.NotNull(app.Runtime);
		Assert.Equal("/opt/zongsoft/server/bin", app.Plan.WorkingDirectory);
		Assert.Equal("--path=./a//b", app.Plan.Entrypoint[^1]);
		Assert.Contains("/opt/zongsoft/server/cache", app.WritableDirectories);
		Assert.Contains("/opt/zongsoft/server/bin/logs", app.WritableDirectories);
		Assert.Equal("/opt/zongsoft/server/config/settings.json", Assert.Single(app.Configuration).Key);
	}

	[Theory]
	[InlineData("api.tar.gz", "bin//server", "bin/server")]
	[InlineData("api.deb", "bin/server", "bin/./server")]
	[InlineData("api.rpm", "bin//server", ".root/opt/api/bin/server")]
	[InlineData("api.tar.gz", "bin/server", ".//.root/opt/api//bin/server")]
	[InlineData("api.tar.gz", ".//.bindings", "other")]
	[InlineData("api.deb", "bin/../server", "other")]
	[InlineData("api.rpm", "bin//server", "bin/server/settings")]
	[InlineData("api.tar.gz", "bin/server/settings", "bin//server")]
	public void InstallationPathsRejectAmbiguousOrUnsafeArchiveEntries(string package, string first, string second)
	{
		var path = PackageFixtures.Write(Path.Combine(_root, package), "api", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			[first] = "first",
			[second] = "second",
		});
		Assert.Equal(2, Assert.Throws<ContainerizationException>(() => PackageReader.Read(path)).Code);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void InstallationPathsUseEquivalentMetadataPathForLegacyElfWithoutBinding(bool assembly)
	{
		var files = new Dictionary<string, byte[]> { ["bin/server"] = ElfFixtures.Create() };
		if(assembly)
			files["bin/server.dll"] = "assembly"u8.ToArray();

		PackageFixtures.Write(Path.Combine(_root, "api.tar.gz"), "api", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["api.service"] = "[Service]\nWorkingDirectory=/opt/api\nExecStart=/opt/api/bin//server\n",
			["bin/./server.runtimeconfig.json"] = "{}",
		}, binaries: files);
		var input = this.Write("input.container", "name=demo\nversion=1.0\nsource=.\n[api]\npackage=api.tar.gz\n");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));
		Assert.Contains(assembly ? "runtime" : "/opt/api/bin/server.dll", error.Message);
	}

	[Theory]
	[InlineData("writable=bin/server/child")]
	[InlineData("file!bin/server/child=settings.json")]
	[InlineData("file!assets/config=settings.json")]
	public void InstallationPathsPreserveWritableAndFileConflicts(string declaration)
	{
		this.Write("settings.json", "external");
		PackageFixtures.Write(Path.Combine(_root, "api.tar.gz"), "api", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["api.service"] = "[Service]\nWorkingDirectory=/opt/api\nExecStart=/opt/api/worker\n",
			["bin//server"] = "program",
			["assets//config/settings.json"] = "original",
		});
		var input = this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\n[api]\npackage=api.tar.gz\n{declaration}\n");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		Assert.Equal(2, Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest)).Code);
	}
}
