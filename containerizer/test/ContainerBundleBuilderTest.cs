using System;
using System.IO;
using System.Text;
using System.Formats.Tar;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

using Zongsoft.Components;
using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

public sealed partial class ContainerBundleBuilderTest : IDisposable
{
	private readonly string _root = Path.Combine(Path.GetTempPath(), "containerizer-build-tests-" + Guid.NewGuid().ToString("N"));
	private static readonly string _digest = "sha256:" + new string('a', 64);
	public ContainerBundleBuilderTest() => Directory.CreateDirectory(_root);
	public void Dispose() => Directory.Delete(_root, true);

	[Fact]
	public async Task RejectsTruncatedExecutorBeforeConnectingToEngine()
	{
		var manifest = this.CreateManifest("offline");
		File.WriteAllBytes(Path.Combine(_root, "executor"), [0x7f, 0x45, 0x4c, 0x46]);
		var runner = new BuildRunner();

		var exception = await Assert.ThrowsAsync<ContainerizationException>(() => this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken));
		Assert.Equal(3, exception.Code);
		Assert.Empty(runner.Calls);
	}

	[Theory]
	[InlineData("offline", null)]
	[InlineData("online", null)]
	[InlineData("offline", "online")]
	[InlineData("online", "offline")]
	public async Task BuildsFlatDeliveryWithIdenticalManifestAndVerifiedInventoryAsync(string mode, string serviceImaging)
	{
		var manifest = this.CreateManifest(mode);
		Files.Write(Path.Combine(_root, "zh-Hans", "containerizer.resources.dll"), "stale resources");
		if(serviceImaging != null)
			manifest.Components[0]["imaging"] = serviceImaging;
		manifest.Components[0]["tag"] = "8.10.2";
		var runner = new BuildRunner();
		var archive = await this.CreateBuilder(runner).BuildAsync(manifest, CancellationToken.None);

		Assert.Equal("example@1.0-x64.tar.gz", Path.GetFileName(archive));
		Assert.Equal([".settings", "example@1.0-x64.container", "example@1.0-x64.tar.gz"], Directory.GetFiles(manifest["output"]).Select(Path.GetFileName).Order(StringComparer.Ordinal));
		Assert.Empty(Directory.GetDirectories(manifest["output"]));
		Assert.Equal("[redis]\r\ntag=8.10.2\r\n", File.ReadAllText(Path.Combine(manifest["output"], ".settings")));
		Assert.False(Directory.Exists(runner.Workspace));

		var unpacked = Path.Combine(_root, "unpacked");
		Files.Extract(archive, unpacked);
		var readme = File.ReadAllText(Path.Combine(unpacked, "README.md"));
		var readmeZhHans = File.ReadAllText(Path.Combine(unpacked, "README.zh-Hans.md"));
		Assert.Contains("Target:", readme);
		Assert.Contains("目标系统：", readmeZhHans);
		Assert.Contains("Services: redis@8.10.2.", readme);
		Assert.Contains("服务：redis@8.10.2。", readmeZhHans);
		Assert.False(Directory.Exists(Path.Combine(unpacked, "zh-Hans")));
		Assert.Equal(File.ReadAllBytes(manifest.ManifestPath), File.ReadAllBytes(Path.Combine(unpacked, Path.GetFileName(manifest.ManifestPath))));

		var recorded = ContainerManifest.Read(manifest.ManifestPath);
		var component = Assert.Single(recorded.Components);

		Assert.Equal(mode, recorded["imaging"]);
		Assert.Equal(serviceImaging, component["imaging"]);
		Assert.False(recorded.Root.ContainsKey("mode"));
		Assert.False(component.Values.ContainsKey("mode"));
		Assert.Equal("8.10.2", component["tag"]);
		Assert.Equal("x64", recorded["architecture"]);
		Assert.Equal("debian@13", recorded["distribution"]);
		Assert.False(component.Values.ContainsKey("platform"));
		Assert.False(component.Values.ContainsKey("architecture"));
		Assert.Equal("docker.io/library/redis", component["repository"]);
		Assert.Equal(_digest, component["digest"]);
		Assert.Equal("2026-09-15T05:30:05Z", component["timestamp"]);
		Assert.Equal("123456", component["size"]);
		Assert.Equal("literal ${NOT_A_VARIABLE} ${NOT_A_VARIABLE}", component["environment!LITERAL"]);

		var planFile = Path.Combine(unpacked, "containerizer.json");
		Assert.Contains($"{Files.Hash(planFile)}  containerizer.json", File.ReadAllLines(Path.Combine(unpacked, "checksums.sha256")));
		var node = Files.Load(planFile, ProtocolJson.Default.ContainerBundlePlan);
		Assert.Equal(1, node.Schema);
		Assert.Equal("linux/amd64", Assert.Single(node.Services).Image.Platform);
		Assert.Equal(serviceImaging ?? mode, Assert.Single(node.Services).Image.Mode);
		var image = Assert.Single(node.Services).Image;
		Assert.StartsWith("containerizer/" + node.Project + "/redis:", image.Reference, StringComparison.Ordinal);
		using var compose = JsonDocument.Parse(File.ReadAllText(Path.Combine(unpacked, "compose.yaml")));
		Assert.Equal(image.Reference, compose.RootElement.GetProperty("services").GetProperty("redis").GetProperty("image").GetString());
		Assert.DoesNotContain(runner.Calls, arguments => arguments[0] == "tag" && arguments[^1] == image.Reference);
		var exports = runner.Calls.Where(arguments => arguments[0] == "save" || arguments.Take(2).SequenceEqual(["image", "save"])).ToArray();

		if(image.Mode == "offline")
			Assert.Equal(image.Id, Assert.Single(exports)[^1]);
		else
			Assert.Empty(exports);

		Assert.Equal(Files.Hash(manifest.ManifestPath), node.SourceHash);
		Assert.Contains(node.Files, file => file.Path == Path.GetFileName(manifest.ManifestPath) && file.Hash == node.SourceHash);
		Assert.Contains(node.Files, file => file.Path == "README.md");
		Assert.Contains(node.Files, file => file.Path == "README.zh-Hans.md");
		Assert.DoesNotContain(node.Files, file => file.Path.StartsWith("zh-Hans/", StringComparison.Ordinal));
		Assert.All(node.Files, file =>
		{
			Assert.Equal(file.Hash, Files.Hash(Files.ResolveRelativePath(unpacked, file.Path)));
			Assert.Equal(file.Length, new FileInfo(Files.ResolveRelativePath(unpacked, file.Path)).Length);
		});
		Assert.Equal((serviceImaging ?? mode) == "offline", File.Exists(Path.Combine(unpacked, "images", "redis.tar")));
		Assert.Equal(mode == "offline", File.Exists(Path.Combine(unpacked, "packages", "engine.deb")));

		var defaults = File.ReadAllBytes(Path.Combine(manifest["output"], ".settings"));
		var replay = ManifestFactory.Create(CreateContext(manifest.ManifestPath, "--output:replay"));
		Assert.Equal(component["environment!LITERAL"], Assert.Single(replay.Components)["environment!LITERAL"]);

		var replayArchive = await this.CreateBuilder(new BuildRunner()).BuildAsync(replay, CancellationToken.None);
		Assert.True(File.Exists(replayArchive));
		Assert.False(File.Exists(Path.Combine(replay["output"], ".settings")));
		Assert.Equal(defaults, File.ReadAllBytes(Path.Combine(manifest["output"], ".settings")));
	}

	[Fact]
	public async Task InitializationDependenciesSurvivePackingAndReplayAsync()
	{
		var manifest = this.CreateManifest("online");
		var prefix = Path.Combine(_root, "example(migrate)@1.0_linux-x64");
		File.WriteAllText(prefix + ".tar.gz", "migration fixture");
		File.WriteAllText(prefix + ".sh", "launcher fixture");
		manifest.Migrations.Add(new() { Archive = prefix + ".tar.gz", Dependencies = ["redis:healthy"], Provides = ["redis:initialized"] });
		manifest.Components.Add(new() { Name = "client", ["template"] = "redis", ["settings"] = "port=none", ["dependencies"] = "redis:initialized" });

		var archive = await this.CreateBuilder(new BuildRunner()).BuildAsync(manifest, TestContext.Current.CancellationToken);
		using var bundle = ContainerBundle.Open(archive);
		var replay = ManifestFactory.Create(CreateContext(manifest.ManifestPath, "--output:replay"));
		var rebuilt = await this.CreateBuilder(new BuildRunner()).BuildAsync(replay, TestContext.Current.CancellationToken);
		using var second = ContainerBundle.Open(rebuilt);

		foreach(var item in new[] { bundle, second })
		{
			var migration = Assert.Single(item.Plan.Migrations);
			Assert.Equal(["redis:healthy"], migration.Dependencies);
			Assert.Equal(["redis:initialized"], migration.Provides);
			Assert.Equal("redis", Assert.Single(item.Schedule.Groups[0]).Id);
			Assert.Equal("client", Assert.Single(item.Schedule.Groups[1]).Id);
		}
	}

	[Theory]
	[InlineData("none", null, "redis:6379")]
	[InlineData("16379", null, "redis:6379")]
	[InlineData("16379", "format=redis://${address}/${settings:database}", "redis://redis:6379/1")]
	public async Task ServiceReferenceFormatSurvivesBundleVerificationAndReplayAsync(string publication, string format, string expected)
	{
		var manifest = this.CreateManifest("online");
		manifest.Components[0]["settings"] = $"port={publication};storage=temporary";
		manifest.Components.Add(new() { Name = "client", ["template"] = "client.template", ["environment!ENDPOINT"] = "redis" });
		File.WriteAllText(Path.Combine(_root, "client.template"), $$"""
			version=1
			image=docker.io/library/redis
			command=["client"]
			health=["CMD","true"]

			[settings cache]
			reference=redis
			port=default
			environment=ENDPOINT
			argument=--connect
			{{format}}

			[settings database]
			default=1
			""");

		var archive = await this.CreateBuilder(new BuildRunner()).BuildAsync(manifest, TestContext.Current.CancellationToken);
		using var bundle = ContainerBundle.Open(archive);
		var server = bundle.Plan.Services.Single(item => item.Id == "redis");
		Assert.Equal(["redis"], bundle.Plan.Services.Single(item => item.Id == "client").Dependencies);

		if(publication == "none")
			Assert.Empty(server.Ports);
		else
			Assert.Equal(16379, Assert.Single(server.Ports).Host);

		using var compose = JsonDocument.Parse(File.ReadAllText(Path.Combine(bundle.Directory, "compose.yaml")));
		var services = compose.RootElement.GetProperty("services");
		Assert.Equal(publication != "none", services.GetProperty("redis").TryGetProperty("ports", out _));
		var client = services.GetProperty("client");
		Assert.Equal(expected, client.GetProperty("environment").GetProperty("ENDPOINT").GetString());
		Assert.Equal(["client", "--connect", expected], client.GetProperty("command").EnumerateArray().Select(item => item.GetString()));

		var replay = ManifestFactory.Create(CreateContext(manifest.ManifestPath, "--output:replay"));
		Assert.Equal("redis", replay.Components[1].Settings["cache"]);
		Assert.Equal("redis", replay.Components[1]["environment!ENDPOINT"]);
		var rebuilt = await this.CreateBuilder(new BuildRunner()).BuildAsync(replay, TestContext.Current.CancellationToken);
		using var second = ContainerBundle.Open(rebuilt);
		Assert.Equal(bundle.Plan.Services[1].ConfigurationHash, second.Plan.Services[1].ConfigurationHash);
	}

	[Fact]
	public async Task ReadOnlyConfigurationPreservesSourceAndCleansUpWorkspaceAsync()
	{
		var manifest = this.CreateManifest("offline");
		var file = new FileInfo(Path.Combine(_root, "ca.crt"));
		File.WriteAllText(file.FullName, "test certificate");
		manifest.Components[0]["file!/etc/tls/ca.crt"] = "./ca.crt";
		var runner = new BuildRunner();
		file.IsReadOnly = true;

		try
		{
			var archive = await this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken);
			using var bundle = ContainerBundle.Open(archive);
			var mount = Assert.Single(bundle.Plan.Services[0].Mounts, item => item.ReadOnly);
			Assert.Equal("test certificate", File.ReadAllText(Path.Combine(bundle.Directory, mount.Source)));
			Assert.False(Directory.Exists(runner.Workspace));
			file.Refresh();
			Assert.True(file.IsReadOnly);
		}
		finally
		{
			file.IsReadOnly = false;
		}
	}

	[Theory]
	[InlineData("debian@13", null)]
	[InlineData("rocky@9", "z")]
	public async Task SharedDataSurvivesPackagingAndReplayAsync(string distribution, string label)
	{
		var manifest = this.CreateManifest("online");
		manifest["distribution"] = distribution;
		manifest["bootstrap"] = "existing";
		manifest.Components[0]["data!/var/log/site"] = "access";
		manifest.Components.Add(new() { Name = "observer", ["template"] = "redis", ["settings"] = "port=none", ["data!/logs"] = "redis:access" });

		var archive = await this.CreateBuilder(new BuildRunner()).BuildAsync(manifest, TestContext.Current.CancellationToken);
		using var bundle = ContainerBundle.Open(archive);
		var writer = Assert.Single(bundle.Plan.Services[0].Mounts, mount => mount.Shared);
		var reader = Assert.Single(bundle.Plan.Services[1].Mounts, mount => mount.Shared);
		Assert.Equal(label, writer.Selinux);
		Assert.Equal(label, reader.Selinux);
		Assert.Equal(writer.Source, reader.Source);
		Assert.DoesNotContain(bundle.Plan.Files, file => file.Path.Contains(".shared/", StringComparison.Ordinal));

		using var compose = JsonDocument.Parse(File.ReadAllText(Path.Combine(bundle.Directory, "compose.yaml")));
		var services = compose.RootElement.GetProperty("services");

		foreach(var name in new[] { "redis", "observer" })
		{
			var volumes = services.GetProperty(name).GetProperty("volumes").EnumerateArray();
			var volume = Assert.Single(volumes, item => item.GetProperty("source").GetString() == writer.Source);
			Assert.Equal(name == "observer", volume.GetProperty("read_only").GetBoolean());
			Assert.False(volume.GetProperty("bind").GetProperty("create_host_path").GetBoolean());
		}

		var replay = ManifestFactory.Create(CreateContext(manifest.ManifestPath, "--output:replay"));
		Assert.Equal("redis:access", replay.Components[1]["data!/logs"]);
		var rebuilt = await this.CreateBuilder(new BuildRunner()).BuildAsync(replay, TestContext.Current.CancellationToken);
		using var second = ContainerBundle.Open(rebuilt);
		Assert.Equal(bundle.Plan.Services[1].ConfigurationHash, second.Plan.Services[1].ConfigurationHash);
	}

	[Fact]
	public async Task BuildUsesTemplateTagForImageLookupAndBackfillAsync()
	{
		var manifest = this.CreateManifest("online");
		File.WriteAllText(Path.Combine(_root, "cache.template"), "version=1\nimage=docker.io/library/redis\ntag=8.4\nhealth=[\"CMD\",\"true\"]\n");
		manifest.Components[0]["template"] = "cache.template";
		var runner = new BuildRunner();

		await this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken);

		Assert.Contains(runner.Calls, arguments => arguments.Take(2).SequenceEqual(["image", "inspect"]) && arguments[^1] == "docker.io/library/redis:8.4");
		Assert.Equal("8.4", Assert.Single(ContainerManifest.Read(manifest.ManifestPath).Components)["tag"]);
		Assert.Equal("[redis]\r\ntag=8.4\r\n", File.ReadAllText(Path.Combine(manifest["output"], ".settings")));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task FailureOrCancellationCleansWorkspaceAndPreservesInputsAsync(bool cancel)
	{
		var manifest = this.CreateManifest("offline");
		Directory.CreateDirectory(manifest["output"]);
		var defaults = Path.Combine(manifest["output"], ".settings");
		File.WriteAllText(defaults, "[redis]\r\ntag=8.4\r\n");
		var runner = new BuildRunner { FailExport = !cancel, CancelExport = cancel };

		if(cancel)
			await Assert.ThrowsAsync<OperationCanceledException>(() => this.CreateBuilder(runner).BuildAsync(manifest, CancellationToken.None));
		else
			await Assert.ThrowsAsync<ContainerizationException>(() => this.CreateBuilder(runner).BuildAsync(manifest, CancellationToken.None));

		Assert.False(Directory.Exists(runner.Workspace));
		Assert.Equal([".settings"], Directory.GetFiles(manifest["output"]).Select(Path.GetFileName));
		Assert.Equal("[redis]\r\ntag=8.4\r\n", File.ReadAllText(defaults));
		Assert.DoesNotContain(runner.Calls, arguments => arguments[0] == "tag" && arguments[^1].StartsWith("containerizer/", StringComparison.Ordinal));
		Assert.True(File.Exists(Path.Combine(_root, "input.container")));
	}

	[Fact]
	public async Task MixedComponentOrderKeepsApplicationAndInfrastructureImagesAssociatedAsync()
	{
		var manifest = this.CreateApplication("podman");
		manifest.Components.Reverse();

		var archive = await this.CreateBuilder(new BuildRunner()).BuildAsync(manifest, TestContext.Current.CancellationToken);
		var directory = Path.Combine(_root, "mixed-order");
		Files.Extract(archive, directory);
		var plan = Files.Load(Path.Combine(directory, ContainerBundlePlan.FileName), ProtocolJson.Default.ContainerBundlePlan);
		var completed = ContainerManifest.Read(manifest.ManifestPath);

		Assert.Equal(["redis", "application"], plan.Services.Select(service => service.Id));
		Assert.Equal(_digest, plan.Services[0].Image.Digest);
		Assert.Null(plan.Services[0].Package);
		Assert.Equal("application", plan.Services[1].Package.Name);
		Assert.Equal("images/application.tar", plan.Services[1].Image.Archive);
		Assert.Equal(_digest, completed.Components[0]["digest"]);
		Assert.Null(completed.Components[1]["digest"]);
	}

	[Theory]
	[InlineData("docker", true)]
	[InlineData("podman", false)]
	public async Task ExistingApplicationImagesKeepTheirStartupAndReplayWithoutTheTagAsync(string engine, bool registry)
	{
		this.CreateManifest("online");
		var input = Path.Combine(_root, "input.container");
		File.WriteAllText(Path.Combine(_root, "settings.txt"), "literal ${value}");
		File.WriteAllText(input, $"name=example\nversion=1.0\nsource=.\noutput=delivery\ndistribution=debian\nengine={engine}\nimaging=online\nbootstrap=online\n[worker]\nimage=team/worker:dev\nenvironment!PROFILE=sample\nfile!/app/settings.txt=./settings.txt\n");
		var manifest = ManifestFactory.Create(CreateContext(input));
		var runner = new BuildRunner { RegistryImage = registry, ImageHealth = ["CMD", "/app/probe"] };
		var archive = await this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken);
		var locked = registry ? "docker.io/team/worker@" + _digest : BuildRunner.WorkerId;
		var completed = Assert.Single(ContainerManifest.Read(manifest.ManifestPath).Components);
		Assert.Equal(locked, completed["image"]);
		Assert.Null(completed["digest"]);
		Assert.Null(completed["identity"]);
		Assert.Null(completed["package"]);

		var directory = Path.Combine(_root, "unpacked");
		Files.Extract(archive, directory);
		using var bundle = ContainerBundle.Open(directory);
		var service = Assert.Single(bundle.Plan.Services);
		Assert.Equal("application", service.Kind);
		Assert.Null(service.Package);
		Assert.Equal("offline", service.Image.Mode);
		Assert.Equal(BuildRunner.WorkerId, service.Image.Id);
		Assert.Equal(registry ? _digest : null, service.Image.Digest);
		Assert.Equal("team/worker:dev", service.Image.SourceReference);
		Assert.Equal("images/worker.tar", service.Image.Archive);
		var mount = Assert.Single(service.Mounts);
		Assert.True(mount.ReadOnly);
		Assert.Equal("/app/settings.txt", mount.Target);
		Assert.Equal("literal ${value}", File.ReadAllText(Path.Combine(directory, mount.Source)));
		using var compose = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "compose.yaml")));
		var worker = compose.RootElement.GetProperty("services").GetProperty("worker");
		Assert.Equal("sample", worker.GetProperty("environment").GetProperty("PROFILE").GetString());

		foreach(var key in new[] { "entrypoint", "command", "working_dir", "user", "healthcheck", "ports" })
			Assert.False(worker.TryGetProperty(key, out _));

		Assert.DoesNotContain(runner.Calls, args => args[0] is "build" or "pull" or "tag" || args.Contains("rm"));
		Assert.Equal(BuildRunner.WorkerId, Assert.Single(runner.Calls, args => args.Contains("save"))[^1]);

		runner.Calls.Clear();
		var replay = ManifestFactory.Create(CreateContext(manifest.ManifestPath, "--version:1.1", "--output:replay"));
		await this.CreateBuilder(runner).BuildAsync(replay, TestContext.Current.CancellationToken);
		Assert.Contains(runner.Calls, args => args[^1] == locked);
		Assert.DoesNotContain(runner.Calls, args => args[^1].EndsWith(":dev", StringComparison.Ordinal));
	}

	[Fact]
	public async Task ExistingImageCanOverrideHealthAlongsideAPackageAndInfrastructureAsync()
	{
		var manifest = this.CreateApplication("podman");
		manifest.Components.Insert(1, new()
		{
			Name = "worker",
			["image"] = "team/worker:dev",
			["health"] = "[\"CMD\",\"/app/check\"]",
			["dependencies"] = "application:healthy;redis",
		});
		var runner = new BuildRunner { ImageHealth = ["NONE"] };
		var archive = await this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken);
		var directory = Path.Combine(_root, "mixed-images");
		Files.Extract(archive, directory);
		using var bundle = ContainerBundle.Open(directory);
		Assert.Equal(["application", "application", "infrastructure"], bundle.Plan.Services.Select(service => service.Kind));
		Assert.NotNull(bundle.Plan.Services[0].Package);
		Assert.Null(bundle.Plan.Services[1].Package);
		Assert.Equal(BuildRunner.WorkerId, bundle.Plan.Services[1].Image.Id);
		Assert.Equal("images/worker.tar", bundle.Plan.Services[1].Image.Archive);
		Assert.Equal(["application", "redis"], bundle.Plan.Services[1].Dependencies);
		Assert.Equal(["application", "redis", "worker"], bundle.Schedule.Services.Keys);
		Assert.Equal("application:healthy;redis", ContainerManifest.Read(manifest.ManifestPath).Components[1]["dependencies"]);
		using var compose = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "compose.yaml")));
		var worker = compose.RootElement.GetProperty("services").GetProperty("worker");
		Assert.Equal("/app/check", worker.GetProperty("healthcheck").GetProperty("test")[1].GetString());
		Assert.False(worker.TryGetProperty("entrypoint", out _));
	}

	[Theory]
	[InlineData("backend:healthy;worker;redis:initialized")]
	[InlineData("backend:healthy;worker;BACKEND;redis:initialized;worker:healthy;REDIS:initialized")]
	public async Task PackageDependenciesSurvivePackingAndReplayAsync(string dependencies)
	{
		this.CreateApplication("podman");
		var prefix = Path.Combine(_root, "example(migrate)@1.0_linux-x64");
		File.WriteAllText(prefix + ".tar.gz", "migration fixture");
		File.WriteAllText(prefix + ".sh", "launcher fixture");
		var input = Path.Combine(_root, "mixed.container");
		File.WriteAllText(input, $"""
			name=example
			version=1.0
			source=.
			output=delivery
			engine=podman
			migration#1=example(migrate)@1.0_linux-x64.tar.gz
			migration#1.provides=redis:initialized
			[application]
			package=application.tar.gz
			dependencies={dependencies}
			[backend]
			package=application.tar.gz
			dependencies=redis:healthy
			[worker]
			image=team/worker:dev
			health=["CMD","/app/probe"]
			[redis]
			""");

		var builder = this.CreateBuilder(new BuildRunner());
		var draft = builder.Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		var archive = await builder.BuildAsync(ManifestFactory.Create(CreateContext(draft), make: true), TestContext.Current.CancellationToken);
		using var bundle = ContainerBundle.Open(archive);
		var replay = ManifestFactory.Create(CreateContext(draft, "--output:replay"), make: true);
		Assert.Equal(dependencies, replay.Components[0]["dependencies"]);
		using var second = ContainerBundle.Open(await builder.BuildAsync(replay, TestContext.Current.CancellationToken));

		foreach(var item in new[] { bundle, second })
		{
			var services = item.Schedule.Services;
			Assert.Equal(["redis", "backend", "worker", "application"], services.Keys);
			Assert.NotNull(services["application"].Package);
			Assert.NotNull(services["backend"].Package);
			Assert.Null(services["worker"].Package);
			Assert.Equal(["backend", "worker", "redis:initialized"], services["application"].Dependencies);
			Assert.Equal(["redis"], services["backend"].Dependencies);
			Assert.Equal(0, item.Schedule.Providers["redis"]);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ImageDependencyWithoutAHealthCheckFailsBeforePublicationAsync(bool package)
	{
		var manifest = package ? this.CreateApplication("podman") : this.CreateManifest("offline");
		if(package)
			manifest.Components[0]["dependencies"] = "worker";
		else
		{
			manifest.Components.Clear();
			manifest.Components.Add(new() { Name = "api", ["image"] = "team/worker:dev", ["health"] = "[\"CMD\",\"/app/check\"]", ["dependencies"] = "worker" });
		}

		manifest.Components.Add(new() { Name = "worker", ["image"] = "team/worker:dev" });
		var runner = new BuildRunner { ImageHealth = ["NONE"] };
		var failure = await Assert.ThrowsAsync<ContainerizationException>(() => this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken));

		Assert.Equal(2, failure.Code);
		Assert.Contains("worker", failure.Message);
		Assert.False(File.Exists(manifest.ManifestPath));
	}

	[Theory]
	[InlineData("missing-id", 4)]
	[InlineData("wrong-id", 4)]
	[InlineData("wrong-platform", 4)]
	[InlineData("missing-health", 2)]
	public async Task InvalidLocalImageNeverFallsBackToPullOrPublishesAsync(string scenario, int code)
	{
		var manifest = this.CreateManifest("offline");
		manifest.Components.Clear();
		manifest.Components.Add(new() { Name = "worker", ["image"] = BuildRunner.WorkerId });
		var runner = new BuildRunner { ImageFailure = scenario };
		var failure = await Assert.ThrowsAsync<ContainerizationException>(() => this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken));
		Assert.Equal(code, failure.Code);
		Assert.DoesNotContain(runner.Calls, args => args[0] is "pull" or "tag" or "manifest" || args.Contains("rm"));
		Assert.False(File.Exists(manifest.ManifestPath));
	}

	[Fact]
	public async Task UnknownMetadataIsOmittedInsteadOfReusingStaleDisplayValuesAsync()
	{
		var manifest = this.CreateManifest("offline");
		manifest.Components[0]["timestamp"] = "2025-01-01T00:00:00Z";
		manifest.Components[0]["size"] = "999";
		await this.CreateBuilder(new BuildRunner { OmitMetadata = true }).BuildAsync(manifest, CancellationToken.None);
		var component = Assert.Single(ContainerManifest.Read(manifest.ManifestPath).Components);

		Assert.Null(component["timestamp"]);
		Assert.Null(component["size"]);
		Assert.Equal(_digest, component["digest"]);
	}

	[Fact]
	public async Task DefaultsPublicationFailureRollsBackOnlyThisDeliveryAsync()
	{
		var manifest = this.CreateManifest("offline");
		Directory.CreateDirectory(Path.Combine(manifest["output"], ".settings"));
		var previous = Path.Combine(manifest["output"], "previous.tar.gz");
		File.WriteAllText(previous, "preserve");
		var runner = new BuildRunner();
		var exception = await Record.ExceptionAsync(() => this.CreateBuilder(runner).BuildAsync(manifest, CancellationToken.None));

		Assert.True(exception is IOException or UnauthorizedAccessException);
		Assert.False(File.Exists(manifest.ManifestPath));
		Assert.False(File.Exists(Path.Combine(manifest["output"], manifest.ReleaseName + ".tar.gz")));
		Assert.Equal("preserve", File.ReadAllText(previous));
		Assert.False(Directory.Exists(runner.Workspace));
	}

	[Fact]
	public async Task ReplayCanUseItsOwnInputPathWithoutRewritingItAsync()
	{
		var manifest = this.CreateManifest("offline");
		await this.CreateBuilder(new BuildRunner()).BuildAsync(manifest, CancellationToken.None);
		File.Delete(Path.Combine(manifest["output"], manifest.ReleaseName + ".tar.gz"));
		var original = File.ReadAllBytes(manifest.ManifestPath);
		var replay = ManifestFactory.Create(CreateContext(manifest.ManifestPath));
		await this.CreateBuilder(new BuildRunner()).BuildAsync(replay, CancellationToken.None);
		Assert.Equal(original, File.ReadAllBytes(manifest.ManifestPath));
	}

	[Fact]
	public async Task ReplayUsesRecordedValuesWithoutTheOriginalBuildVariablesAsync()
	{
		var manifest = this.CreateManifest("offline");
		File.WriteAllText(Path.Combine(_root, "custom.template"), "version=1\nimage=docker.io/library/redis\ncommand=[\"redis-server\"]\nhealth=[\"CMD\",\"redis-cli\",\"ping\"]\n[environment]\nDYNAMIC=${only_at_build}\n[settings note]\nargument=--note\nvariable=only_at_build\ndefault=${missing_default}\n");
		manifest.Components[0]["template"] = "custom.template";
		manifest.Evaluator.SetVariable("only_at_build", "\\${RUNTIME_VARIABLE}");
		await this.CreateBuilder(new BuildRunner()).BuildAsync(manifest, CancellationToken.None);
		var replay = ManifestFactory.Create(CreateContext(manifest.ManifestPath, "--output:replay"));
		Assert.False(replay.Evaluator.TryGetVariable("only_at_build", out _));

		var source = TemplateCatalog.Read(Assert.Single(replay.Components), replay);
		Assert.Equal("${RUNTIME_VARIABLE}", source.Environment["DYNAMIC"]);
		Assert.Equal(["redis-server", "--note", "${RUNTIME_VARIABLE}"], source.Plan.Command);
		await this.CreateBuilder(new BuildRunner()).BuildAsync(replay, CancellationToken.None);
	}

	[Fact]
	public void BootstrapCacheIsOutsideOutputAndIsolatedBySourceAndPlatform()
	{
		var cache = Path.Combine(_root, "cache");
		var first = BuildStorage.GetBootstrapCache(Path.Combine(_root, "one"), "debian@13_x64", cache);
		Assert.NotEqual(first, BuildStorage.GetBootstrapCache(Path.Combine(_root, "two"), "debian@13_x64", cache));
		Assert.NotEqual(first, BuildStorage.GetBootstrapCache(Path.Combine(_root, "one"), "debian@13_arm64", cache));
		Assert.StartsWith(cache, first, StringComparison.Ordinal);
	}

	[Fact]
	public async Task MakeCompletesItsDraftAndFailurePreservesEditedInputAsync()
	{
		var fixture = this.CreateManifest("offline");
		var planning = ManifestFactory.Create(CreateContext(Path.Combine(_root, "input.container"), "--source:" + _root, "--output:delivery"), planning: true);
		var draft = this.CreateBuilder(new BuildRunner()).Plan(planning);
		var original = File.ReadAllBytes(draft);
		var failed = ManifestFactory.Create(CreateContext(draft));
		await Assert.ThrowsAsync<ContainerizationException>(() => this.CreateBuilder(new BuildRunner { FailExport = true }).BuildAsync(failed, CancellationToken.None));
		Assert.Equal(original, File.ReadAllBytes(draft));
		var manifest = ManifestFactory.Create(CreateContext(draft));
		var archive = await this.CreateBuilder(new BuildRunner()).BuildAsync(manifest, CancellationToken.None);
		Assert.Equal("complete", ContainerManifest.Read(draft)["stage"]);
		Assert.False(File.Exists(Path.Combine(manifest["output"], ".settings")));
		var unpacked = Path.Combine(_root, "draft-delivery");
		Files.Extract(archive, unpacked);
		Assert.Equal(File.ReadAllBytes(draft), File.ReadAllBytes(Path.Combine(unpacked, Path.GetFileName(draft))));
	}

	[Theory]
	[InlineData("podman", "offline")]
	[InlineData("podman", "online")]
	[InlineData("docker", "offline")]
	[InlineData("docker", "online")]
	public async Task InfrastructureImagesReuseOneCacheAcrossReleaseVersionsAsync(string engine, string mode)
	{
		var manifest = this.CreateManifest(mode);
		manifest["engine"] = engine;
		var runner = new BuildRunner();
		var first = await this.CreateBuilder(runner).BuildAsync(manifest, CancellationToken.None);
		var replay = ManifestFactory.Create(CreateContext(manifest.ManifestPath, "--version:2.0", "--output:second"));
		var second = await this.CreateBuilder(runner).BuildAsync(replay, CancellationToken.None);

		Assert.NotEqual(first, second);
		Assert.True(File.Exists(first));
		Assert.True(File.Exists(second));
		var cacheTag = "localhost/containerizer/cache/" + Files.HashText("docker.io/library/redis") + ":x64-" + _digest[7..];
		var tags = runner.Calls.Where(arguments => arguments[0] == "tag").Select(arguments => arguments[^1]).ToArray();
		Assert.Equal(2, tags.Count(tag => tag == cacheTag));
		Assert.All(tags, tag => Assert.True(tag == cacheTag || tag == "docker.io/library/redis:latest", tag));
		Assert.DoesNotContain(runner.Calls, arguments => arguments.Contains("prune") || arguments.Contains("--force") || arguments.Contains("-f"));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ExistingEngineAcceptsPortableOrCustomTargetsWithoutLoadingProfilesAtTheSiteAsync(bool constrained)
	{
		var manifest = this.CreateApplication("podman");
		var folder = Directory.CreateDirectory(Path.Combine(_root, ".containerizer", "distributions"));
		var profile = Path.Combine(folder.FullName, "special.profile");
		File.WriteAllText(profile, "versions=42,41\naliases=custom\nformat=rpm\nmanager=dnf\nimage=example.com/local:${version}\n[release]\nID=custom\nVERSION_ID=${version}.*\nVARIANT_ID=server\n");
		manifest["bootstrap"] = "existing";
		manifest["distribution"] = constrained ? "custom" : null;
		manifest["upstream"] = "debian@12";
		var runner = new BuildRunner();
		var archive = await this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken);
		File.Delete(profile);

		using var bundle = ContainerBundle.Open(archive);
		var plan = bundle.Plan;
		Assert.Equal("existing", plan.Bootstrap.Mode);
		Assert.Empty(plan.Bootstrap.Packages);
		Assert.Contains(runner.Calls, args => args.Contains("docker.io/library/debian:12"));
		Assert.DoesNotContain(runner.Calls, args => args.Contains("example.com/local:42"));
		Assert.DoesNotContain(plan.Files, file => file.Path.EndsWith(".profile", StringComparison.Ordinal));

		var release = new Dictionary<string, string> { ["ID"] = "custom", ["VERSION_ID"] = "42.4", ["VARIANT_ID"] = "server" };
		Assert.True(plan.MatchesDistribution(release));
		release["VARIANT_ID"] = "desktop";
		Assert.Equal(!constrained, plan.MatchesDistribution(release));
		Assert.Equal(constrained ? "dnf" : null, plan.Target?.Manager);
		Assert.Equal(constrained ? "special@42_x64" : null, plan.Bootstrap.Profile);
		Assert.Equal(constrained ? "example.com/local:42" : null, plan.Target?.Image);
	}

	[Theory]
	[InlineData("alinux@3", "Z")]
	[InlineData("alinux@4", "Z")]
	[InlineData("debian@13", null)]
	[InlineData("ubuntu@22.04", null)]
	[InlineData("ubuntu@26.04", null)]
	[InlineData("centos@10", "Z")]
	[InlineData("oracle@10", "Z")]
	[InlineData("amazon@2023", "Z")]
	[InlineData("tencentos@4", "Z")]
	[InlineData("openeuler@24.03", "Z")]
	[InlineData("anolis@8", "Z")]
	[InlineData("anolis@23", "Z")]
	[InlineData("fedora@45", "Z")]
	[InlineData(null, "Z")]
	public async Task ExistingEngineBundleSkipsCollectionAndUsesTargetMountLabelsAsync(string target, string label)
	{
		this.CreateManifest("offline");
		var input = Path.Combine(_root, "input.container");
		File.WriteAllText(Path.Combine(_root, "settings.txt"), "sample");
		var constraint = target == null ? "" : $"distribution={target}\nbootstrap=existing\n";
		File.WriteAllText(input, $"name=example\nversion=1.0\nsource=.\noutput=delivery\n{constraint}engine=podman\n[worker]\nimage=team/worker:dev\nhealth=[\"CMD\",\"true\"]\nfile!/app/settings.txt=./settings.txt\n");
		var manifest = ManifestFactory.Create(CreateContext(input));
		var runner = new BuildRunner();
		var archive = await this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken);
		var directory = Path.Combine(_root, "unpacked");
		Files.Extract(archive, directory);
		using var bundle = ContainerBundle.Open(directory);

		Assert.Equal(target, bundle.Plan.Distribution);
		Assert.Equal(target == null ? null : $"{target}_x64", bundle.Plan.Bootstrap.Profile);
		Assert.Equal("existing", bundle.Plan.Bootstrap.Mode);
		Assert.Empty(bundle.Plan.Bootstrap.Packages);
		Assert.False(Directory.Exists(Path.Combine(directory, "packages")));
		Assert.Equal(label, Assert.Single(Assert.Single(bundle.Plan.Services).Mounts).Selinux);
		Assert.Contains("bootstrap=existing", File.ReadAllText(Path.Combine(directory, "README.md")), StringComparison.Ordinal);
		Assert.DoesNotContain(runner.Calls, args => args[0] is "build" or "cp" or "pull");
	}

	private ContainerBundleBuilder CreateBuilder(BuildRunner runner, Action<CommandOutletContent> error = null) => new(runner, Path.Combine(_root, "cache"), Path.Combine(_root, "executor"), output: _ => { }, error: error);

	[Theory]
	[InlineData("podman")]
	[InlineData("docker")]
	public async Task ApplicationImagesAreRemovedAfterPublicationWithoutDeletingSharedImagesAsync(string engine)
	{
		var manifest = this.CreateApplication(engine);
		var runner = new BuildRunner { Published = () => File.Exists(manifest.ManifestPath) && File.Exists(Path.Combine(manifest["output"], manifest.ReleaseName + ".tar.gz")) };
		var archive = await this.CreateBuilder(runner).BuildAsync(manifest, CancellationToken.None);

		Assert.True(runner.FinalRemovedAfterPublication);
		Assert.Single(runner.FinalImages);
		Assert.Empty(runner.Images);
		Assert.Empty(runner.Containers);
		Assert.DoesNotContain(runner.Calls, arguments => arguments.Contains("prune") || arguments.Contains("--force") || arguments.Contains("-f"));
		Assert.All(runner.Calls.Where(arguments => arguments.Length > 1 && arguments[1] == "rm"), arguments => Assert.StartsWith(arguments[0] == "image" ? "localhost/containerizer-build-" : "containerizer-build-", arguments[^1], StringComparison.Ordinal));
		Assert.DoesNotContain(runner.Calls, arguments => arguments[0] == "tag" && arguments[^1].EndsWith("-base", StringComparison.Ordinal));
		Assert.Single(runner.Calls, arguments => (arguments[0] == "build" || arguments.Take(2).SequenceEqual(["buildx", "build"])) && arguments.Contains("final"));
		Assert.All(runner.Calls.Where(arguments => arguments[0] == "create"), arguments => Assert.Contains("/bin/true", arguments));
		Assert.All(runner.Calls.Where(arguments => arguments[0] == "cp"), arguments => Assert.EndsWith(":/etc/passwd", arguments[1], StringComparison.Ordinal));
		Assert.DoesNotContain("collect.sh", runner.Dockerfile);
		Assert.DoesNotContain("containerizer-config", runner.Dockerfile);
		Assert.Contains("COPY --from=installed / /", runner.Dockerfile);

		var unpacked = Path.Combine(_root, "application-delivery");
		Files.Extract(archive, unpacked);
		var node = Files.Load(Path.Combine(unpacked, "containerizer.json"), ProtocolJson.Default.ContainerBundlePlan);
		Assert.Equal(1, node.Schema);
		var application = Assert.Single(node.Services, service => service.Kind == "application");
		Assert.Empty(application.Mounts);
		Assert.DoesNotContain(node.Files, file => file.Path.StartsWith("config/application/", StringComparison.Ordinal));
		Assert.Contains("Services: application@1.0.0, redis@latest.", File.ReadAllText(Path.Combine(unpacked, "README.md")));
		Assert.Contains("服务：application@1.0.0、redis@latest。", File.ReadAllText(Path.Combine(unpacked, "README.zh-Hans.md")));
		Assert.Equal(BuildRunner.ApplicationId, application.Image.Id);
		Assert.StartsWith("containerizer/" + node.Project + "/application:", application.Image.Reference, StringComparison.Ordinal);
		Assert.DoesNotContain(application.Image.Reference, runner.FinalImages);
		Assert.Equal("test image archive", File.ReadAllText(Files.ResolveRelativePath(unpacked, application.Image.Archive)));
		Assert.Contains(runner.Calls, arguments => arguments.Contains("--output") && arguments[^1] == application.Image.Id);
		Assert.Contains(runner.Calls, arguments => arguments.Take(2).SequenceEqual(["image", "inspect"]) && arguments[^1] == application.Image.Id);
	}

	[Fact]
	public async Task ManagedIngressCanShareLogsWithAnEarlierInfrastructureServiceAsync()
	{
		var manifest = this.CreateApplication("podman");
		manifest.Components[1]["data!/logs"] = "nginx:access";
		manifest.Components.Add(new() { Name = "nginx", ["data!/var/log/site"] = "access" });
		var document = WebFixtures.CreateDocument(new WebFixtures.Site("api", ["http://0.0.0.0:80"]));
		WebFixtures.WritePackage(manifest.Components[0]["package"], "application", document, WebFixtures.Template(document));
		manifest.Normalize();

		var archive = await this.CreateBuilder(new BuildRunner()).BuildAsync(manifest, TestContext.Current.CancellationToken);
		using var bundle = ContainerBundle.Open(archive);
		var ingress = Assert.Single(bundle.Plan.Services, service => service.Kind == "ingress");
		var observer = Assert.Single(bundle.Plan.Services, service => service.Kind == "infrastructure");
		var writer = Assert.Single(ingress.Mounts, mount => mount.Shared);
		Assert.Equal("/var/log/site", writer.Target);
		Assert.Equal(writer.Source, Assert.Single(observer.Mounts, mount => mount.Shared).Source);
		Assert.Empty(observer.Dependencies);
		Assert.Equal(["application"], ingress.Dependencies);
		Assert.Contains(ingress.Mounts, mount => mount.Target == "/etc/nginx/containerizer/application.conf" && mount.ReadOnly);
	}

	[Theory]
	[InlineData("podman")]
	[InlineData("docker")]
	public async Task PackagedWebTemplateBecomesProtectedIngressConfigurationAsync(string engine)
	{
		var manifest = this.CreateApplication(engine);
		manifest.Components.Add(new() { Name = "nginx" });
		var document = WebFixtures.CreateDocument(new WebFixtures.Site("api", ["http://0.0.0.0:80"]));
		var configuration = WebFixtures.Template(document);
		WebFixtures.WritePackage(manifest.Components[0]["package"], "application", document, configuration);
		manifest.Normalize();
		var runner = new BuildRunner();
		var archive = await this.CreateBuilder(runner).BuildAsync(manifest, CancellationToken.None);
		var unpacked = Path.Combine(_root, "ingress-delivery");
		Files.Extract(archive, unpacked);
		var node = Files.Load(Path.Combine(unpacked, "containerizer.json"), ProtocolJson.Default.ContainerBundlePlan);
		Assert.Empty(node.Services.Single(service => service.Kind == "application").Mounts);
		var mount = Assert.Single(node.Services.Single(service => service.Id == "nginx").Mounts, item => item.Target == "/etc/nginx/containerizer/application.conf");
		Assert.Equal("/etc/nginx/containerizer/application.conf", mount.Target);
		Assert.Equal("server { listen 8080; location / { proxy_pass http://application:8069; } }", File.ReadAllText(Files.ResolveRelativePath(unpacked, mount.Source)));
		Assert.DoesNotContain(runner.Calls, arguments => arguments[0] == "cp" && !arguments[1].EndsWith("/etc/passwd", StringComparison.Ordinal));
		Assert.Empty(runner.Images);
		Assert.Empty(runner.Containers);
	}

	[Theory]
	[InlineData("podman")]
	[InlineData("docker")]
	public async Task FailedContainerCreationCleansThePartiallyCreatedContainerAndImageAsync(string engine)
	{
		var manifest = this.CreateApplication(engine);
		var runner = new BuildRunner { FailCreate = true };
		var exception = await Assert.ThrowsAsync<ContainerizationException>(() => this.CreateBuilder(runner).BuildAsync(manifest, CancellationToken.None));
		Assert.Contains("create failed", exception.Message);
		Assert.Empty(runner.Images);
		Assert.Empty(runner.Containers);
		Assert.False(File.Exists(manifest.ManifestPath));
		Assert.False(Directory.Exists(runner.Workspace));
	}

	[Theory]
	[InlineData("podman")]
	[InlineData("docker")]
	public async Task CancellationDuringApplicationExportStillCleansResourcesAsync(string engine)
	{
		var manifest = this.CreateApplication(engine);
		using var cancellation = new CancellationTokenSource();
		var runner = new BuildRunner { CancelExport = true, Cancellation = cancellation };
		await Assert.ThrowsAsync<OperationCanceledException>(() => this.CreateBuilder(runner).BuildAsync(manifest, cancellation.Token));
		Assert.True(cancellation.IsCancellationRequested);
		Assert.Empty(runner.Images);
		Assert.Empty(runner.Containers);
		Assert.False(runner.CleanupWasCancelled);
		Assert.False(File.Exists(manifest.ManifestPath));
	}

	[Theory]
	[InlineData("podman")]
	[InlineData("docker")]
	public async Task InUseImageCleanupWarnsWithoutInvalidatingThePublishedDeliveryAsync(string engine)
	{
		var manifest = this.CreateApplication(engine);
		var runner = new BuildRunner { FailCleanup = true };
		using var errors = new StringWriter();

		var archive = await this.CreateBuilder(runner, content => errors.WriteLine(CommandOutletContent.GetFullText(content))).BuildAsync(manifest, CancellationToken.None);
		Assert.True(File.Exists(archive));
		Assert.True(File.Exists(manifest.ManifestPath));
		Assert.Equal("[redis]\r\ntag=latest\r\n", File.ReadAllText(Path.Combine(manifest["output"], ".settings")));
		Assert.Contains(Assert.Single(runner.FinalImages), errors.ToString());
		Assert.Contains("image is in use", errors.ToString());
		Assert.Contains(engine, errors.ToString());
		Assert.Single(runner.Images);
		Assert.Empty(runner.Containers);
		Assert.False(Directory.Exists(runner.Workspace));
	}

	[Theory]
	[InlineData("podman")]
	[InlineData("docker")]
	public async Task PublicationFailureCleansApplicationImagesAndKeepsHistoricalArtifactsAsync(string engine)
	{
		var manifest = this.CreateApplication(engine);
		Directory.CreateDirectory(Path.Combine(manifest["output"], ".settings"));
		var previous = Path.Combine(manifest["output"], "previous.tar.gz");
		File.WriteAllText(previous, "preserve");
		var runner = new BuildRunner();
		var exception = await Record.ExceptionAsync(() => this.CreateBuilder(runner).BuildAsync(manifest, CancellationToken.None));
		Assert.True(exception is IOException or UnauthorizedAccessException);
		Assert.Empty(runner.Images);
		Assert.Empty(runner.Containers);
		Assert.False(File.Exists(manifest.ManifestPath));
		Assert.Equal("preserve", File.ReadAllText(previous));
	}

	[Fact]
	public async Task BootstrapContainerCreationFailureCleansItsBuildResourcesAsync()
	{
		var manifest = this.CreateManifest("offline");
		Directory.Delete(Path.Combine(_root, ".containerizer"), true);
		var runner = new BuildRunner { FailCreate = true };
		var exception = await Assert.ThrowsAsync<ContainerizationException>(() => this.CreateBuilder(runner).BuildAsync(manifest, CancellationToken.None));
		Assert.Contains("create failed", exception.Message);
		Assert.Empty(runner.Images);
		Assert.Empty(runner.Containers);
	}

	[Fact]
	public async Task ChangedPackageContentsWithTheSameVersionAlwaysRebuildTheApplicationAsync()
	{
		var runner = new BuildRunner();
		var first = this.CreateApplication("podman", "first payload");
		first["output"] = Path.Combine(_root, "first");
		await this.CreateBuilder(runner).BuildAsync(first, TestContext.Current.CancellationToken);
		var second = this.CreateApplication("podman", "revised payload");
		second["output"] = Path.Combine(_root, "second");
		await this.CreateBuilder(runner).BuildAsync(second, TestContext.Current.CancellationToken);

		Assert.Equal(first["version"], second["version"]);
		Assert.Equal(2, runner.PackageHashes.Count);
		Assert.NotEqual(runner.PackageHashes[0], runner.PackageHashes[1]);
		Assert.Equal(Files.Hash(second.Components[0]["package"]), runner.PackageHashes[1]);
		Assert.Equal(2, runner.FinalImages.Count);
		Assert.Single(runner.Calls, arguments => arguments[0] == "build" && !arguments.Contains("final"));
		Assert.Empty(runner.Images);
		Assert.Empty(runner.Containers);
	}

	private ContainerManifest CreateApplication(string engine, string payload = "application payload")
	{
		var manifest = this.CreateManifest("offline");
		manifest["engine"] = engine;
		var path = Path.Combine(_root, "application.tar.gz");

		using(var output = File.Create(path))
		using(var gzip = new GZipStream(output, CompressionLevel.Optimal))
		using(var writer = new TarWriter(gzip))
		{
			writer.WriteEntry(new PaxGlobalExtendedAttributesTarEntry(new Dictionary<string, string> { ["PackageName"] = "application", ["Architecture"] = "x64", ["Version"] = "1.0.0", ["InstallPath"] = "/opt/application" }));
			using var service = new MemoryStream(Encoding.UTF8.GetBytes("[Service]\nWorkingDirectory=/opt/application\nExecStart=/opt/application/application\n"));
			writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "application.service") { DataStream = service });
			using var bindings = new MemoryStream(new BindingDocument().Serialize());
			writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, ".bindings") { DataStream = bindings });
			using var application = new MemoryStream("""{"version":1,"service":"application.service","directory":".","command":["/opt/application/application"]}"""u8.ToArray());
			writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, ".application") { DataStream = application });
			using var contents = new MemoryStream(Encoding.UTF8.GetBytes("#!/bin/sh\n# " + payload + "\nexit 0\n"));
			writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "application") { DataStream = contents });
		}

		File.WriteAllText(path[..^7] + ".sh", "#!/bin/sh\nexit 0\n");
		manifest.Components.Insert(0, new() { Name = "application", ["package"] = path });
		return manifest;
	}
	private ContainerManifest CreateManifest(string mode)
	{
		var header = new byte[20];
		header[0] = 0x7f;
		header[1] = (byte)'E';
		header[2] = (byte)'L';
		header[3] = (byte)'F';
		header[4] = 2;
		header[5] = 1;
		header[18] = 62;

		File.WriteAllBytes(Path.Combine(_root, "executor"), header);

		var input = Path.Combine(_root, "input.container");
		File.WriteAllText(input, "name=example\r\nversion=1.0\r\ndistribution=debian\r\nengine=podman\r\nimaging=" + mode + "\r\nbootstrap=" + mode + "\r\n[redis]\r\nenvironment!LITERAL=literal \\${NOT_A_VARIABLE} \\${NOT_A_VARIABLE}\r\n");

		var imported = Path.Combine(_root, ".containerizer", "bootstrap", "debian@13_x64");
		Directory.CreateDirectory(Path.Combine(imported, "packages"));
		var package = Path.Combine(imported, "packages", "engine.deb");
		File.WriteAllText(package, "test package");
		var compose = Path.Combine(imported, "packages", "plugin.deb");
		File.WriteAllText(compose, "test plugin");
		File.WriteAllText(Path.Combine(imported, "packages", "metadata.tsv"), "fixture metadata");

		Files.Save(Path.Combine(imported, "bootstrap.lock.json"), new BootstrapPlan
		{
			Profile = "debian@13_x64",
			EngineVersion = "test",
			ComposeVersion = "test",
			Metadata = "packages/metadata.tsv",
			Packages =
			[
				new() { Name = "docker-ce", Version = "test", Architecture = "amd64", Url = "https://example.com/engine.deb", Path = "packages/engine.deb", Hash = Files.Hash(package), Length = new FileInfo(package).Length },
				new() { Name = "docker-compose-plugin", Version = "test", Architecture = "amd64", Url = "https://example.com/plugin.deb", Path = "packages/plugin.deb", Hash = Files.Hash(compose), Length = new FileInfo(compose).Length },
			],
		}, ProtocolJson.Default.BootstrapPlan);

		var result = ManifestFactory.Create(CreateContext("redis", "--name:example", "--version:1.0", "--distribution:debian", "--engine:podman", "--imaging:" + mode, "--bootstrap:" + mode, "--source:" + _root, "--output:delivery"));
		result.Components[0]["environment!LITERAL"] = "literal \\${NOT_A_VARIABLE} \\${NOT_A_VARIABLE}";
		return result;
	}

	private static CommandContext CreateContext(params string[] arguments) => new(new CommandExecutor(), CommandLine.Parse(Utility.FormatCommand("containerize", arguments.Select(argument => argument.Replace('\\', '/')).ToArray()))[0], new ContainerizeCommand(), null);

	private sealed class BuildRunner : IProcessRunner
	{
		public Task<int> StreamAsync(string executable, IReadOnlyList<string> arguments, string directory, CancellationToken cancellation) => throw new InvalidOperationException("Unexpected streaming process call.");
		public static readonly string ApplicationId = "sha256:" + new string('c', 64);
		public static readonly string WorkerId = "sha256:" + new string('d', 64);
		public string Workspace { get; private set; }
		public bool FailExport { get; set; }
		public bool CancelExport { get; set; }
		public bool OmitMetadata { get; set; }
		public string ImageUser { get; init; }
		public Func<bool, ProcessResult> Probe { get; set; }
		public Func<bool, ProcessResult> FrameworkProbe { get; set; }
		public ProcessResult PythonCheck { get; init; }
		public List<string> RuntimeRecipes { get; } = [];
		public Action<string> ExportFilesystem { get; init; }
		public bool RegistryImage { get; init; }
		public string[] ImageHealth { get; init; }
		public string ImageFailure { get; init; }
		public bool FailCreate { get; set; }
		public bool FailCleanup { get; set; }
		public bool CleanupWasCancelled { get; private set; }
		public bool FinalRemovedAfterPublication { get; private set; }
		public Func<bool> Published { get; set; }
		public CancellationTokenSource Cancellation { get; set; }
		public List<string[]> Calls { get; } = [];
		public Action Connecting { get; init; }
		public List<string> PackageHashes { get; } = [];
		public List<string> ScriptHashes { get; } = [];
		public string Dockerfile { get; private set; }
		public HashSet<string> Images { get; } = [];
		public HashSet<string> FinalImages { get; } = [];
		public HashSet<string> Containers { get; } = [];

		public Task<ProcessResult> RunAsync(string executable, IReadOnlyList<string> arguments, string directory, CancellationToken cancellation, int timeoutSeconds = 900)
		{
			if(this.Calls.Count == 0)
				this.Connecting?.Invoke();

			this.Calls.Add(arguments.ToArray());
			if(arguments[0] == "manifest" && arguments[1] == "inspect")
				return Task.FromResult(new ProcessResult(0, JsonSerializer.Serialize(new { digest = _digest }), ""));

			if(arguments[0] == "build" || arguments.Take(2).SequenceEqual(["buildx", "build"]))
			{
				this.Dockerfile = File.ReadAllText(Path.Combine(directory, "Dockerfile"));
				if(arguments.Contains("final"))
					this.Workspace = Directory.GetParent(directory).Parent.FullName;
				else if(!arguments.Contains("installed"))
					this.RuntimeRecipes.Add(this.Dockerfile);
				var tag = arguments[Array.IndexOf(arguments.ToArray(), "-t") + 1];
				this.Images.Add(tag);

				if(arguments.Contains("final"))
				{
					this.FinalImages.Add(tag);
					var package = Directory.EnumerateFiles(Path.Combine(directory, "input")).Single(path => !path.EndsWith(".sh", StringComparison.Ordinal));
					this.PackageHashes.Add(Files.Hash(package));

					if(package.EndsWith(".tar.gz", StringComparison.Ordinal))
						this.ScriptHashes.Add(Files.Hash(package[..^7] + ".sh"));
				}
			}

			if(arguments[0] == "run" && this.Probe != null)
			{
				this.Containers.Add(arguments[Array.IndexOf(arguments.ToArray(), "--name") + 1]);
				var image = arguments[Array.IndexOf(arguments.ToArray(), "--entrypoint") + 2];

				if(arguments.Contains("/bin/cat"))
				{
					if(this.FrameworkProbe != null)
						return Task.FromResult(this.FrameworkProbe(this.FinalImages.Contains(image)));

					var version = arguments[^1].Split('/')[^2];
					return Task.FromResult(new ProcessResult(0, JsonSerializer.Serialize(new
					{
						runtimeOptions = new { framework = new { name = "Microsoft.NETCore.App", version } },
					}), ""));
				}

				return Task.FromResult(arguments.Contains("-c") && this.PythonCheck != null ?
					this.PythonCheck : this.Probe(this.FinalImages.Contains(image)));
			}

			if(arguments[0] == "create")
			{
				var name = arguments[Array.IndexOf(arguments.ToArray(), "--name") + 1];
				this.Containers.Add(name);
				return Task.FromResult(this.FailCreate ? new ProcessResult(125, "", "create failed") : new ProcessResult(0, name, ""));
			}

			if(arguments[0] == "export")
			{
				var path = arguments[Array.IndexOf(arguments.ToArray(), "--output") + 1];
				if(Path.GetFileName(path) == "filesystem.tar" && this.ExportFilesystem != null)
					this.ExportFilesystem(path);
				else
					File.WriteAllText(path, "public runtime files");
			}

			if(arguments[0] == "cp")
			{
				if(arguments[1].EndsWith("/etc/passwd", StringComparison.Ordinal))
					File.WriteAllText(arguments[^1], "redis:x:999:999::/home/redis:/bin/sh\n");
				else if(arguments[1].EndsWith("/etc/group", StringComparison.Ordinal))
					File.WriteAllText(arguments[^1], "redis:x:999:\nstorage:x:200:\n");
			}

			if(arguments[0] is "image" or "container")
			{
				if(arguments[1] == "rm")
				{
					this.CleanupWasCancelled |= cancellation.IsCancellationRequested;
					var name = arguments[^1];

					if(arguments[0] == "image" && this.FinalImages.Contains(name))
					{
						this.FinalRemovedAfterPublication = this.Published?.Invoke() == true;
						if(this.FailCleanup)
							return Task.FromResult(new ProcessResult(1, "", "image is in use"));
					}

					var removed = (arguments[0] == "image" ? this.Images : this.Containers).Remove(name);
					return Task.FromResult(new ProcessResult(removed ? 0 : 1, "", removed ? "" : "not found"));
				}

				if(arguments[1] == "ls")
				{
					var name = arguments[^1].Split('=', 2)[1];
					return Task.FromResult(new ProcessResult(0, (arguments[0] == "image" ? this.Images : this.Containers).Contains(name) ? "retained-resource-id" : "", ""));
				}

				if(arguments[1] == "inspect")
				{
					if(arguments[^1] == "team/worker:dev" || arguments[^1] == "docker.io/team/worker@" + _digest || arguments[^1] == WorkerId)
					{
						if(this.ImageFailure == "missing-id")
							return Task.FromResult(new ProcessResult(1, "", "missing"));

						var health = this.ImageHealth == null ? null : new { Test = this.ImageHealth };
						var image = new
						{
							Id = this.ImageFailure == "wrong-id" ? _digest : WorkerId,
							Os = "linux",
							Architecture = this.ImageFailure == "wrong-platform" ? "arm64" : "amd64",
							Digest = this.RegistryImage ? _digest : null,
							RepoDigests = this.RegistryImage ? new[] { "docker.io/team/worker@" + _digest } : [],
							Config = new { User = "12001", Healthcheck = executable == "docker" ? health : null },
							Healthcheck = executable == "podman" ? health : null,
						};

						return Task.FromResult(new ProcessResult(0, JsonSerializer.Serialize(new[] { image }), ""));
					}

					var application = this.FinalImages.Contains(arguments[^1]) || arguments[^1] == ApplicationId;
					var user = application ? this.ImageUser ?? this.Dockerfile.Split('\n').LastOrDefault(line => line.StartsWith("USER ", StringComparison.Ordinal))?[5..].Trim() : "root";
					var repository = arguments[^1].StartsWith("docker.io/rockylinux/rockylinux", StringComparison.Ordinal) ? "docker.io/rockylinux/rockylinux" : arguments[^1].StartsWith("docker.io/library/debian", StringComparison.Ordinal) ? "docker.io/library/debian" : arguments[^1].StartsWith("docker.io/library/nginx", StringComparison.Ordinal) ? "docker.io/library/nginx" : "docker.io/library/redis";
					return Task.FromResult(new ProcessResult(0, JsonSerializer.Serialize(new[] { new { Id = application ? ApplicationId : "sha256:" + new string('b', 64), Os = "linux", Architecture = "amd64", Digest = _digest, RepoDigests = new[] { repository + "@" + _digest }, Config = new { User = user }, Created = this.OmitMetadata ? null : "2026-09-15T13:30:05.4441212+08:00", Size = this.OmitMetadata ? (long?)null : 123456 } }), ""));
				}
			}

			if(arguments[0] == "save" || arguments.Take(2).SequenceEqual(["image", "save"]))
			{
				var path = arguments[Array.IndexOf(arguments.ToArray(), "--output") + 1];
				this.Workspace = Directory.GetParent(Path.GetDirectoryName(path)).Parent.FullName;

				if(this.CancelExport)
				{
					this.Cancellation?.Cancel();
					throw new OperationCanceledException();
				}

				if(this.FailExport)
					return Task.FromResult(new ProcessResult(125, "", "export failed"));

				File.WriteAllText(path, "test image archive");
			}

			return Task.FromResult(new ProcessResult(0, "", ""));
		}
	}
}
