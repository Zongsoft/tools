using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class ContainerBundleBuilderTest
{
	[Theory]
	[InlineData("test", "before:bin", "bin/test")]
	[InlineData("printf", ":bin", "printf")]
	[InlineData("echo", "bin:", "echo")]
	[InlineData("/opt/application/bin/test", "before", "bin/test")]
	public async Task FinalImageChecksTheSelectedProgramWithoutShellBuiltinsAsync(string program, string path, string installed)
	{
		var manifest = this.CreateApplication("podman");
		PackageFixtures.Write(manifest.Components[0]["package"], "application", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["application.service"] = $"[Service]\nWorkingDirectory=/opt/application\nEnvironment=PATH={path}\nExecStart={program}\n",
			[installed] = "#!/bin/sh\nexit 42\n",
		});
		manifest.Normalize();

		var runner = new BuildRunner();
		await this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken);
		var check = ReadImageCheck(runner);

		Assert.DoesNotContain("command -v", check[2]);
		Assert.Contains("test -r \"$program\"", check[2]);
		Assert.Equal(["check", program, "", "/opt/application/" + installed, path, "", "/bin/sh", ""], check[3..11]);

		if(!OperatingSystem.IsLinux())
			return;

		// 在隔离目录中只运行生成的文件检查，入口本身不能被调用。
		var arguments = Array.ConvertAll(check[1..], value => value.Replace("/opt/application", _root, StringComparison.Ordinal));
		var target = Path.Combine(_root, installed);
		Directory.CreateDirectory(Path.GetDirectoryName(target));
		Directory.CreateDirectory(Path.Combine(_root, "logs"));
		File.WriteAllText(target, "#!/bin/sh\nexit 42\n");
		File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserExecute);
		var shell = new ProcessRunner();

		Assert.Equal(0, (await shell.RunAsync(check[0], arguments, _root, TestContext.Current.CancellationToken)).ExitCode);

		File.SetUnixFileMode(target, UnixFileMode.UserExecute);
		if((await shell.RunAsync(check[0], ["-c", "test -r \"$1\"", "test", target], _root, TestContext.Current.CancellationToken)).ExitCode != 0)
			Assert.Equal(1, (await shell.RunAsync(check[0], arguments, _root, TestContext.Current.CancellationToken)).ExitCode);

		File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserExecute);
		if(program == "test")
		{
			var earlier = Path.Combine(_root, "before/test");
			Directory.CreateDirectory(Path.GetDirectoryName(earlier));
			File.Copy(target, earlier);
			File.SetUnixFileMode(earlier, UnixFileMode.UserRead | UnixFileMode.UserExecute);
			Assert.Equal(1, (await shell.RunAsync(check[0], arguments, _root, TestContext.Current.CancellationToken)).ExitCode);
		}
	}

	[Theory]
	[InlineData("aspnet", "dotnet application.dll", "application.runtimeconfig.json")]
	[InlineData("aspnet", "/opt/application/application", "/opt/application/application.runtimeconfig.json")]
	[InlineData("provided", "dotnet application.dll", "")]
	public async Task FinalImageChecksRequiredFrameworkConfigurationAsync(string runtime, string entry, string configuration)
	{
		var manifest = this.CreateRuntimeApplication("podman", runtime, entry);
		var runner = new BuildRunner { Probe = _ => new(0, FrameworkOutput("10.0.8", "10.0.8"), "") };
		await this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken);
		var check = ReadImageCheck(runner);

		Assert.Equal(configuration, check[10]);
		Assert.Contains("test -r \"$file\"", check[2]);

		if(!OperatingSystem.IsLinux())
			return;

		// 只运行生成的权限检查，用现成的可执行文件代替宿主，无需加载应用。
		check[4] = check[6] = "/bin/sh";
		var arguments = Array.ConvertAll(check[1..], value => value.Replace("/opt/application", _root, StringComparison.Ordinal));
		var shell = new ProcessRunner();
		Directory.CreateDirectory(Path.Combine(_root, "logs"));
		File.WriteAllText(Path.Combine(_root, "application.dll"), "assembly");
		var result = await shell.RunAsync(check[0], arguments, _root, TestContext.Current.CancellationToken);

		if(configuration.Length == 0)
			Assert.Equal(0, result.ExitCode);
		else
		{
			Assert.Equal(1, result.ExitCode);
			Assert.Contains("application.runtimeconfig.json", result.Error);
			File.WriteAllText(Path.Combine(_root, "application.runtimeconfig.json"), "{}");
			Assert.Equal(0, (await shell.RunAsync(check[0], arguments, _root, TestContext.Current.CancellationToken)).ExitCode);
		}
	}

	[Fact]
	public async Task CompletedPackageWithoutUserRechecksTheServiceAndProvidedNodeScriptAsync()
	{
		var manifest = this.CreateApplication("podman");
		var component = manifest.Components[0];
		component["runtime"] = "provided";

		PackageFixtures.Write(component["package"], "application", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["application.service"] = "[Service]\nWorkingDirectory=/opt/application\nExecStart=node --require helper.js ./worker\nUser=2200\nGroup=2300\nKillSignal = sigint \n",
			["helper.js"] = "preload",
			["worker"] = "main",
		});
		manifest.Normalize();

		await this.CreateBuilder(new BuildRunner()).BuildAsync(manifest, TestContext.Current.CancellationToken);
		var replay = ManifestFactory.Create(CreateContext(manifest.ManifestPath, "--output:replay"));
		Assert.True(replay.Components[0].Values.Remove("user"));
		var runner = new BuildRunner();
		var archive = await this.CreateBuilder(runner).BuildAsync(replay, TestContext.Current.CancellationToken);

		Assert.Contains("USER 2200:2300", runner.Dockerfile);
		Assert.Contains("\"check\",\"node\",\"./worker\"", runner.Dockerfile);
		Assert.Equal("2200:2300", ContainerManifest.Read(replay.ManifestPath).Components[0]["user"]);

		var directory = Path.Combine(_root, "unpacked");
		Files.Extract(archive, directory);
		using var bundle = ContainerBundle.Open(directory);
		var service = Assert.Single(bundle.Plan.Services, item => item.Kind == "application");
		using var compose = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "compose.yaml")));
		var settings = compose.RootElement.GetProperty("services").GetProperty(service.Id);

		Assert.Equal("2200:2300", service.User);
		Assert.Equal("SIGINT", service.StopSignal);
		Assert.Equal(service.User, settings.GetProperty("user").GetString());
		Assert.Equal(service.StopSignal, settings.GetProperty("stop_signal").GetString());
	}

	private static string[] ReadImageCheck(BuildRunner runner)
	{
		var line = Assert.Single(runner.Dockerfile.Split('\n'), item => item.StartsWith("RUN [\"/bin/sh\",\"-c\"", StringComparison.Ordinal));
		return JsonSerializer.Deserialize<string[]>(line[4..]);
	}
}
