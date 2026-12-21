using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class ContainerBundleBuilderTest
{
	[Theory]
	[InlineData(false, false)]
	[InlineData(true, false)]
	[InlineData(false, true)]
	[InlineData(true, true)]
	public async Task PackageSnapshotRejectsChangedInputsBeforeConnectingAsync(bool script, bool remove)
	{
		var manifest = this.CreateApplication("podman");
		manifest.Normalize();
		var path = manifest.Components[0]["package"];
		var input = script ? path[..^7] + ".sh" : path;
		var timestamp = File.GetLastWriteTimeUtc(input);

		if(remove)
			File.Delete(input);
		else if(script)
			File.WriteAllText(input, "#!/bin/sh\nexit 1\n");
		else
			this.CreateApplication("podman", "replacement payload");

		if(!remove)
			File.SetLastWriteTimeUtc(input, timestamp);

		var runner = new BuildRunner();
		var error = await Assert.ThrowsAsync<ContainerizationException>(() => this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken));
		Assert.Equal(2, error.Code);
		Assert.Contains(Path.GetFileName(input), error.Message);
		Assert.Empty(runner.Calls);
		Assert.False(File.Exists(manifest.ManifestPath));
	}

	[Fact]
	public async Task PackageSnapshotSurvivesSourceRemovalForSharedPackageAsync()
	{
		var manifest = this.CreateApplication("podman");
		var path = manifest.Components[0]["package"];
		var script = path[..^7] + ".sh";
		var hash = Files.Hash(path);
		var scriptHash = Files.Hash(script);
		manifest.Components.Add(new() { Name = "node", ["package"] = path });
		manifest.Normalize();

		var runner = new BuildRunner
		{
			Connecting = () =>
			{
				File.Delete(path);
				File.Delete(script);
			}
		};

		var archive = await this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken);
		Assert.Equal([hash, hash], runner.PackageHashes);
		Assert.Equal([scriptHash, scriptHash], runner.ScriptHashes);

		using var bundle = ContainerBundle.Open(archive);
		Assert.Equal([hash, hash], bundle.Plan.Services.Where(service => service.Package != null).Select(service => service.Package.Hash));
		Assert.DoesNotContain(bundle.Plan.Files, file => file.Path.StartsWith("input/", StringComparison.Ordinal));
		Assert.False(Directory.Exists(runner.Workspace));
	}

	[Theory]
	[InlineData("tar.gz")]
	[InlineData("deb")]
	[InlineData("rpm")]
	public async Task PackageSnapshotSuppliesWebFilesImageAndBundleHashAsync(string format)
	{
		var manifest = this.CreateManifest("offline");
		var path = Path.Combine(_root, "application." + format);
		var document = WebFixtures.CreateDocument(new WebFixtures.Site("api", ["http://0.0.0.0:80"]));
		var marker = "{{zongsoft:file:" + Convert.ToBase64String("./site.pem"u8) + "}}";
		var template = WebFixtures.Template(document) + $"ssl_certificate \"{marker}\";\n";
		WebFixtures.WritePackage(path, "application", document, template, new() { ["site.pem"] = "original" });
		manifest.Components.Insert(0, new() { Name = "application", ["package"] = path });
		manifest.Normalize();

		var hash = Files.Hash(path);
		var script = format == "tar.gz" ? path[..^7] + ".sh" : null;
		var scriptHash = script == null ? null : Files.Hash(script);
		var runner = new BuildRunner
		{
			Connecting = () =>
			{
				WebFixtures.WritePackage(path, "application", document, template, new() { ["site.pem"] = "replaced" });

				if(script != null)
					File.WriteAllText(script, "#!/bin/sh\nexit 1\n");
			}
		};

		var archive = await this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken);
		Assert.NotEqual(hash, Files.Hash(path));
		Assert.Equal(hash, Assert.Single(runner.PackageHashes));

		if(script != null)
			Assert.Equal(scriptHash, Assert.Single(runner.ScriptHashes));

		var unpacked = Path.Combine(_root, "delivery-check");
		Files.Extract(archive, unpacked);
		var plan = Files.Load(Path.Combine(unpacked, ContainerBundlePlan.FileName), ProtocolJson.Default.ContainerBundlePlan);
		Assert.Equal(hash, plan.Services.Single(service => service.Id == "application").Package.Hash);
		var mount = Assert.Single(plan.Services.Single(service => service.Id == "nginx").Mounts, item => item.Target.EndsWith("/site.pem", StringComparison.Ordinal));
		Assert.Equal("original", File.ReadAllText(Files.ResolveRelativePath(unpacked, mount.Source)));
		Assert.Contains("package=application." + format, File.ReadAllLines(manifest.ManifestPath));
		Assert.False(Directory.Exists(runner.Workspace));
	}
}
