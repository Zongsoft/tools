using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class ContainerBundleBuilderTest
{
	[Theory]
	[InlineData("podman")]
	[InlineData("docker")]
	public async Task NativeLibrariesAreVerifiedOnEveryBuildAndSeparateTheCacheAsync(string engine)
	{
		var manifest = this.CreateNativeApplication(engine);
		var runner = new BuildRunner { ExportFilesystem = path => ExportNative(path) };
		var builder = this.CreateBuilder(runner);
		var archive = await builder.BuildAsync(manifest, TestContext.Current.CancellationToken);
		var completed = ContainerManifest.Read(manifest.ManifestPath).Components[0];

		Assert.Equal("zlib", completed["libraries"]);
		Assert.Null(completed["runtime"]);
		Assert.Null(completed["runtime-id"]);
		Assert.Equal("", ReadImageCheck(runner)[9]);
		Assert.Contains("libstdc++6 zlib1g", Assert.Single(runner.RuntimeRecipes));

		using(var bundle = ContainerBundle.Open(archive))
			Assert.Null(Assert.Single(bundle.Plan.Services, service => service.Kind == "application").Package.Runtime);

		var replay = ManifestFactory.Create(CreateContext(manifest.ManifestPath, "--output:replay"));
		await builder.BuildAsync(replay, TestContext.Current.CancellationToken);
		Assert.Single(runner.RuntimeRecipes);

		var changed = ManifestFactory.Create(CreateContext(manifest.ManifestPath, "--output:changed"));
		changed.Components[0].Values.Remove("libraries");
		await builder.BuildAsync(changed, TestContext.Current.CancellationToken);

		Assert.Equal(2, runner.RuntimeRecipes.Count);
		Assert.DoesNotContain("zlib1g", runner.RuntimeRecipes[1]);
		Assert.Equal(3, runner.Calls.Count(args => args[0] == "export" && args.Any(arg => arg.EndsWith("filesystem.tar", StringComparison.Ordinal))));
		Assert.DoesNotContain(runner.Calls, args => args[0] == "run" && args.Contains("/opt/application/application"));
		Assert.Empty(runner.Containers);
		Assert.Empty(runner.Images);
	}

	[Theory]
	[InlineData("loader", "ld-linux")]
	[InlineData("library", "libstdc++.so.6")]
	[InlineData("abi", "GLIBCXX_3.4.32")]
	[InlineData("explicit", "libz.so.1")]
	public async Task NativeLibraryFailurePreventsPublicationAndCleansTemporaryResourcesAsync(string scenario, string expected)
	{
		var manifest = this.CreateNativeApplication("podman");
		var runner = new BuildRunner { ExportFilesystem = path => ExportNative(path, scenario) };
		var error = await Assert.ThrowsAsync<ContainerizationException>(() =>
			this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken));

		Assert.Equal(2, error.Code);
		Assert.Contains(expected, error.Message);
		Assert.False(File.Exists(manifest.ManifestPath));
		Assert.False(File.Exists(Path.Combine(manifest["output"], manifest.ReleaseName + ".tar.gz")));
		Assert.Empty(runner.Containers);
		Assert.Empty(runner.Images);
	}

	[Theory]
	[InlineData(false, false)]
	[InlineData(true, false)]
	[InlineData(true, true)]
	public async Task StaticEntrypointExportsFilesystemOnlyForExplicitLibrariesAsync(bool pie, bool libraries)
	{
		var entry = ElfFixtures.Create(pie: pie);
		var manifest = this.CreateNativeApplication("podman", entry);
		if(!libraries)
			manifest.Components[0].Values.Remove("libraries");

		var runner = new BuildRunner
		{
			ExportFilesystem = path => ElfFixtures.Export(path, new Dictionary<string, byte[]>
			{
				["opt/application/application"] = entry,
				["lib64/libz.so.1"] = ElfFixtures.Create(),
			}),
		};

		await this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken);
		Assert.Equal(libraries ? 1 : 0, runner.Calls.Count(args => args[0] == "export" && args.Any(arg => arg.EndsWith("filesystem.tar", StringComparison.Ordinal))));
		Assert.Equal("/opt/application/application", ReadImageCheck(runner)[4]);
		Assert.Empty(runner.Containers);
	}

	private ContainerManifest CreateNativeApplication(string engine, byte[] entry = null)
	{
		var manifest = this.CreateApplication(engine);
		var component = manifest.Components[0];
		component["libraries"] = "zlib;ZLIB";
		PackageFixtures.Write(component["package"], "application", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["application.service"] = "[Service]\nWorkingDirectory=/opt/application\nExecStart=/opt/application/application\n",
		}, binaries: new() { ["application"] = entry ?? NativeExecutable() });
		manifest.Normalize();
		return manifest;
	}

	private static byte[] NativeExecutable() => ElfFixtures.Create("libstdc++.so.6", requires: "GLIBCXX_3.4.32", loader: "/lib64/ld-linux-x86-64.so.2");

	private static void ExportNative(string path, string scenario = null)
	{
		var files = new Dictionary<string, byte[]> { ["opt/application/application"] = NativeExecutable() };

		if(scenario != "loader")
			files["lib64/ld-linux-x86-64.so.2"] = ElfFixtures.Create();
		if(scenario != "library")
			files["lib64/libstdc++.so.6"] = ElfFixtures.Create(provides: scenario == "abi" ? "GLIBCXX_3.4.28" : "GLIBCXX_3.4.32");
		if(scenario != "explicit")
			files["lib64/libz.so.1"] = ElfFixtures.Create();

		ElfFixtures.Export(path, files);
	}
}
