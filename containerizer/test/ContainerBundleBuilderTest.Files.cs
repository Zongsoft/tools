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
	[InlineData("podman", "api.tar.gz", "*")]
	[InlineData("docker", "api.deb", "config")]
	[InlineData("podman", "api.rpm", "config")]
	public async Task PackageFilesAreReadOnlyReleaseAssetsAndReplayIndependentlyOfTheImageAsync(string engine, string package, string writable)
	{
		const string ROOT = "/opt/zongsoft/server/api";
		this.CreateManifest("offline");
		var path = PackageFixtures.Write(Path.Combine(_root, package), "api", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["api.service"] = $"[Service]\nWorkingDirectory={ROOT}/bin\nExecStart={ROOT}/bin/api\n",
			["bin/api"] = "#!/bin/sh\nexit 0\n",
			["config/site.json"] = "packaged",
		}, installPath: ROOT);
		var original = Files.Hash(path);
		var relative = Path.Combine("${tenant}", "site.txt");
		var expression = OperatingSystem.IsWindows() ? @"\${tenant}\\${asset}" : @"\${tenant}/${asset}";
		var external = Path.Combine(_root, relative);
		Directory.CreateDirectory(Path.GetDirectoryName(external));
		File.WriteAllText(Path.Combine(_root, ".env"), "asset=site.txt\r\n");
		File.WriteAllText(external, "external ${literal}\r\n");
		var input = Path.Combine(_root, "input.container");
		File.WriteAllText(input, $"""
			name=example
			version=1.0
			source=.
			output=delivery
			engine={engine}
			[gateway]
			package={package}
			writable={writable}
			file!config/site.json={expression}
			file!/etc/example/site.txt={expression}
			""");
		var runner = new BuildRunner();
		var builder = this.CreateBuilder(runner);
		var draft = builder.Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		var manifest = ManifestFactory.Create(CreateContext(draft), make: true);
		var archive = await builder.BuildAsync(manifest, TestContext.Current.CancellationToken);
		var completed = Assert.Single(ContainerManifest.Read(manifest.ManifestPath).Components);

		Assert.Equal(relative, completed["file!config/site.json"]);
		var replanned = builder.Plan(ManifestFactory.Create(CreateContext(manifest.ManifestPath, "--output:replan"), planning: true));
		var replaySource = ManifestFactory.Create(CreateContext(replanned), make: true);
		Assert.Equal(relative, Assert.Single(replaySource.Components)["file!config/site.json"]);
		Assert.Equal(original, Files.Hash(path));
		Assert.DoesNotContain("site.txt", runner.Dockerfile);

		using var first = ContainerBundle.Open(archive);
		var app = Assert.Single(first.Plan.Services);
		Assert.Equal(original, app.Package.Hash);
		Assert.Equal("12001:12001", app.User);
		Assert.Equal([ROOT + "/config/site.json", "/etc/example/site.txt"], app.Mounts.Select(mount => mount.Target));

		using var compose = JsonDocument.Parse(File.ReadAllText(Path.Combine(first.Directory, "compose.yaml")));
		var volumes = compose.RootElement.GetProperty("services").GetProperty("gateway").GetProperty("volumes");
		Assert.Equal(2, volumes.GetArrayLength());

		foreach(var mount in app.Mounts)
		{
			Assert.True(mount.Owned && mount.ReadOnly && mount.IsConfiguration);
			Assert.Equal($"config/gateway/{Files.HashText(mount.Target)[..16]}/site.txt", mount.Source);
			Assert.Equal("external ${literal}\r\n", File.ReadAllText(Path.Combine(first.Directory, mount.Source)));
			var volume = Assert.Single(volumes.EnumerateArray(), item => item.GetProperty("target").GetString() == mount.Target);
			Assert.Equal("bind", volume.GetProperty("type").GetString());
			Assert.Equal("./" + mount.Source, volume.GetProperty("source").GetString());
			Assert.True(volume.GetProperty("read_only").GetBoolean());
			Assert.False(volume.GetProperty("bind").GetProperty("create_host_path").GetBoolean());
			Assert.Equal("Z", volume.GetProperty("bind").GetProperty("selinux").GetString());
		}

		File.WriteAllBytes(external, [0, 1, 254, 255]);
		var replay = ManifestFactory.Create(CreateContext(manifest.ManifestPath, "--output:replay"), make: true);
		var updated = await builder.BuildAsync(replay, TestContext.Current.CancellationToken);
		File.Delete(external);

		using var next = ContainerBundle.Open(updated);
		var service = Assert.Single(next.Plan.Services);
		Assert.Equal(app.Image.Id, service.Image.Id);
		Assert.Equal(original, service.Package.Hash);
		Assert.NotEqual(app.ConfigurationHash, service.ConfigurationHash);
		Assert.Single(runner.RuntimeRecipes);
		Assert.Equal([original, original], runner.PackageHashes);

		var asset = Path.Combine(next.Directory, service.Mounts[0].Source);
		Assert.Equal(new byte[] { 0, 1, 254, 255 }, File.ReadAllBytes(asset));
		File.WriteAllBytes(asset, [0, 1, 254, 253]);
		Assert.Equal(4, Assert.Throws<ContainerizationException>(() => ContainerBundle.Open(next.Directory)).Code);
	}
}
