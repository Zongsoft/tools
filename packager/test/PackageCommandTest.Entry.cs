using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace Zongsoft.Tools.Packager.Tests;

partial class PackageCommandTest
{
	[Theory]
	[InlineData("tar", true, null, "dotnet ./missing.dll", "missing.dll")]
	[InlineData("deb", false, "provided", "dotnet exec missing.dll", "missing.dll")]
	[InlineData("rpm", false, null, "java -jar bin/missing.jar", "bin/missing.jar")]
	[InlineData("tar", true, "provided", "java -jar missing", "missing")]
	[InlineData("deb", true, null, "node --no-warnings main.js", "main.js")]
	[InlineData("rpm", false, "provided", "node --require helper.js worker", "worker")]
	[InlineData("deb", false, null, "python3 -B main.py", "main.py")]
	[InlineData("rpm", true, "provided", "python3 /opt/zongsoft/server/manage", "manage")]
	public async Task ApplicationEntryRequiresLocalFilesEvenWithoutBuiltInRuntimeAsync(string format, bool existing, string runtime, string command, string file)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("helper.js", "helper");
		if(existing)
			directory.Write("worker.service", $"[Service]\nWorkingDirectory=/opt/zongsoft/server\nExecStart={command}\n");

		string[] options = runtime == null ? [] : ["--runtime:" + runtime];
		var service = existing ? "--daemon:worker.service" : "--daemon-command:" + command;
		var error = await Assert.ThrowsAsync<InvalidDataException>(() => PackDaemonAsync(format, directory, [service, .. options, "helper.js"]));

		Assert.Contains("/opt/zongsoft/server/" + file, error.Message);
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
	}

	[Theory]
	[InlineData("tar", null, "java -jar /srv/share/app.jar")]
	[InlineData("deb", "provided", "dotnet /srv/share/app.dll")]
	[InlineData("rpm", "provided", "node /opt/zongsoft/server2/main.js")]
	[InlineData("deb", null, "python3 -m worker")]
	public async Task ApplicationEntryLeavesExternalFilesAndModulesToTheHostAsync(string format, string runtime, string command)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("data", "payload");
		string[] options = runtime == null ? [] : ["--runtime:" + runtime];
		var path = await PackDaemonAsync(format, directory, ["--daemon-command:" + command, .. options, "data"]);
		var document = Assert.Single(PackageArtifactTest.ReadArchive(path, format), entry => entry.Name.EndsWith(".application", StringComparison.Ordinal));
		using var json = JsonDocument.Parse(document.Content);

		Assert.Equal(command.Split(' '), json.RootElement.GetProperty("command").Deserialize<string[]>());
		Assert.Equal(runtime, json.RootElement.TryGetProperty("runtime", out var value) ? value.GetString() : null);
	}

	[Theory]
	[InlineData("tar", null, "/srv/share")]
	[InlineData("deb", "provided", "/srv/share")]
	[InlineData("rpm", "provided", "/srv")]
	public async Task ApplicationEntryRejectsAnExternalFileBelowAnInstalledFileAsync(string format, string runtime, string target)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("data", "payload");
		string[] options = runtime == null ? [] : ["--runtime:" + runtime];
		var error = await Assert.ThrowsAsync<InvalidDataException>(() => PackDaemonAsync(format, directory,
			["--daemon-command:java -jar /srv/share/app.jar", .. options, "data:" + target]));

		Assert.Contains(target, error.Message);
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
	}

	[Theory]
	[InlineData("tar", null, "node", "main.js")]
	[InlineData("deb", "provided", "java", "-jar app.jar")]
	[InlineData("rpm", "provided", "python3.12", "main.py")]
	[InlineData("tar", null, "dotnet", "exec app.dll")]
	public async Task ApplicationEntryPrefersKnownInterpretersToUnrelatedRuntimeConfigurationsAsync(string format, string runtime, string interpreter, string arguments)
	{
		using var directory = new MigrationTestDirectory();
		directory.WriteProgram("interpreter");
		directory.Write("other", "unrelated");
		directory.Write("entry", "application");
		var program = "bin/" + interpreter;
		var file = arguments.Split(' ')[^1];
		string[] options = runtime == null ? [] : ["--runtime:" + runtime];
		var path = await PackDaemonAsync(format, directory, ["--daemon-command:./" + program + " " + arguments, .. options,
			"interpreter:" + program, "other:" + program + ".runtimeconfig.json", "entry:" + file]);
		var document = Assert.Single(PackageArtifactTest.ReadArchive(path, format), entry => entry.Name.EndsWith(".application", StringComparison.Ordinal));
		using var json = JsonDocument.Parse(document.Content);

		Assert.Equal("/opt/zongsoft/server/" + program, json.RootElement.GetProperty("command")[0].GetString());
	}

	[Theory]
	[InlineData("tar", "node")]
	[InlineData("deb", "java")]
	[InlineData("rpm", "python3")]
	public async Task ApplicationEntryCannotTurnAnInterpreterIntoAnAppHostByAddingSidecarFilesAsync(string format, string interpreter)
	{
		using var directory = new MigrationTestDirectory();
		directory.WriteProgram("interpreter");
		directory.Write("assembly", "unrelated");
		directory.Write("metadata", """{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}""");
		var program = "bin/" + interpreter;
		var error = await Assert.ThrowsAsync<InvalidDataException>(() => PackDaemonAsync(format, directory, "--runtime:dotnet", "--daemon-command:./" + program,
			"interpreter:" + program, "assembly:" + program + ".dll", "metadata:" + program + ".runtimeconfig.json"));

		Assert.Contains("command", error.Message);
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
	}
}
