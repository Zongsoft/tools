using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace Zongsoft.Tools.Packager.Tests;

partial class PackageCommandTest
{
	[Theory]
	[InlineData("tar", "dotnet", "dotnet exec ./bin/worker.DLL")]
	[InlineData("deb", "aspnet", "dotnet bin/worker.DLL")]
	[InlineData("rpm", "aspnetcore", "./bin/worker")]
	public async Task FrameworkSettingsRejectTheDevelopmentConfigurationBesideTheAssemblyAsync(string format, string runtime, string command)
	{
		using var directory = new MigrationTestDirectory();
		WriteAppHost(directory, "host", "worker.dll");
		directory.Write("worker.dll", "assembly");
		directory.Write("development.json", """{"runtimeOptions":{"rollForward":"Disable"}}""");
		directory.Write("requirements.json", runtime == "dotnet" ?
			"""{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.3"}}}""" : FRAMEWORK_REQUIREMENTS);
		var assembly = command.StartsWith("./", StringComparison.Ordinal) ? "worker.dll" : "worker.DLL";
		var error = await Assert.ThrowsAsync<InvalidDataException>(() => PackDaemonAsync(format, directory,
			"--architecture:x64", "--runtime:" + runtime, "--daemon-command:" + command, "host:bin/worker", "worker.dll:bin/" + assembly,
			"requirements.json:bin/worker.runtimeconfig.json", "development.json:bin/worker.runtimeconfig.dev.json"));

		Assert.Contains("/opt/zongsoft/server/bin/worker.runtimeconfig.dev.json", error.Message);
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
	}

	[Theory]
	[InlineData("tar", null)]
	[InlineData("deb", "provided")]
	[InlineData("rpm", "aspnet")]
	public async Task FrameworkSettingsKeepUnselectedDevelopmentConfigurationsAsync(string format, string runtime)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("example.dll", "assembly");
		directory.Write("example.runtimeconfig.json", FRAMEWORK_REQUIREMENTS);
		directory.Write("settings.json", "ordinary payload");
		string[] options = runtime == null ? [] : ["--runtime:" + runtime];
		var target = runtime == "aspnet" ? "docs/example.runtimeconfig.dev.json" : "example.runtimeconfig.dev.json";
		var path = await PackDaemonAsync(format, directory, [.. options, "example.dll", "example.runtimeconfig.json", "settings.json:" + target]);
		var file = Assert.Single(PackageArtifactTest.ReadArchive(path, format), item => item.Name.EndsWith(target, StringComparison.Ordinal));
		Assert.Equal("ordinary payload", Encoding.UTF8.GetString(file.Content));
	}

	[Theory]
	[InlineData("tar", "Disable")]
	[InlineData("deb", "minor")]
	[InlineData("rpm", "LatestPatch")]
	public async Task FrameworkSettingsPreserveTheOriginalUtf8PreambleAsync(string format, string policy)
	{
		using var directory = new MigrationTestDirectory();
		var config = "\uFEFF" + $$$"""
			{"runtimeOptions":{
				"rollForward":"{{{policy}}}",
				"framework":{"name":"Microsoft.NETCore.App","version":"10.0.3","rollForward":"Disable"},
				"frameworks":[{"name":"Microsoft.AspNetCore.App","version":"10.0.3"}]
			}}
			""";
		directory.Write("example.dll", "assembly");
		var source = directory.Write("example.runtimeconfig.json", config);
		var path = await PackDaemonAsync(format, directory, "--runtime:aspnet@10.0", "--daemon-command:dotnet example.dll",
			"example.dll", "example.runtimeconfig.json");
		var metadata = Assert.Single(PackageArtifactTest.ReadArchive(path, format), item => item.Name.EndsWith("example.runtimeconfig.json", StringComparison.Ordinal));

		Assert.True(metadata.Content.AsSpan().StartsWith(Encoding.UTF8.Preamble));
		Assert.Equal(File.ReadAllBytes(source), metadata.Content);
	}

	[Theory]
	[InlineData("""{"rollForward":"Major","framework":{"name":"Microsoft.NETCore.App","version":"10.0.3"}}""", "rollForward")]
	[InlineData("""{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.3","rollForward":null}}""", "rollForward")]
	[InlineData("""{"frameworks":[{"name":"Microsoft.NETCore.App","version":"10.0.3","rollForward":"Unknown"}]}""", "rollForward")]
	[InlineData("""{"applyPatches":false,"framework":{"name":"Microsoft.NETCore.App","version":"10.0.3"}}""", "applyPatches")]
	[InlineData("""{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.3","rollForwardOnNoCandidateFx":0}}""", "rollForwardOnNoCandidateFx")]
	[InlineData("""{"rollForward":"Disable","rollForward":"Minor","framework":{"name":"Microsoft.NETCore.App","version":"10.0.3"}}""", "runtimeOptions")]
	[InlineData("""{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.3"},"includedFrameworks":[]}""", "includedFrameworks")]
	[InlineData("""{"includedFrameworks":[{"name":"Microsoft.NETCore.App","version":"10.0.3"}],"frameworks":[{"name":"Microsoft.NETCore.App","version":"10.0.3"}]}""", "includedFrameworks")]
	public async Task FrameworkSettingsRejectUnsupportedOrDuplicatePoliciesAsync(string options, string field)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("example.dll", "assembly");
		directory.Write("example.runtimeconfig.json", "\uFEFF{\"runtimeOptions\":" + options + "}");
		var error = await Assert.ThrowsAsync<InvalidDataException>(() => PackDaemonAsync("deb", directory, "--runtime:dotnet", "--daemon-command:dotnet example.dll",
			"example.dll", "example.runtimeconfig.json"));

		Assert.Contains(field, error.Message);
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
	}
}
