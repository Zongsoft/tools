using System;
using System.IO;
using System.Text.Json;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

public sealed class ApplicationPlannerTest
{
	[Fact]
	public void ExplicitAspNetCoreRuntimeMustMatchTheSelectedFrameworkAndVersion()
	{
		var package = new PackageReader.Descriptor { Name = "api", InstallPath = "/opt/api", Bindings = new() };
		PackageFixtures.SetService(package, "api.service", "[Service]\nWorkingDirectory=/opt/api\nExecStart=dotnet /opt/api/api.dll\n");
		package.Entries["/opt/api/api.dll"] = PackageReader.EntryKind.File;
		package.Metadata["/opt/api/api.runtimeconfig.json"] = """
			{"runtimeOptions":{"frameworks":[
				{"name":"Microsoft.NETCore.App","version":"10.0.0"},
				{"name":"Microsoft.AspNetCore.App","version":"10.0.1"}
			]}}
			""";
		var component = new ContainerManifest.Component(new PackageReader.Candidate("api.tar.gz", package));
		var source = ApplicationPlanner.Create(component, new());

		component["runtime"] = "aspnet@10.0.1";
		var runtime = RuntimeResolver.Resolve(source, new(), null);

		Assert.Equal("aspnetcore", runtime.Definition.Name);
		Assert.Equal(new Version(10, 0, 1), runtime.Minimum);

		foreach(var invalid in new[] { "aspnet@10.0.0", "net@10.0.1", "aspnetcore@-10.0.1" })
		{
			component["runtime"] = invalid;
			Assert.Equal(2, Assert.Throws<ContainerizationException>(() => RuntimeResolver.Resolve(source, new(), null)).Code);
		}
	}

	[Theory]
	[InlineData("")]
	[InlineData("Microsoft.NETCore.App 10.0.8 [/shared]")]
	[InlineData("Microsoft.NETCore.App 10.1.9 [/shared]")]
	[InlineData("Microsoft.NETCore.App 11.0.9 [/shared]")]
	[InlineData("Microsoft.NETCore.App 10.0.10-preview [/shared]")]
	[InlineData("Microsoft.NETCore.App 10.0.9.1 [/shared]")]
	public void SharedFrameworkChecksIncludeBothMetadataForms(string installed)
	{
		var source = CreateSharedFrameworkApplication();
		var runtime = RuntimeResolver.Resolve(source, new(), null);
		var output = $"Microsoft.AspNetCore.App 10.0.3 [/shared]\n{installed}\n";
		var metadata = new RuntimePlan.FrameworkMetadata("/shared/10.0.3/Microsoft.AspNetCore.App.runtimeconfig.json",
			"""{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.3"}}}""");
		var error = Assert.Throws<ContainerizationException>(() => runtime.Verify(output, metadata));

		Assert.Equal(2, error.Code);
		Assert.Contains("Microsoft.NETCore.App", error.Message);
		Assert.Equal("aspnetcore@10.0.3;dotnet@10.0.12", runtime.Verify(output +
			"Microsoft.NETCore.App 10.0.12 [/shared]\nMicrosoft.NETCore.App 10.0.9 [/shared]\n", metadata));
	}

	[Theory]
	[InlineData("aspnetcore@10.0.3")]
	[InlineData("aspnetcore@10.0.3;dotnet@10.0.8")]
	[InlineData("aspnetcore@10.0.3;dotnet@10.1.9")]
	[InlineData("aspnetcore@10.0.3;dotnet@10.0.9-preview")]
	[InlineData("aspnetcore@10.0.3;aspnetcore@10.0.9")]
	[InlineData("aspnetcore@10.0.3;dotnet@10.0.9;dotnet@10.0.9")]
	[InlineData("dotnet@10.0.9;aspnetcore@10.0.3")]
	public void SharedFrameworkLocksMustMatchTheEntireDeclaration(string identity)
	{
		var source = CreateSharedFrameworkApplication();
		source.Component["runtime-id"] = identity;
		var manifest = new ContainerManifest { ["stage"] = "complete" };
		var error = Assert.Throws<ContainerizationException>(() => RuntimeResolver.Resolve(source, manifest, null));

		Assert.Equal(2, error.Code);
		Assert.Contains(identity, error.Message);
	}

	[Theory]
	[InlineData("Microsoft.AspNetCore.App", "10.0.0")]
	[InlineData("Unknown.App", "10.0.0")]
	[InlineData("Microsoft.NETCore.App", "10.0")]
	public void InvalidSharedFrameworkDeclarationsFailDuringPlanning(string name, string version)
	{
		var source = CreateSharedFrameworkApplication(name, version);
		Assert.Equal(2, Assert.Throws<ContainerizationException>(() => RuntimeResolver.Resolve(source, new(), null)).Code);
	}

	private static ServiceBuildContext CreateSharedFrameworkApplication(string name = "Microsoft.NETCore.App", string version = "10.0.9")
	{
		var package = new PackageReader.Descriptor { Name = "api", InstallPath = "/opt/api", Bindings = new() };
		PackageFixtures.SetService(package, "api.service", "[Service]\nWorkingDirectory=/opt/api\nExecStart=dotnet api.dll\n");
		package.Entries["/opt/api/api.dll"] = PackageReader.EntryKind.File;
		package.Metadata["/opt/api/api.runtimeconfig.json"] = $$"""
			{
				"runtimeOptions": {
					"framework": {"name":"{{name}}","version":"{{version}}"},
					"frameworks": [{"name":"Microsoft.AspNetCore.App","version":"10.0.1"}]
				}
			}
			""";
		var component = new ContainerManifest.Component(new PackageReader.Candidate("api.tar.gz", package)) { ["runtime"] = "aspnet" };
		return ApplicationPlanner.Create(component, new());
	}

	[Fact]
	public void InferredApplicationEntryUsesProcessHealthInCompose()
	{
		var package = new PackageReader.Descriptor { Name = "example", InstallPath = "/opt/example", Bindings = new() };
		PackageFixtures.SetService(package, "example.service", "[Service]\nType=simple\nWorkingDirectory=/opt/example\nExecStart=dotnet /opt/example/example.dll\n");
		package.Entries["/opt/example/example.dll"] = PackageReader.EntryKind.File;
		var source = ApplicationPlanner.Create(new(new PackageReader.Candidate("example.tar.gz", package)), new());
		Assert.Equal(["dotnet", "/opt/example/example.dll"], source.Plan.Entrypoint);

		var directory = Path.Combine(Path.GetTempPath(), "containerizer-health-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(directory);

		try
		{
			ComposeWriter.Write(new() { Project = "example", Name = "example" }, [source], directory);
			using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "compose.yaml")));
			var health = document.RootElement.GetProperty("services").GetProperty("example").GetProperty("healthcheck");

			Assert.Equal("CMD-SHELL", health.GetProperty("test")[0].GetString());
			Assert.Equal("kill -0 1", health.GetProperty("test")[1].GetString());
		}
		finally { Directory.Delete(directory, true); }
	}

	[Theory]
	[InlineData("/opt/example", "/opt/example", "cache", "/opt/example/cache")]
	[InlineData("/opt/example", "/opt/example", "cache/subdir", "/opt/example/cache")]
	[InlineData("/opt/example", "/opt/example", "*", "/opt/example/.hidden/link")]
	[InlineData("/opt/example", "/opt/example", "data", "/opt/example/logs/link")]
	[InlineData("/opt/example", "/opt/example2", "*", null)]
	[InlineData("/", "/opt/example", "*", null)]
	[InlineData("/opt", "/opt/example", "*", null)]
	public void WritableDirectoriesCannotCrossPackageBoundaries(string root, string work, string writable, string link)
	{
		var package = new PackageReader.Descriptor { Name = "example", InstallPath = root, Bindings = new() };
		PackageFixtures.SetService(package, "example.service", $"[Service]\nWorkingDirectory={work}\nExecStart=/opt/example/example\n");

		if(link != null)
			package.Entries[link] = PackageReader.EntryKind.Link;

		var component = new ContainerManifest.Component(new PackageReader.Candidate("example.tar.gz", package)) { ["writable"] = writable };

		Assert.Equal(2, Assert.Throws<ContainerizationException>(() => ApplicationPlanner.Create(component, new())).Code);
	}

	[Theory]
	[InlineData("publish")]
	[InlineData("/opt/zongsoft/example/bin/refresh")]
	[InlineData("finish")]
	[InlineData("server.shim")]
	[InlineData("worker-v2.1+linux")]
	public void ForegroundCommandRetainsProgramAndArguments(string program)
	{
		var source = ReadServiceCommand($"  {program}   --config=./settings.json  --script=start.sh   --label bash  ");
		Assert.Equal([program, "--config=./settings.json", "--script=start.sh", "--label", "bash"], source.Plan.Entrypoint);
		Assert.Equal("/opt/zongsoft/example/bin", source.Plan.WorkingDirectory);
	}

	[Theory]
	[InlineData("./worker")]
	[InlineData("./finish")]
	[InlineData("bin/worker")]
	[InlineData("../worker")]
	public void RelativeServiceProgramsFailDuringPlanning(string program)
	{
		var error = Assert.Throws<ContainerizationException>(() => ReadServiceCommand($"  {program} --start"));
		Assert.Equal(2, error.Code);
		Assert.Contains("ExecStart", error.Message);
		Assert.Contains(program, error.Message);
	}

	[Theory]
	[InlineData("")]
	[InlineData("   ")]
	[InlineData("/bin/sh -c true")]
	[InlineData("/bin/bash -c true")]
	[InlineData("./dash -c true")]
	[InlineData("/usr/bin/mksh -c true")]
	[InlineData("fish -c true")]
	[InlineData("pwsh -c true")]
	[InlineData("/usr/bin/powershell -Command true")]
	[InlineData("./start.sh")]
	[InlineData("/opt/bin/start.sh")]
	[InlineData("/bin/sh/. -c true")]
	[InlineData("-worker --mode test")]
	[InlineData("@worker")]
	[InlineData("./bin/../worker")]
	[InlineData("/opt/../worker")]
	[InlineData("/")]
	[InlineData("./")]
	[InlineData("java -jar ../lib//api.jar")]
	[InlineData("java -jar ./lib/../api.jar")]
	[InlineData("worker ..")]
	[InlineData("worker\t--mode test")]
	[InlineData("worker\t")]
	[InlineData("worker\nExecStart =/bin/sh -c true")]
	[InlineData("worker 'test value'")]
	[InlineData("worker \"value\"")]
	[InlineData("worker a\\b")]
	[InlineData("worker $HOME")]
	[InlineData("worker %i")]
	[InlineData("worker | tee log")]
	[InlineData("worker &")]
	[InlineData("worker && true")]
	[InlineData("node main.js;echo ok")]
	[InlineData("worker < input")]
	[InlineData("worker > output")]
	[InlineData("worker `date`")]
	public void InvalidForegroundCommandsFailDuringPlanning(string command)
	{
		var error = Assert.Throws<ContainerizationException>(() => ReadServiceCommand(command));
		Assert.Equal(2, error.Code);
	}

	private static ServiceBuildContext ReadServiceCommand(string command)
	{
		var package = new PackageReader.Descriptor { Name = "example", InstallPath = "/opt/zongsoft/example", Bindings = new() };
		PackageFixtures.SetService(package, "example.service", $"[Service]\r\nWorkingDirectory=/opt/zongsoft/example/bin\r\nExecStart={command}\r\n");
		return ApplicationPlanner.Create(new(new PackageReader.Candidate("example.tar.gz", package)), new());
	}

	[Fact]
	public void ProcessHealthDoesNotSupplyAnUnknownStartupCommand()
	{
		var component = new ContainerManifest.Component(new PackageReader.Candidate("example.tar.gz", new() { Name = "example" }));
		Assert.Equal(2, Assert.Throws<ContainerizationException>(() => ApplicationPlanner.Create(component, new())).Code);
	}

	[Fact]
	public void TemplateConfigurationMountsResolveFromTheReleaseWithoutAnEnvironmentFile()
	{
		var directory = Path.Combine(Path.GetTempPath(), "containerizer-compose-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(directory);

		try
		{
			var source = new ServiceBuildContext(new() { Name = "nginx" }) { Plan = new() { Id = "nginx" } };
			source.Plan.Mounts.Add(new() { Source = "config/nginx/$site.conf", Target = "/etc/nginx/conf.d/site.conf", ReadOnly = true });
			ComposeWriter.Write(new() { Project = "example", Name = "example" }, [source], directory);
			using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "compose.yaml")));
			var mount = document.RootElement.GetProperty("services").GetProperty("nginx").GetProperty("volumes")[0];
			Assert.Equal("./config/nginx/$$site.conf", mount.GetProperty("source").GetString());
			Assert.True(mount.GetProperty("read_only").GetBoolean());
			Assert.False(mount.GetProperty("bind").GetProperty("create_host_path").GetBoolean());
		}
		finally { Directory.Delete(directory, true); }
	}
}
