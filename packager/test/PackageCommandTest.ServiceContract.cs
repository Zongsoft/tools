using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace Zongsoft.Tools.Packager.Tests;

partial class PackageCommandTest
{
	[Theory]
	[InlineData("node")]
	[InlineData("dotnet")]
	public async Task ServiceContractAppHostBindingTakesPrecedenceOverTheProgramNameAsync(string name)
	{
		using var directory = new MigrationTestDirectory();
		WriteAppHost(directory, "host", "lib/worker.dll");

		directory.Write("worker.runtimeconfig.json", FRAMEWORK_REQUIREMENTS);
		directory.Write("worker.dll", "assembly");
		string[] options = ["--runtime:aspnet", "--architecture:x64", "--daemon-command:./bin/" + name,
			"host:bin/" + name, "worker.runtimeconfig.json:bin/lib/worker.runtimeconfig.json"];
		var error = await Assert.ThrowsAsync<InvalidDataException>(() => PackDaemonAsync("tar", directory, options));
		Assert.Contains("/opt/zongsoft/server/bin/lib/worker.dll", error.Message);

		directory.Write("development.json", "{}");
		error = await Assert.ThrowsAsync<InvalidDataException>(() => PackDaemonAsync("tar", directory,
			[.. options, "worker.dll:bin/lib/worker.dll", "development.json:bin/lib/worker.runtimeconfig.dev.json"]));
		Assert.Contains("/opt/zongsoft/server/bin/lib/worker.runtimeconfig.dev.json", error.Message);

		var path = await PackDaemonAsync("tar", directory,
			[.. options, "worker.dll:bin/lib/worker.dll", $"development.json:bin/{name}.runtimeconfig.dev.json"]);
		var document = Assert.Single(PackageArtifactTest.ReadArchive(path, "tar"), entry => entry.Name == ".application");
		using var json = JsonDocument.Parse(document.Content);
		Assert.Equal(["/opt/zongsoft/server/bin/" + name], json.RootElement.GetProperty("command").Deserialize<string[]>());
	}

	[Fact]
	public async Task ServiceContractJoinsCommandsAndKeepsTheOriginalServiceAsync()
	{
		using var directory = new MigrationTestDirectory();
		var unit = directory.Write("api.service", "\uFEFF[Service]\nWorkingDirectory=/opt/zongsoft/server\n" +
			"ExecStartPre=/usr/bin/echo \\\n# ignored\n  ExecStart=/usr/bin/false\n" +
			"ExecStart=java \\\n; comment\n  # comment\n\t-jar \\\n  api.jar\n");
		directory.Write("api.jar", "application");
		var path = await PackDaemonAsync("deb", directory, "--daemon:api.service", "--runtime:java", "api.jar");
		var entries = PackageArtifactTest.ReadArchive(path, "deb");
		var document = Assert.Single(entries, entry => entry.Name.EndsWith("/.application", StringComparison.Ordinal));
		using var json = JsonDocument.Parse(document.Content);

		Assert.Equal(["java", "-jar", "api.jar"], json.RootElement.GetProperty("command").Deserialize<string[]>());
		Assert.Equal(File.ReadAllBytes(unit), Assert.Single(entries, entry => entry.Name.EndsWith("/api.service", StringComparison.Ordinal)).Content);
	}

	[Theory]
	[InlineData("./worker/", false)]
	[InlineData("./worker/.", false)]
	[InlineData("/opt/zongsoft/server/worker/", false)]
	[InlineData("/opt/zongsoft/server/worker/.", false)]
	[InlineData("/opt/zongsoft/server/worker/", true)]
	[InlineData("/opt/zongsoft/server/worker/.", true)]
	public async Task ServiceContractRejectsDirectorySyntaxForProgramsAsync(string program, bool existing)
	{
		using var directory = new MigrationTestDirectory();
		directory.WriteProgram("worker");
		if(existing)
			directory.Write("api.service", $"[Service]\nWorkingDirectory=/opt/zongsoft/server\nExecStart={program}\n");

		var option = existing ? "--daemon:api.service" : "--daemon-command:" + program;
		await Assert.ThrowsAsync<InvalidDataException>(() => PackDaemonAsync("tar", directory, option, "worker"));
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ServiceContractRequiresAnInstanceForTheMainServiceAsync(bool existing)
	{
		using var directory = new MigrationTestDirectory();
		directory.WriteProgram("worker");
		directory.Write("worker@.service", "[Service]\nWorkingDirectory=/opt/zongsoft/server\nExecStart=/opt/zongsoft/server/worker\n");
		string[] options = existing ? ["--daemon:worker@.service"] : ["--daemon:worker@", "--daemon-command:./worker"];
		var error = await Assert.ThrowsAsync<InvalidDataException>(() => PackDaemonAsync("rpm", directory, [.. options, "worker"]));
		Assert.Contains("worker@.service", error.Message);
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
	}

	[Theory]
	[InlineData("/opt/zongsoft/server/install.sh")]
	[InlineData("/opt/zongsoft/server//./uninstall.sh")]
	[InlineData("/opt/zongsoft/server/install.sh/sub")]
	[InlineData("/opt/zongsoft/server/uninstall.sh/sub")]
	[InlineData("/opt/zongsoft/server/.root/etc/config")]
	public async Task ServiceContractTarReservesInstallerPathsAcrossAbsoluteAliasesAsync(string target)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("data", "payload");
		await Assert.ThrowsAsync<InvalidOperationException>(() => PackDaemonAsync("tar", directory, "--daemon:none", "data:" + target));
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
	}

	[Fact]
	public async Task ServiceContractPreservesAuxiliaryTemplatesAndUnrelatedArchiveNamesAsync()
	{
		using var directory = new MigrationTestDirectory();
		directory.WriteProgram("worker");
		directory.Write("worker@.service", "auxiliary");
		var path = await PackDaemonAsync("tar", directory, "--daemon:worker@east", "--daemon-command:./worker", "worker", "worker@.service",
			"worker:/opt/zongsoft/server2/uninstall.sh", "worker:/opt/zongsoft/server/tools/install.sh");
		var entries = PackageArtifactTest.ReadArchive(path, "tar");

		Assert.Contains(entries, entry => entry.Name == "worker@east.service");
		Assert.Contains(entries, entry => entry.Name == "worker@.service");
		Assert.Contains(entries, entry => entry.Name == ".root/opt/zongsoft/server2/uninstall.sh");
		Assert.Contains(entries, entry => entry.Name == ".root/opt/zongsoft/server/tools/install.sh");
	}
}
