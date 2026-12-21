using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace Zongsoft.Tools.Packager.Tests;

partial class PackageCommandTest
{
	[Theory]
	[InlineData("tar", true, "/opt/zongsoft/server")]
	[InlineData("deb", false, "/opt//zongsoft/./server")]
	[InlineData("rpm", true, "python /opt/zongsoft/server")]
	[InlineData("tar", false, "java -jar /opt//zongsoft/server")]
	[InlineData("rpm", false, "java -jar ./worker.jar/")]
	[InlineData("tar", true, "java -jar ./worker.jar/.")]
	[InlineData("deb", false, "python worker.py/.")]
	[InlineData("rpm", true, "python /srv/share/worker.py/")]
	[InlineData("deb", true, "node worker.js/")]
	[InlineData("tar", false, "node ./worker.js/.")]
	public async Task EntryPathsRejectDirectoriesInFilePositionsAsync(string format, bool existing, string command)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("entry", "application");
		if(existing)
			directory.Write("worker.service", $"[Service]\nWorkingDirectory=/opt/zongsoft/server\nExecStart={command}\n");

		var option = existing ? "--daemon:worker.service" : "--daemon-command:" + command;
		await Assert.ThrowsAsync<InvalidDataException>(() => PackDaemonAsync(format, directory, option, "--runtime:provided",
			"entry:worker.jar", "entry:worker.py", "entry:worker.js"));
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
	}

	[Theory]
	[InlineData("java -jar worker.jar --config=./dir/ /opt/zongsoft/server")]
	[InlineData("python worker.py /srv/data/.")]
	[InlineData("node worker.js --output=./logs/.")]
	public async Task EntryPathsPreserveOrdinaryDirectoryArgumentsAsync(string command)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("entry", "application");
		var path = await PackDaemonAsync("tar", directory, "--daemon-command:" + command, "--runtime:provided",
			"entry:worker.jar", "entry:worker.py", "entry:worker.js");
		var document = Assert.Single(PackageArtifactTest.ReadArchive(path, "tar"), item => item.Name == ".application");
		using var json = JsonDocument.Parse(document.Content);
		Assert.Equal(command.Split(' '), json.RootElement.GetProperty("command").Deserialize<string[]>());
	}

	[Theory]
	[InlineData("tar", "first/worker")]
	[InlineData("deb", "first/worker/data")]
	[InlineData("rpm", "first/worker")]
	public async Task EntryPathsSkipDirectoriesBeforePackagedProgramsAsync(string format, string payload)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("first/worker/data", "application");
		var launcher = directory.WriteProgram("launcher.bin");

		if(!OperatingSystem.IsWindows())
			File.SetUnixFileMode(launcher, Utility.Unix.Mode644);

		directory.Write("worker.service", "[Service]\nWorkingDirectory=/opt/zongsoft/server\nEnvironment=PATH=first:second\nExecStart=worker\n");
		var path = await PackDaemonAsync(format, directory, "--daemon:worker.service", payload, "launcher.bin:second/worker");
		var entries = PackageArtifactTest.ReadArchive(path, format);
		Assert.Contains(entries, entry => entry.Name.EndsWith("first/worker/data", StringComparison.Ordinal));
		var program = Assert.Single(entries, entry => entry.Name.EndsWith("second/worker", StringComparison.Ordinal));
		Assert.True(program.Mode.HasFlag(UnixFileMode.UserExecute));
	}

	[Theory]
	[InlineData("/opt/zongsoft/server/first/worker", "first/worker/data")]
	[InlineData("/srv/share", "first/worker/data:/srv/share/data")]
	[InlineData("java -jar /srv/share", "first/worker/data:/srv/share/data")]
	public async Task EntryPathsRejectAbsoluteDirectoryTargetsAsync(string command, string payload)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("first/worker/data", "application");
		directory.Write("worker.service", $"[Service]\nWorkingDirectory=/opt/zongsoft/server\nExecStart={command}\n");
		await Assert.ThrowsAsync<InvalidDataException>(() => PackDaemonAsync("tar", directory, "--daemon:worker.service", payload));
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
	}

	[Theory]
	[InlineData("tar", "java", "/usr//bin/./java -jar worker.jar")]
	[InlineData("deb", "node", "/opt/./nodejs/bin//node worker.js")]
	[InlineData("rpm", "python", "/opt//python/./bin/python3 worker.py")]
	public async Task EntryPathsPreserveEquivalentInterpreterPathsInExistingServicesAsync(string format, string runtime, string command)
	{
		using var directory = new MigrationTestDirectory();
		var source = directory.Write("worker.service", $"[Service]\nWorkingDirectory=/opt/zongsoft/server\nExecStart={command}\n");
		directory.Write("entry", "application");
		var path = await PackDaemonAsync(format, directory, "--daemon:worker.service", "--runtime:" + runtime,
			"entry:worker.jar", "entry:worker.py", "entry:worker.js");
		var entries = PackageArtifactTest.ReadArchive(path, format);
		var unit = Assert.Single(entries, item => item.Name.EndsWith("worker.service", StringComparison.Ordinal));
		Assert.Equal(File.ReadAllBytes(source), unit.Content);
		var document = Assert.Single(entries, item => item.Name.EndsWith(".application", StringComparison.Ordinal));
		using var json = JsonDocument.Parse(document.Content);
		Assert.Equal(command.Split(' '), json.RootElement.GetProperty("command").Deserialize<string[]>());
	}
}
