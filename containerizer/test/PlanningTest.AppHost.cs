using System;
using System.IO;
using System.Threading.Tasks;
using System.Collections.Generic;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class PlanningTest
{
	[Theory]
	[InlineData("api.tar.gz", "dotnet", false, "node")]
	[InlineData("api.deb", "provided", false, "node")]
	[InlineData("api.rpm", "provided", true, "node")]
	[InlineData("api.deb", "dotnet", false, "dotnet")]
	[InlineData("api.tar.gz", "provided", true, "dotnet")]
	public void AppHostResolvesTheEmbeddedAssemblyRelativeToTheRenamedHost(string package, string runtime, bool bundled, string name)
	{
		var program = ElfFixtures.CreateAppHost("lib/Worker.dll", bundled);

		var entries = new Dictionary<string, string>
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["api.service"] = $"[Service]\nWorkingDirectory=/opt/api\nExecStart=/opt/api/bin/{name}\n",
			[$"bin/{name}.dll"] = "unrelated",
			[$"bin/{name}.runtimeconfig.json"] = "unrelated",
			[$"bin/{name}.runtimeconfig.dev.json"] = "unrelated",
			["bin/lib/Worker.runtimeconfig.json"] = """{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}""",
		};
		var input = this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\n[api]\npackage={package}\nruntime={runtime}\n");

		if(!bundled)
		{
			var error = Assert.Throws<ContainerizationException>(() => Prepare());
			Assert.Contains("/opt/api/bin/lib/Worker.dll", error.Message);
			entries["bin/lib/Worker.dll"] = "assembly";
		}

		var application = Prepare();
		Assert.Equal($"/opt/api/bin/{name}", application.Entry.Program);
		Assert.Equal(bundled ? null : "/opt/api/bin/lib/Worker.dll", application.Entry.File);

		if(!bundled)
		{
			entries["bin/lib/Worker.runtimeconfig.dev.json"] = "{}";
			if(runtime == "provided")
				Assert.Null(Prepare().Runtime);
			else
				Assert.Contains("/opt/api/bin/lib/Worker.runtimeconfig.dev.json", Assert.Throws<ContainerizationException>(() => Prepare()).Message);
		}

		ServiceBuildContext Prepare()
		{
			PackageFixtures.Write(Path.Combine(_root, package), "api", entries, binaries: new() { [$"bin/{name}"] = program });
			return Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input), planning: true)));
		}
	}

	[Theory]
	[InlineData("api.tar.gz", "dotnet", "/opt/api/bin/server")]
	[InlineData("api.deb", "aspnet", "server")]
	[InlineData("api.rpm", "provided", "server")]
	[InlineData("api.tar.gz", "", "server")]
	public async Task AppHostRejectsMissingAssemblyBeforePlanOrMakeAsync(string package, string runtime, string program)
	{
		var input = this.WriteAppHost(package, program, runtime.Length == 0 ? "" : $"runtime={runtime}", missing: true);
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var error = Assert.Throws<ContainerizationException>(() => builder.Plan(manifest));
		Assert.Equal(2, error.Code);
		Assert.Contains("/opt/api/bin/server.dll", error.Message);
		Assert.False(File.Exists(manifest.ManifestPath));

		var make = ManifestFactory.Create(CreateContext(input), make: true);
		error = await Assert.ThrowsAsync<ContainerizationException>(() => builder.BuildAsync(make, TestContext.Current.CancellationToken));
		Assert.Equal(2, error.Code);
		Assert.Contains("/opt/api/bin/server.dll", error.Message);
	}

	[Theory]
	[InlineData("api.tar.gz", "", "bin")]
	[InlineData("api.deb", "environment!PATH=/opt/api/other:/opt/api/bin", "other")]
	[InlineData("api.rpm", "environment!PATH=./other:bin", "other")]
	public void AppHostUsesTheFirstProgramOnTheEffectivePathDuringReplay(string package, string environment, string expected)
	{
		var input = this.WriteAppHost(package, "server", $"runtime=dotnet\n{environment}");
		var draft = new ContainerBundleBuilder(new RejectRunner()).Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		var app = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(draft), make: true)));
		Assert.Equal(["server", "--info"], app.Plan.Entrypoint);
		Assert.Equal($"/opt/api/{expected}/server", app.Entry.Program);
		Assert.Equal($"/opt/api/{expected}/server.dll", app.Entry.File);
	}

	[Theory]
	[InlineData("runtime=dotnet\nfile!bin/server.dll=local.txt", "server.dll")]
	[InlineData("runtime=provided\nfile!bin/server.runtimeconfig.json=local.txt", "server.runtimeconfig.json")]
	[InlineData("runtime=provided\nenvironment!PATH=other:bin\nfile!other/server.dll=local.txt", "server.dll")]
	[InlineData("", "runtime")]
	public void AppHostProtectsTheResolvedEntryAndRequiresRuntimeSelection(string settings, string detail)
	{
		var input = this.WriteAppHost("api.deb", "server", settings);
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));
		Assert.Equal(2, error.Code);
		Assert.Contains(detail, error.Message);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void AppHostResolvesPathVariablesWithoutExpandingTheDraft(bool available)
	{
		const string PATH = "app_path=/opt/api/other:/usr/bin\n";
		var input = this.WriteAppHost("api.tar.gz", "server", "runtime=dotnet\nenvironment!PATH=${app_path}");
		if(available)
			this.Write(".env", PATH);

		var planning = ManifestFactory.Create(CreateContext(input), planning: true);
		var app = Assert.Single(ServicePlanner.Prepare(planning));
		Assert.Equal(available ? "/opt/api/other/server" : null, app.Entry.Program);
		Assert.Equal(!available, app.IsProgramDeferred);
		Assert.Equal(!available, app.MissingSettings.Contains("environment!PATH"));
		var draft = new ContainerBundleBuilder(new RejectRunner()).Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		Assert.Contains("${app_path}", File.ReadAllText(draft));
		Assert.DoesNotContain("/opt/api/other", File.ReadAllText(draft));

		if(!available)
		{
			Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(draft), make: true)));
			this.Write(".env", PATH);
		}

		var replay = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(draft), make: true)));
		Assert.Equal("/opt/api/other/server.dll", replay.Entry.File);
	}

	[Theory]
	[InlineData("node", "node app.js", "app.js", "/opt/nodejs/bin")]
	[InlineData("java", "java -jar app.jar", "app.jar", "/opt/java/bin")]
	[InlineData("python", "python app.py", "app.py", "/opt/python/bin")]
	public void AppHostDoesNotHideBuiltinInterpreterChecksWhilePathIsDeferred(string runtime, string command, string file, string directory)
	{
		var binary = ElfFixtures.CreateAppHost("worker.dll");
		PackageFixtures.Write(Path.Combine(_root, "api.deb"), "api", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["api.service"] = $"[Service]\nWorkingDirectory=/opt/api\nExecStart={command}\n",
			[file] = "entry",
			["tools/worker.dll"] = "unrelated",
		}, binaries: new() { ["tools/" + runtime] = binary });
		var input = this.Write("input.container", "name=demo\nversion=1.0\nsource=.\n[api]\npackage=api.deb\nruntime=" + runtime + "\nenvironment!PATH=${choice}\n");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var app = Assert.Single(ServicePlanner.Prepare(manifest));
		Assert.True(app.IsProgramDeferred);
		Assert.Equal(file, app.Entry.File);
		Assert.NotNull(app.Runtime);

		this.Write("local.txt", "config");
		manifest.Components[0]["file!" + file] = "./local.txt";
		Assert.Contains(file, Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest)).Message);

		var draft = new ContainerBundleBuilder(new RejectRunner()).Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		this.Write(".env", $"choice={directory}:/usr/bin\n");
		Assert.False(Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(draft), make: true))).IsProgramDeferred);
		this.Write(".env", "choice=/opt/api/tools:/usr/bin\n");
		Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(draft), make: true)));
	}

	[Theory]
	[InlineData("node")]
	[InlineData("dotnet")]
	public void AppHostDefersInterpreterNamesUntilTheProgramIsKnown(string name)
	{
		var binary = ElfFixtures.CreateAppHost("worker.dll");
		PackageFixtures.Write(Path.Combine(_root, "api.deb"), "api", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["api.service"] = $"[Service]\nWorkingDirectory=/opt/api\nExecStart={name}\n",
			["bin/worker.dll"] = "entry",
			["bin/worker.runtimeconfig.json"] = """{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}""",
		}, binaries: new() { [$"bin/{name}"] = binary });
		this.Write("local.txt", "configuration");
		var input = this.Write("input.container", "name=demo\nversion=1.0\nsource=.\n[api]\npackage=api.deb\nruntime=dotnet\nenvironment!PATH=${app_path}\nfile!config=local.txt\n");
		var draft = new ContainerBundleBuilder(new RejectRunner()).Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		this.Write(".env", "app_path=/opt/api/bin:/usr/bin\n");
		var app = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(draft), make: true)));
		Assert.Equal("/opt/api/bin/worker.dll", app.Entry.File);
	}

	[Fact]
	public void AppHostChecksMountsAgainstTheExpandedPath()
	{
		var input = this.WriteAppHost("api.deb", "server", "runtime=dotnet\nenvironment!PATH=${app_path}\nfile!other/server.dll=local.txt");
		this.Write(".env", "app_path=/opt/api/other:/usr/bin\n");
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input), planning: true)));
		Assert.Contains("/opt/api/other/server.dll", error.Message);
	}

	[Theory]
	[InlineData("api.tar.gz", "")]
	[InlineData("api.deb", "runtime=provided")]
	[InlineData("api.rpm", "runtime=provided")]
	public void ScriptWithMatchingFrameworkConfigurationRemainsAScript(string package, string settings)
	{
		PackageFixtures.Write(Path.Combine(_root, package), "api", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["api.service"] = "[Service]\nWorkingDirectory=/opt/api\nExecStart=/opt/api/worker\n",
			["worker"] = "#!/bin/sh\nexit 0\n",
			["worker.runtimeconfig.json"] = "{}",
		});
		var input = this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\n[api]\npackage={package}\n{settings}\n");
		var source = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input), planning: true)));
		Assert.False(source.Entry.IsAppHost);
		Assert.Null(source.Entry.File);
		Assert.Equal("/bin/sh", source.Libraries.Interpreter);
	}

	private string WriteAppHost(string package, string program, string settings, bool missing = false)
	{
		var files = new Dictionary<string, string>
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["api.service"] = $"[Service]\nWorkingDirectory=/opt/api\nEnvironment=PATH=/opt/api/bin:/usr/bin\nExecStart={program} --info\n",
			["server.dll"] = "different directory",
			["server.runtimeconfig.json"] = "unrelated",
			["bin/Server.dll"] = "different case",
			["bin/server.runtimeconfig.json"] = """{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.1"}}}""",
			["other/server.dll"] = "other assembly",
			["other/server.runtimeconfig.json"] = """{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.2"}}}""",
		};

		if(!missing)
			files.Add("bin/server.dll", "assembly");

		this.Write("local.txt", "external");
		var host = ElfFixtures.CreateAppHost("server.dll");
		PackageFixtures.Write(Path.Combine(_root, package), "api", files, binaries: new() { ["bin/server"] = host, ["other/server"] = host });
		return this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\n[api]\npackage={package}\n{settings}\n");
	}
}
