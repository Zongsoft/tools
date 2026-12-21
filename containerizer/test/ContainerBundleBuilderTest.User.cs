using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class ContainerBundleBuilderTest
{
	[Theory]
	[InlineData("podman", null, "12001:12001", "/home/app", "create")]
	[InlineData("docker", "2510:2520", "2510:2520", "/home/app", "create")]
	[InlineData("podman", "root", "0:0", "/root", "existing")]
	[InlineData("docker", "redis", "999:999", "/home/redis", "existing")]
	[InlineData("podman", "redis:storage", "999:200", "/home/redis", "existing")]
	public async Task PackageUserIsConsistentAcrossImageComposeAndCompletedManifestAsync(string engine, string user, string expected, string home, string mode)
	{
		var manifest = this.CreateApplication(engine);
		var app = manifest.Components[0];
		app["writable"] = "cache;uploads";

		if(user != null)
			app["user"] = user;

		var runner = new BuildRunner();
		var archive = await this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken);
		var completed = ContainerManifest.Read(manifest.ManifestPath).Components[0];
		var named = user is "redis" or "redis:storage";

		Assert.Equal(named ? user : expected, completed["user"]);
		Assert.Equal(named ? expected : null, completed["user-id"]);
		Assert.Equal("cache;uploads", completed["writable"]);
		Assert.Equal(named ? 1 : 0, runner.Calls.Count(args => args.Contains("installed")));
		Assert.Contains($"\"{mode}\",\"{expected}\",\"/opt/application/logs\",\"/opt/application/cache\",\"/opt/application/uploads\"", runner.Dockerfile);
		Assert.Contains($"ENV HOME=\"{home}\"", runner.Dockerfile);
		Assert.Contains($"USER {expected}\nRUN [\"/bin/sh\",\"-c\"", runner.Dockerfile.ReplaceLineEndings("\n"));
		Assert.Contains("ENTRYPOINT [\"/opt/application/application\"]", runner.Dockerfile);
		Assert.Empty(runner.Images);
		Assert.Empty(runner.Containers);
		this.AssertBundleIdentity(archive, "application", expected);
	}

	[Theory]
	[InlineData("redis:storage", "999:200")]
	[InlineData("redis", "999:999")]
	[InlineData("999", "999:999")]
	[InlineData("root", "0:0")]
	[InlineData("8210:8211", "8210:8211")]
	public async Task ImageOverrideOnlyChangesTheProcessIdentityAsync(string user, string expected)
	{
		var manifest = this.CreateManifest("offline");
		manifest.Components.Clear();
		manifest.Components.Add(new() { Name = "worker", ["image"] = "team/worker:dev", ["user"] = user });
		var runner = new BuildRunner { ImageHealth = ["CMD", "/app/probe"] };
		var archive = await this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken);

		this.AssertBundleIdentity(archive, "worker", expected);
		Assert.DoesNotContain(runner.Calls, args => args[0] is "run" or "build" or "tag" or "export");
		Assert.Equal(user is "redis:storage" or "redis" or "999", runner.Calls.Any(args => args[0] == "create"));
		Assert.Empty(runner.Containers);
	}

	[Theory]
	[InlineData("api.tar.gz", false)]
	[InlineData("api.tar.gz", true)]
	[InlineData("api.deb", false)]
	[InlineData("api.deb", true)]
	[InlineData("api.rpm", false)]
	[InlineData("api.rpm", true)]
	public async Task ServiceIdentitySurvivesCompletionWithOrWithoutUtf8BomAsync(string package, bool bom)
	{
		this.CreateManifest("offline");
		var unit = "[Service]\r\nWorkingDirectory=/opt/api\r\nExecStart=/opt/api/server --run\r\n" +
			"User = 2200\r\nGroup = 2300\r\nDynamicUser=no\r\nEnvironment=MODE=worker\r\nKillSignal=SIGINT\r\n[Install]\r\nUser=root\r\n";
		PackageFixtures.Write(Path.Combine(_root, package), "api", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["api.service"] = bom ? "\uFEFF" + unit : unit,
			["server"] = "#!/bin/sh\nexit 0\n",
		});

		var input = Path.Combine(_root, "input.container");
		File.WriteAllText(input, $"name=example\nversion=1.0\nsource=.\noutput=delivery\n[api]\npackage={package}\n");
		var runner = new BuildRunner();
		var builder = this.CreateBuilder(runner);
		var draft = builder.Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		var manifest = ManifestFactory.Create(CreateContext(draft), make: true);
		var archive = await builder.BuildAsync(manifest, TestContext.Current.CancellationToken);
		Assert.Equal("2200:2300", Assert.Single(ContainerManifest.Read(manifest.ManifestPath).Components)["user"]);
		Assert.Contains("USER 2200:2300", runner.Dockerfile);
		this.AssertBundleIdentity(archive, "api", "2200:2300");

		var replay = ManifestFactory.Create(CreateContext(manifest.ManifestPath, "--output:replay"), make: true);
		var source = Assert.Single(ServicePlanner.Prepare(replay));
		Assert.Equal("2200:2300", source.Plan.User);
		Assert.Equal("/opt/api", source.Plan.WorkingDirectory);
		Assert.Equal(["/opt/api/server", "--run"], source.Plan.Entrypoint);
		Assert.Equal("worker", source.Environment["MODE"]);
		Assert.Equal("SIGINT", source.Plan.StopSignal);
	}

	[Fact]
	public async Task WildcardGrantsOnlyTheInstallationTreeAndReplaysTheSelectedAccountAsync()
	{
		var manifest = this.CreateApplication("podman");
		manifest.Components[0]["writable"] = "*";
		manifest.Components[0]["user"] = "redis";
		await this.CreateBuilder(new BuildRunner()).BuildAsync(manifest, TestContext.Current.CancellationToken);
		var replay = ManifestFactory.Create(CreateContext(manifest.ManifestPath, "--output:replay"));
		var runner = new BuildRunner();
		var archive = await this.CreateBuilder(runner).BuildAsync(replay, TestContext.Current.CancellationToken);

		this.AssertBundleIdentity(archive, "application", "999:999");
		Assert.Contains("\"existing\",\"999:999\",\"/opt/application/logs\",\"/opt/application\"]", runner.Dockerfile);
		Assert.Equal("*", ContainerManifest.Read(replay.ManifestPath).Components[0]["writable"]);

		var mismatch = ManifestFactory.Create(CreateContext(manifest.ManifestPath, "--output:mismatch"));
		mismatch.Components[0]["user-id"] = "999:123";
		var error = await Assert.ThrowsAsync<ContainerizationException>(() => this.CreateBuilder(runner).BuildAsync(mismatch, TestContext.Current.CancellationToken));

		Assert.Equal(2, error.Code);
		Assert.False(File.Exists(mismatch.ManifestPath));
		Assert.Empty(runner.Images);
		Assert.Empty(runner.Containers);
	}

	[Fact]
	public async Task RunIdentityAndWritableDirectoriesAreIsolatedFromTheSharedRuntimeAsync()
	{
		var runner = new BuildRunner();
		var first = this.CreateApplication("podman");
		first["output"] = Path.Combine(_root, "first");
		first.Components[0]["writable"] = "*";
		await this.CreateBuilder(runner).BuildAsync(first, TestContext.Current.CancellationToken);

		Assert.Contains("USER 12001:12001", runner.Dockerfile);
		Assert.Contains("\"/opt/application/logs\",\"/opt/application\"]", runner.Dockerfile);

		var second = this.CreateApplication("podman");
		second["output"] = Path.Combine(_root, "second");
		second.Components[0]["user"] = "4100:4200";
		await this.CreateBuilder(runner).BuildAsync(second, TestContext.Current.CancellationToken);

		Assert.Single(runner.Calls, args => args[0] == "build" && !args.Contains("final"));
		Assert.Contains("USER 4100:4200", runner.Dockerfile);
		Assert.DoesNotContain("12001:12001", runner.Dockerfile);
		Assert.Contains("\"check\",\"/opt/application/logs\"]", runner.Dockerfile);
		Assert.DoesNotContain("\"/opt/application/logs\",\"/opt/application\"]", runner.Dockerfile);
	}

	[Theory]
	[InlineData("missing")]
	[InlineData("redis:unknown")]
	[InlineData("12001:12001")]
	public async Task AFailedUserCheckPreventsPublicationAndCleansTemporaryResourcesAsync(string user)
	{
		var manifest = this.CreateApplication("podman");
		manifest.Components[0]["user"] = user;
		var runner = new BuildRunner { ImageUser = "root" };
		var error = await Assert.ThrowsAsync<ContainerizationException>(() => this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken));

		Assert.Equal(user == "12001:12001" ? 4 : 2, error.Code);
		Assert.False(File.Exists(manifest.ManifestPath));
		Assert.Empty(runner.Images);
		Assert.Empty(runner.Containers);
	}

	private void AssertBundleIdentity(string archive, string name, string expected)
	{
		var directory = Path.Combine(_root, "unpacked");
		Files.Extract(archive, directory);
		using var bundle = ContainerBundle.Open(directory);
		var service = Assert.Single(bundle.Plan.Services, service => service.Id == name);
		using var compose = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "compose.yaml")));

		Assert.Equal(expected, service.User);
		Assert.Equal(expected, compose.RootElement.GetProperty("services").GetProperty(name).GetProperty("user").GetString());
	}
}
