using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class ContainerBundleBuilderTest
{
	[Fact]
	public async Task ApplicationContractIsRecheckedBeforeReplayingRuntimeLocksAsync()
	{
		var manifest = this.CreateApplication("podman");
		var component = manifest.Components[0];
		component["runtime"] = "node";
		WriteApplication("22");
		manifest.Normalize();

		var source = ApplicationPlanner.Create(component, manifest);
		var release = RuntimeResolver.Resolve(source, manifest, null).Release;
		Assert.StartsWith("22.", release.Version, StringComparison.Ordinal);
		var runner = new BuildRunner { Probe = _ => new(0, $"v{release.Version}\n", "") };
		var archive = await this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken);
		var completed = ContainerManifest.Read(manifest.ManifestPath).Components[0];
		Assert.Equal("nodejs", completed["runtime"]);
		Assert.EndsWith("@" + release.Version, completed["runtime-id"], StringComparison.Ordinal);
		Assert.Equal(release.Hash, completed["runtime-sha256"]);

		using(var bundle = ContainerBundle.Open(archive))
		{
			var application = Assert.Single(bundle.Plan.Services, item => item.Kind == "application");
			Assert.Equal(completed["runtime-id"], application.Package.Runtime);
		}

		WriteApplication("24");
		var replay = ManifestFactory.Create(CreateContext(manifest.ManifestPath, "--output:replay"));
		var fresh = new BuildRunner();
		var error = await Assert.ThrowsAsync<ContainerizationException>(() => this.CreateBuilder(fresh).BuildAsync(replay, TestContext.Current.CancellationToken));
		Assert.Equal(2, error.Code);
		Assert.Empty(fresh.Calls);
		Assert.False(File.Exists(replay.ManifestPath));

		var replan = ManifestFactory.Create(CreateContext(manifest.ManifestPath, "--output:replan"), planning: true);
		var updated = Assert.Single(ServicePlanner.Prepare(replan), item => item.Component.IsPackage);
		Assert.StartsWith("24.", updated.Runtime.Release.Version, StringComparison.Ordinal);

		void WriteApplication(string line) => PackageFixtures.Write(component["package"], "application", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			[".application"] = $$"""{"version":1,"service":"main@west.service","directory":".","command":["node","server.mjs"],"runtime":"node@{{line}}"}""",
			["main@west.service"] = "[Service]\nWorkingDirectory=/opt/application\nExecStart=node server.mjs\n",
			["helper.service"] = "[Service]\nExecStart=/bin/false\n",
			["server.mjs"] = "script",
		});
	}

	[Theory]
	[InlineData("podman", "java", "debian@13")]
	[InlineData("podman", "java@8", "debian@13")]
	[InlineData("docker", "node", "rocky@9")]
	[InlineData("podman", "jre@17", "rocky@9")]
	[InlineData("docker", "nodejs@22", "debian@13")]
	public async Task RuntimeArchivesAreVerifiedLockedAndReusedOnReplayAsync(string engine, string runtime, string upstream)
	{
		var java = runtime.StartsWith('j');
		var entry = java ? "/usr/bin/java -jar application.jar" : "node --require ./helper.js server.mjs";
		var manifest = this.CreateRuntimeApplication(engine, runtime, entry);
		manifest.Components[0]["upstream"] = upstream;
		manifest.Components[0]["user"] = "redis:storage";
		manifest.Components[0]["environment!PATH"] = "/usr/bin:/opt/extra";
		manifest.Components[0][java ? "environment!JAVA_TOOL_OPTIONS" : "environment!NODE_OPTIONS"] = "--application-only";
		var source = ApplicationPlanner.Create(manifest.Components[0], manifest);
		var plan = RuntimeResolver.Resolve(source, manifest, null);
		var release = plan.Release;
		var expected = $"{plan.Definition.Provider}@{release.Version}";
		var build = runtime == "java@8" ? "1.8.0_514-b01" : $"{release.Version}-LTS";
		var runner = new BuildRunner { Probe = _ => java ? new(0, "", $"OpenJDK Runtime Environment (build {build})") : new(0, $"v{release.Version}\n", "") };
		var archive = await this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken);
		var recipe = Assert.Single(runner.RuntimeRecipes);
		var completed = ContainerManifest.Read(manifest.ManifestPath).Components[0];

		Assert.Contains(upstream.StartsWith("debian", StringComparison.Ordinal) ? "apt-get install" : "dnf install", recipe);
		Assert.Contains(release.Url, recipe);
		Assert.Contains(release.Hash, recipe);
		Assert.True(recipe.IndexOf("sha256sum -c", StringComparison.Ordinal) < recipe.IndexOf("tar -xzf", StringComparison.Ordinal));
		Assert.DoesNotContain("application.tar.gz", recipe);
		Assert.DoesNotContain("999:200", recipe);
		Assert.Equal(expected, completed["runtime-id"]);
		Assert.Equal(release.Hash, completed["runtime-sha256"]);
		Assert.Contains($"ENV PATH=\"{plan.Definition.Directory}/bin:", runner.Dockerfile);
		Assert.Equal(java, runner.Dockerfile.Contains("ENV JAVA_HOME=\"/opt/java\"", StringComparison.Ordinal));
		Assert.Contains("USER 999:200", runner.Dockerfile);
		Assert.Contains("\"/usr/bin:/opt/extra\"", runner.Dockerfile);
		Assert.Contains(" -ef ", runner.Dockerfile);
		Assert.DoesNotContain("--application-only", runner.Dockerfile);
		Assert.Equal(java ? "application.jar" : "server.mjs", source.Entry.File);
		Assert.Contains($"\"{source.Entry.File}\"", runner.Dockerfile);
		Assert.DoesNotContain("application-user.sh", recipe);

		using(var bundle = ContainerBundle.Open(archive))
		{
			var application = Assert.Single(bundle.Plan.Services, item => item.Kind == "application");
			Assert.Equal(expected, application.Package.Runtime);
			Assert.Null(application.Entrypoint);
			Assert.Contains($"ENTRYPOINT {JsonSerializer.Serialize(entry.Split(' '))}", runner.Dockerfile);
		}

		var replay = ManifestFactory.Create(CreateContext(manifest.ManifestPath, "--output:replay"));
		await this.CreateBuilder(runner).BuildAsync(replay, TestContext.Current.CancellationToken);

		Assert.Single(runner.RuntimeRecipes);
		var probes = runner.Calls.Where(args => args[0] == "run").ToArray();

		Assert.Equal(3, probes.Length);
		Assert.All(probes, args =>
		{
			Assert.Contains("none", args);
			Assert.Equal(java ? "/opt/java/bin/java" : "/opt/nodejs/bin/node", args[^3]);
			Assert.Equal(plan.Definition.Verify, args[^1]);
			Assert.DoesNotContain("--application-only", args);
			Assert.DoesNotContain("./helper.js", args);
		});
		Assert.Empty(runner.Containers);
		Assert.Empty(runner.Images);

		var invalid = ManifestFactory.Create(CreateContext(manifest.ManifestPath, "--output:invalid"));
		invalid.Components[0]["runtime-sha256"] = new string('0', 64);
		Assert.Equal(2, Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(invalid)).Code);

		var replan = ManifestFactory.Create(CreateContext(manifest.ManifestPath, "--output:replan"), planning: true);
		var draft = ContainerManifest.Read(this.CreateBuilder(runner).Plan(replan)).Components[0];
		Assert.Null(draft["runtime-id"]);
		Assert.Null(draft["runtime-sha256"]);
		Assert.Equal(completed["runtime"], draft["runtime"]);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task WrongRuntimeFailsInTheCacheOrFinalImageBeforePublishingAsync(bool final)
	{
		var manifest = this.CreateRuntimeApplication("podman", "node@24.5.0", "node index.js");
		var runner = new BuildRunner { Probe = application => new(0, application == final ? "v22.1.2" : "v24.5.0", "") };

		var error = await Assert.ThrowsAsync<ContainerizationException>(() => this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken));

		Assert.Equal(2, error.Code);
		Assert.False(File.Exists(manifest.ManifestPath));
		Assert.Equal(final ? 1 : 0, runner.FinalImages.Count);
		Assert.Empty(runner.Images);
		Assert.Empty(runner.Containers);
	}

	[Theory]
	[InlineData(false, false)]
	[InlineData(false, true)]
	[InlineData(true, false)]
	[InlineData(true, true)]
	public async Task SharedFrameworkDependencyIsVerifiedInBothImagesAsync(bool final, bool direct)
	{
		const string CONFIG = """
			{"runtimeOptions":{"frameworks":[
				{"name":"Microsoft.NETCore.App","version":"10.0.14","rollForward":"Disable"},
				{"name":"Microsoft.AspNetCore.App","version":"10.0.14","rollForward":"LatestPatch"}
			]}}
			""";
		var manifest = this.CreateRuntimeApplication("podman", "aspnet", "dotnet application.dll", direct ? CONFIG : null);
		var runner = new BuildRunner
		{
			Probe = _ => new(0, FrameworkOutput("10.0.14", "10.0.15") + "Microsoft.AspNetCore.App 10.0.14 [/shared]\n" +
				(direct ? "Microsoft.NETCore.App 10.0.15 [/shared]\n" : ""), ""),
			FrameworkProbe = application => new(0, JsonSerializer.Serialize(new
			{
				runtimeOptions = new { framework = new { name = "Microsoft.NETCore.App", version = application == final ? "10.0.15" : "10.0.14" } },
			}), ""),
		};

		var error = await Assert.ThrowsAsync<ContainerizationException>(() => this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken));

		Assert.Equal(2, error.Code);
		Assert.Contains("Microsoft.NETCore.App", error.Message);
		Assert.Contains("10.0.15", error.Message);
		Assert.Equal(final ? 1 : 0, runner.FinalImages.Count);
		var probes = runner.Calls.Where(args => args.Contains("/bin/cat")).ToArray();
		Assert.Equal(final ? 2 : 1, probes.Length);
		Assert.All(probes, args =>
		{
			Assert.Equal("none", args[Array.IndexOf(args, "--network") + 1]);
			Assert.Equal("/shared/10.0.15/Microsoft.AspNetCore.App.runtimeconfig.json", args[^1]);
		});
		Assert.False(File.Exists(manifest.ManifestPath));
		Assert.Empty(runner.Images);
		Assert.Empty(runner.Containers);
	}

	[Theory]
	[InlineData(1, "")]
	[InlineData(0, "invalid")]
	[InlineData(0, """{"runtimeOptions":{}}""")]
	public async Task SharedFrameworkDependencyRequiresReadableRuntimeMetadataAsync(int code, string content)
	{
		var manifest = this.CreateRuntimeApplication("podman", "aspnet", "dotnet application.dll");
		var runner = new BuildRunner
		{
			Probe = _ => new(0, FrameworkOutput("10.0.14"), ""),
			FrameworkProbe = _ => new(code, content, ""),
		};
		var error = await Assert.ThrowsAsync<ContainerizationException>(() => this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken));
		Assert.Equal(2, error.Code);
		Assert.Contains("Microsoft.AspNetCore.App.runtimeconfig.json", error.Message);
		Assert.False(File.Exists(manifest.ManifestPath));
		Assert.Empty(runner.FinalImages);
	}

	[Fact]
	public async Task FrameworkPatchesCannotDriftWhenReplayingCompletedManifestsAsync()
	{
		var manifest = this.CreateRuntimeApplication("podman", "aspnet", "dotnet application.dll");
		var runner = new BuildRunner { Probe = _ => new(0, FrameworkOutput("10.0.8", "10.0.8"), "") };
		await this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken);
		var completed = ContainerManifest.Read(manifest.ManifestPath).Components[0];

		Assert.Equal("aspnetcore", completed["runtime"]);
		Assert.Equal("aspnetcore@10.0.8", completed["runtime-id"]);
		Assert.Null(completed["runtime-sha256"]);
		Assert.Contains("aspnetcore-runtime-10.0", Assert.Single(runner.RuntimeRecipes));

		runner.Probe = _ => new(0, FrameworkOutput("10.0.9", "10.0.9"), "");
		var replay = ManifestFactory.Create(CreateContext(manifest.ManifestPath, "--output:replay"));
		var error = await Assert.ThrowsAsync<ContainerizationException>(() => this.CreateBuilder(runner).BuildAsync(replay, TestContext.Current.CancellationToken));
		Assert.Equal(2, error.Code);
		Assert.False(File.Exists(replay.ManifestPath));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task EverySharedFrameworkMustMeetItsMinimumBeforePublishingAsync(bool final)
	{
		var manifest = this.CreateRuntimeApplication("podman", "aspnet", "dotnet application.dll", FrameworkConfig("10.0.90"));
		var runner = new BuildRunner { Probe = application => new(0, FrameworkOutput(application == final ? "10.0.14" : "10.0.90"), "") };

		var error = await Assert.ThrowsAsync<ContainerizationException>(() => this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken));

		Assert.Equal(2, error.Code);
		Assert.Contains("Microsoft.NETCore.App", error.Message);
		Assert.Contains("10.0.90", error.Message);
		Assert.False(File.Exists(manifest.ManifestPath));
		Assert.Equal(final ? 1 : 0, runner.FinalImages.Count);
		Assert.Empty(runner.Images);
		Assert.Empty(runner.Containers);
	}

	[Theory]
	[InlineData("debian@13", "dotnet application.dll")]
	[InlineData("rocky@9", "/opt/application/application")]
	public async Task SharedFrameworkPatchesAreRecordedAndRestoredTogetherAsync(string upstream, string entry)
	{
		const string IDENTITY = "aspnetcore@10.0.14;dotnet@10.0.15";
		var manifest = this.CreateRuntimeApplication("podman", "aspnet@10.0.0", entry, FrameworkConfig("10.0.9"));
		manifest.Components[0]["upstream"] = upstream;
		var runner = new BuildRunner { Probe = _ => new(0, FrameworkOutput("10.0.15"), "") };
		var archive = await this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken);
		var completed = ContainerManifest.Read(manifest.ManifestPath).Components[0];

		Assert.Equal("aspnetcore@10.0.0", completed["runtime"]);
		Assert.Equal(IDENTITY, completed["runtime-id"]);
		Assert.All(runner.Calls.Where(args => args.Contains("--list-runtimes")), args => Assert.Equal("/usr/bin/dotnet", args[^3]));
		Assert.Null(completed["runtime-sha256"]);

		using(var bundle = ContainerBundle.Open(archive))
			Assert.Equal(IDENTITY, Assert.Single(bundle.Plan.Services, item => item.Kind == "application").Package.Runtime);

		var replay = ManifestFactory.Create(CreateContext(manifest.ManifestPath, "--output:replay"));
		await this.CreateBuilder(runner).BuildAsync(replay, TestContext.Current.CancellationToken);
		Assert.Single(runner.RuntimeRecipes);

		var refresh = ManifestFactory.Create(CreateContext(manifest.ManifestPath, "--output:refresh"));
		var builder = new ContainerBundleBuilder(runner, Path.Combine(_root, "cache"), Path.Combine(_root, "executor"), refresh: true, output: _ => { });
		await builder.BuildAsync(refresh, TestContext.Current.CancellationToken);
		Assert.Equal(IDENTITY, ContainerManifest.Read(refresh.ManifestPath).Components[0]["runtime-id"]);
		var recipe = Assert.Single(runner.RuntimeRecipes.Skip(1));

		if(upstream == "debian@13")
		{
			Assert.Contains("apt-cache madison aspnetcore-runtime-10.0", recipe);
			Assert.Contains("10[.]0[.]14", recipe);
			Assert.Contains("apt-cache madison dotnet-runtime-10.0", recipe);
			Assert.Contains("10[.]0[.]15", recipe);
			Assert.Contains("aspnetcore-runtime-10.0=\"$revision0\" dotnet-runtime-10.0=\"$revision1\"", recipe);
		}
		else
			Assert.Contains("dnf install -y 'aspnetcore-runtime-10.0-10.0.14-*' 'dotnet-runtime-10.0-10.0.15-*'", recipe);

		var replan = ManifestFactory.Create(CreateContext(manifest.ManifestPath, "--output:replan"), planning: true);
		var draft = ContainerManifest.Read(this.CreateBuilder(runner).Plan(replan)).Components[0];
		Assert.Equal(completed["runtime"], draft["runtime"]);
		Assert.Null(draft["runtime-id"]);
	}

	[Fact]
	public async Task SharedFrameworkCacheRechecksTheSecondaryMinimumAndFinalImageLockAsync()
	{
		var runner = new BuildRunner { Probe = _ => new(0, FrameworkOutput("10.0.8", "10.0.8"), "") };
		var first = this.CreateRuntimeApplication("podman", "aspnet", "dotnet application.dll", FrameworkConfig("10.0.8"));
		first["output"] = Path.Combine(_root, "first");
		await this.CreateBuilder(runner).BuildAsync(first, TestContext.Current.CancellationToken);

		var second = this.CreateRuntimeApplication("podman", "aspnet", "dotnet application.dll", FrameworkConfig("10.0.9"));
		second["output"] = Path.Combine(_root, "second");
		runner.Probe = _ => new(0, FrameworkOutput("10.0.9", "10.0.8"), "");
		await this.CreateBuilder(runner).BuildAsync(second, TestContext.Current.CancellationToken);
		Assert.Equal(2, runner.RuntimeRecipes.Count);

		var replay = ManifestFactory.Create(CreateContext(second.ManifestPath, "--output:drift"));
		runner.Probe = _ => new(0, FrameworkOutput("10.0.10", "10.0.8") + "Microsoft.NETCore.App 10.0.9 [/shared]\n", "");
		var error = await Assert.ThrowsAsync<ContainerizationException>(() => this.CreateBuilder(runner).BuildAsync(replay, TestContext.Current.CancellationToken));
		Assert.Equal(2, error.Code);
		Assert.Contains("Microsoft.NETCore.App", error.Message);
		Assert.Contains("10.0.9", error.Message);
		Assert.False(File.Exists(replay.ManifestPath));
		Assert.Equal(2, runner.RuntimeRecipes.Count);
	}

	private static string FrameworkOutput(string version, string aspnet = "10.0.14") =>
		$"Microsoft.AspNetCore.App {aspnet} [/shared]\nMicrosoft.NETCore.App {version} [/shared]\n";

	private static string FrameworkConfig(string minimum) => $$"""
		{
			"runtimeOptions": {
				"frameworks": [
					{"name":"Microsoft.NETCore.App","version":"{{minimum}}"},
					{"name":"Microsoft.AspNetCore.App","version":"10.0.0"}
				]
			}
		}
		""";

	private ContainerManifest CreateRuntimeApplication(string engine, string runtime, string entry, string config = null)
	{
		var manifest = this.CreateApplication(engine);
		var component = manifest.Components[0];
		component["runtime"] = runtime;

		PackageFixtures.Write(component["package"], "application", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["server.mjs"] = "script",
			["helper.js"] = "preload",
			["index.js"] = "script",
			["application.dll"] = "assembly",
			["application.jar"] = "archive",
			["main.py"] = "script",
			["app.py"] = "script",
			["worker.pyz"] = "archive",
			["invalid.pyz"] = "invalid",
			["application.service"] = $"[Service]\nWorkingDirectory=/opt/application\nExecStart={entry}\n",
			["application.runtimeconfig.json"] = config ?? """{"runtimeOptions":{"framework":{"name":"Microsoft.AspNetCore.App","version":"10.0.0"}}}""",
		}, binaries: new() { ["application"] = ElfFixtures.CreateAppHost("application.dll") });

		manifest.Normalize();
		return manifest;
	}
}
