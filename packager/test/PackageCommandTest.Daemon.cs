using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace Zongsoft.Tools.Packager.Tests;

partial class PackageCommandTest
{
	#region 应用服务
	[Theory]
	[InlineData("BAD-NAME")]
	[InlineData("1BAD")]
	public async Task Daemon_EnvironmentRejectsInvalidVariableNamesAsync(string name)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("app.py", "application");
		var error = await Assert.ThrowsAsync<InvalidDataException>(() => PackDaemonAsync("tar", directory,
			"--daemon-command:python app.py", "--daemon-environments:" + name, $"--{name}:private-value", "app.py"));
		Assert.Contains("Environment", error.Message);
		Assert.DoesNotContain("private-value", error.Message);
	}

	[Theory]
	[InlineData("tar")]
	[InlineData("deb")]
	[InlineData("rpm")]
	public async Task Daemon_EnvironmentKeepsEachValueInOneAssignmentAsync(string format)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("app.py", "application");
		directory.Write(".env", "LABEL=two words KEY=literal\nPERCENT=100%\nLABEL_TEXT=the \"quoted\" value's text\n");
		var path = await PackDaemonAsync(format, directory, "--daemon-command:python app.py", "--daemon-environments:LABEL,PERCENT,LABEL_TEXT", "app.py");
		var unit = Assert.Single(PackageArtifactTest.ReadArchive(path, format), entry => entry.Name.EndsWith(".service", StringComparison.Ordinal));
		var service = Encoding.UTF8.GetString(unit.Content);
		Assert.Contains("\nEnvironment=\"LABEL=two words KEY=literal\"\n", service);
		Assert.Contains("\nEnvironment=PERCENT=100%%\n", service);
		Assert.Contains("\nEnvironment=\"LABEL_TEXT=the \\\"quoted\\\" value's text\"\n", service);
	}

	[Theory]
	[InlineData("tar")]
	[InlineData("deb")]
	[InlineData("rpm")]
	public async Task Daemon_CommandTargetsInstalledFilesAndOverridesDotNetDiscoveryAsync(string format)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("example.dll", "automatic host");
		directory.Write("release/server.jar", "application");
		directory.Write(".env", "app=server.jar\ndaemon-directory=./bin\ndaemon-command=node ./missing.js\nstage=testing\n");
		var path = await PackDaemonAsync(format, directory, "--daemon:zongsoft.server", "--daemon-environments:stage",
			"--daemon-command:java -Xmx512m -jar ./${app} --config=./settings.json", "release/server.jar:bin/server.jar");
		var prefix = format == "tar" ? "" : "opt/zongsoft/server/";
		var entries = PackageArtifactTest.ReadArchive(path, format);
		var unit = Assert.Single(entries, entry => entry.Name.EndsWith(".service", StringComparison.Ordinal));
		Assert.Equal(prefix + "zongsoft.server.service", unit.Name);
		Assert.Equal(Utility.Unix.Mode644, unit.Mode);
		Assert.Equal(Utility.Unix.Mode644, Assert.Single(entries, entry => entry.Name == prefix + "bin/server.jar").Mode);
		Assert.Contains(entries, entry => entry.Name == prefix + ".version");
		Assert.Contains(entries, entry => entry.Name == prefix + ".bindings");

		var service = Encoding.UTF8.GetString(unit.Content);
		Assert.Contains("\nWorkingDirectory=/opt/zongsoft/server/bin\n", service);
		Assert.Contains("\nExecStartPre=mkdir -p /opt/zongsoft/server/bin/logs\n", service);
		Assert.Contains("\nExecStart=java -Xmx512m -jar /opt/zongsoft/server/bin/server.jar --config=./settings.json\n", service);
		Assert.Contains("\nReadWritePaths=/opt/zongsoft/server /opt/zongsoft/server/bin/logs /tmp\n", service);
		Assert.Contains("\nEnvironment=stage=testing\n", service);
		Assert.Contains("\nKillSignal=SIGTERM\n", service);
		Assert.DoesNotContain("DOTNET_NOLOGO", service);
		Assert.False(File.Exists(Path.Combine(directory.Path, "zongsoft.server.service")));
	}

	[Theory]
	[InlineData("tar", "./server")]
	[InlineData("deb", "./server")]
	[InlineData("rpm", "./server")]
	[InlineData("tar", "/opt/zongsoft/server/server")]
	public async Task Daemon_NativeProgramCanShareServiceNameAndOnlyPackagedEntryBecomesExecutableAsync(string format, string program)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("server", "same name");

		var source = directory.WriteProgram("release.bin");
		if(!OperatingSystem.IsWindows())
			File.SetUnixFileMode(source, Utility.Unix.Mode644);

		var path = await PackDaemonAsync(format, directory, "--daemon:server", "--daemon-command:" + program + " --listen 8080", "release.bin:server", "release.bin:backup.bin");
		var entries = PackageArtifactTest.ReadArchive(path, format);
		var prefix = format == "tar" ? "" : "opt/zongsoft/server/";
		var service = Encoding.UTF8.GetString(Assert.Single(entries, entry => entry.Name == prefix + "server.service").Content);
		Assert.Contains("\nWorkingDirectory=/opt/zongsoft/server\n", service);
		Assert.Contains("\nExecStart=/opt/zongsoft/server/server --listen 8080\n", service);
		var executable = Assert.Single(entries, entry => entry.Name == prefix + "server");
		Assert.Equal(File.ReadAllBytes(source), executable.Content);
		Assert.Equal(Utility.Unix.Mode755, executable.Mode);
		Assert.Equal(Utility.Unix.Mode644, Assert.Single(entries, entry => entry.Name == prefix + "backup.bin").Mode);

		if(!OperatingSystem.IsWindows())
			Assert.Equal(Utility.Unix.Mode644, File.GetUnixFileMode(source));
	}

	[Theory]
	[InlineData("publish   --label finish", "publish --label finish")]
	[InlineData("/usr/local/bin/refresh --mode fast", "/usr/local/bin/refresh --mode fast")]
	[InlineData("finish --config=./settings.json --script=start.sh", "finish --config=./settings.json --script=start.sh")]
	[InlineData("node ./app.mjs", "node /opt/zongsoft/server/app.mjs")]
	[InlineData("python3 -u ./app.py", "python3 -u /opt/zongsoft/server/app.py")]
	[InlineData("python3 -m app", "python3 -m app")]
	[InlineData("/usr/bin/node app.mjs", "/usr/bin/node app.mjs")]
	[InlineData("dotnet ./example.dll", "dotnet /opt/zongsoft/server/example.dll")]
	public async Task Daemon_CommandFromProfileOnlyExpandsExplicitFileReferencesAsync(string command, string expected)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write(".env", $"daemon-command={command}\n");
		directory.Write("app.mjs", "node");
		directory.Write("app.py", "python");
		directory.Write("example.dll", "dotnet");
		var path = await PackDaemonAsync("tar", directory, "app.mjs", "app.py", "example.dll");
		var service = Encoding.UTF8.GetString(Assert.Single(PackageArtifactTest.ReadArchive(path, "tar"), entry => entry.Name == "example.service").Content);
		Assert.Contains($"\nExecStart={expected}\n", service);
		Assert.Contains("\nKillSignal=SIGTERM\n", service);
		Assert.DoesNotContain("DOTNET_NOLOGO", service);
	}

	[Theory]
	[InlineData("my worker")]
	[InlineData("worker;test")]
	public async Task Daemon_AutomaticDotNetCommandRequiresOneAssemblyArgumentAsync(string name)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write(name + ".exe", "host");
		directory.Write(name + ".dll", "assembly");

		await Assert.ThrowsAsync<InvalidDataException>(() => PackDaemonAsync("tar", directory, name + ".dll"));
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
	}

	[Theory]
	[InlineData("tar", "bin/example.dll")]
	[InlineData("deb", "bin/worker.dll")]
	[InlineData("rpm", "/opt/zongsoft/server/bin/worker.dll")]
	public async Task Daemon_AutomaticDotNetHostUsesTheInstalledAssemblyAsync(string format, string alias)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("example.dll", "assembly");
		var path = await PackDaemonAsync(format, directory, "--daemon-directory:bin", "example.dll:" + alias);
		var unit = Assert.Single(PackageArtifactTest.ReadArchive(path, format), entry => entry.Name.EndsWith(".service", StringComparison.Ordinal));
		var service = Encoding.UTF8.GetString(unit.Content);
		Assert.Contains("\nWorkingDirectory=/opt/zongsoft/server/bin\n", service);
		Assert.Contains($"\nExecStart=dotnet /opt/zongsoft/server/bin/{Path.GetFileName(alias)}\n", service);
	}

	[Fact]
	public async Task Daemon_AutomaticDotNetHostResolvesTheAssemblyBesideTheExecutableAsync()
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("worker.exe", "host");
		directory.Write("worker.dll", "assembly");
		var path = await PackDaemonAsync("tar", directory, "worker.dll:lib/worker.dll");
		var unit = Assert.Single(PackageArtifactTest.ReadArchive(path, "tar"), entry => entry.Name == "example.service");
		Assert.Contains("\nExecStart=dotnet /opt/zongsoft/server/lib/worker.dll\n", Encoding.UTF8.GetString(unit.Content));
	}

	[Fact]
	public async Task Daemon_AutomaticDotNetHostUsesTheFrameworkOutputDirectoryAsync()
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("bin/Release/net10.0/example.dll", "assembly");
		var path = await PackDaemonAsync("tar", directory, "--framework:net10.0", "bin/Release/net10.0:lib");
		var unit = Assert.Single(PackageArtifactTest.ReadArchive(path, "tar"), entry => entry.Name == "example.service");
		Assert.Contains("\nExecStart=dotnet /opt/zongsoft/server/lib/example.dll\n", Encoding.UTF8.GetString(unit.Content));
	}

	[Theory]
	[InlineData("other:example.dll")]
	[InlineData("example.dll", "--exclude:example.dll")]
	[InlineData("example.dll:one.dll", "example.dll:two.dll")]
	[InlineData("example.dll:/opt/another/example.dll")]
	[InlineData("example.dll:example.bin")]
	public async Task Daemon_AutomaticDotNetHostRequiresOneInstalledAssemblyAsync(params string[] files)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("example.dll", "assembly");
		directory.Write("other", "unrelated");
		var error = await Assert.ThrowsAsync<InvalidDataException>(() => PackDaemonAsync("tar", directory, files));
		Assert.Contains("example.dll", error.Message);
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
	}

	[Fact]
	public async Task Daemon_DirectoryAloneKeepsAutomaticDotNetHostAsync()
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("example.dll", "automatic host");
		directory.Write("data/index", "contents");
		var path = await PackDaemonAsync("tar", directory, "--daemon-directory:/opt/zongsoft/server/data", "example.dll", "data");
		var service = Encoding.UTF8.GetString(Assert.Single(PackageArtifactTest.ReadArchive(path, "tar"), entry => entry.Name == "example.service").Content);
		Assert.Contains("\nWorkingDirectory=/opt/zongsoft/server/data\n", service);
		Assert.Contains("\nExecStart=dotnet /opt/zongsoft/server/example.dll\n", service);
		Assert.Contains("\nKillSignal=SIGINT\n", service);
		Assert.Contains("\nEnvironment=DOTNET_NOLOGO=true\n", service);
	}

	[Theory]
	[InlineData("--daemon-command:")]
	[InlineData("--daemon-command:java -jar ./unknown.jar")]
	[InlineData("--daemon-command:java -jar ./bin")]
	[InlineData("--daemon-command:./bin/server")]
	[InlineData("--daemon-command:./bin/../app")]
	[InlineData("--daemon-command:java -jar ../server.jar")]
	[InlineData("--daemon-command:/opt/zongsoft/server/missing")]
	[InlineData("--daemon-command:bin/app")]
	[InlineData("--daemon-command:/bin/sh -c true")]
	[InlineData("--daemon-command:pwsh -c true")]
	[InlineData("--daemon-command:/usr/bin/powershell -Command true")]
	[InlineData("--daemon-command:/usr/bin/mksh -c true")]
	[InlineData("--daemon-command:/usr/bin/fish -c true")]
	[InlineData("--daemon-command:/opt/bin/start.sh")]
	[InlineData("--daemon-command:node main.js;echo ok")]
	[InlineData("--daemon-command:node main.js < input")]
	[InlineData("--daemon-command:worker `date`")]
	[InlineData("--daemon-command:worker &")]
	[InlineData("--daemon-command:-worker --mode test")]
	[InlineData("--daemon-command:worker ..")]
	[InlineData("--daemon-command:java -jar app.jar | tee log")]
	[InlineData("--daemon-command:node app.js > output")]
	[InlineData("--daemon-command:python3 -m app && true")]
	[InlineData("--daemon-command:java -jar 'my app.jar'")]
	[InlineData("--daemon-command:node %i.js")]
	[InlineData("--daemon-command:./start.sh")]
	[InlineData("--daemon-command:./.version")]
	[InlineData("--daemon-directory:")]
	[InlineData("--daemon-directory:../server")]
	[InlineData("--daemon-directory:/opt/zongsoft/server2")]
	[InlineData("--daemon-directory:missing")]
	[InlineData("--daemon-directory:example.dll")]
	public async Task Daemon_InvalidDefinitionFailsBeforePublishingOrWritebackAsync(string option)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("example.dll", "automatic host");
		directory.Write("bin/server", "excluded");
		directory.Write("start.sh", "script");
		directory.Write("bin/other", "payload");
		await Assert.ThrowsAsync<InvalidDataException>(() => PackDaemonAsync("tar", directory, option, "--writeback", "--exclude:bin/server", "example.dll", "bin", "start.sh"));
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
		Assert.False(File.Exists(Path.Combine(directory.Path, ".version")));
		Assert.False(File.Exists(Path.Combine(directory.Path, ".edition")));
	}

	[Theory]
	[InlineData("none", "--daemon-command:node app.js")]
	[InlineData("disable", "--daemon-directory:bin")]
	[InlineData("disabled", "--daemon-command:./app")]
	[InlineData("units/example.service", "--daemon-command:node app.js")]
	[InlineData("units/example.service", "--daemon-directory:bin")]
	public async Task Daemon_DisabledOrExistingServiceRejectsOverridesAsync(string daemon, string option)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("units/example.service", "[Service]\nExecStart=/usr/bin/true\n");
		await Assert.ThrowsAsync<InvalidOperationException>(() => PackDaemonAsync("tar", directory, "--daemon:" + daemon, option));
	}

	[Theory]
	[InlineData("tar", false)]
	[InlineData("deb", false)]
	[InlineData("rpm", false)]
	[InlineData("tar", true)]
	public async Task Daemon_ExistingServiceMarksOnlyTheInstalledProgramExecutableAsync(string format, bool rooted)
	{
		using var directory = new MigrationTestDirectory();
		const string PROGRAM = "/opt/zongsoft/server/bin/worker";
		var unit = directory.Write("units/worker.service", $"[Service]\nWorkingDirectory=/opt/zongsoft/server/bin\nExecStart={PROGRAM} --config copy.bin\n");
		var source = directory.WriteProgram("release.bin");

		if(!OperatingSystem.IsWindows())
			File.SetUnixFileMode(source, Utility.Unix.Mode644);

		var target = rooted ? PROGRAM : "bin/worker";
		var path = await PackDaemonAsync(format, directory, "--daemon:units/worker.service", "release.bin:" + target, "release.bin:bin/copy.bin");
		var entries = PackageArtifactTest.ReadArchive(path, format);
		var prefix = format == "tar" ? "" : "opt/zongsoft/server/";
		var program = Assert.Single(entries, entry => entry.Name == (rooted ? ".root" + PROGRAM : prefix + "bin/worker"));
		Assert.Equal(Utility.Unix.Mode755, program.Mode);
		Assert.Equal(File.ReadAllBytes(source), program.Content);
		Assert.Equal(Utility.Unix.Mode644, Assert.Single(entries, entry => entry.Name == prefix + "bin/copy.bin").Mode);
		Assert.Equal(File.ReadAllBytes(unit), Assert.Single(entries, entry => entry.Name == prefix + "worker.service").Content);

		if(!OperatingSystem.IsWindows())
			Assert.Equal(Utility.Unix.Mode644, File.GetUnixFileMode(source));
	}

	[Theory]
	[InlineData("worker")]
	[InlineData("/usr/bin/python3 ./worker")]
	public async Task Daemon_ExistingServiceLeavesSearchNamesAndArgumentsUnchangedAsync(string command)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("worker.service", $"[Service]\nWorkingDirectory=/opt/zongsoft/server\nExecStart={command}\n");
		var source = directory.Write("release.bin", "application");

		if(!OperatingSystem.IsWindows())
			File.SetUnixFileMode(source, Utility.Unix.Mode644);

		var path = await PackDaemonAsync("tar", directory, "--daemon:worker.service", "release.bin:worker");
		var program = Assert.Single(PackageArtifactTest.ReadArchive(path, "tar"), entry => entry.Name == "worker");
		Assert.Equal(Utility.Unix.Mode644, program.Mode);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Daemon_NativeExecutablePreservesRestrictedReadAccessAsync(bool existing)
	{
		if(OperatingSystem.IsWindows())
			return;

		using var directory = new MigrationTestDirectory();
		var source = directory.WriteProgram("program.bin");
		const UnixFileMode MODE = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;
		File.SetUnixFileMode(source, MODE);

		if(existing)
			directory.Write("server.service", "[Service]\nWorkingDirectory=/opt/zongsoft/server\nExecStart=/opt/zongsoft/server/server\n");

		var path = await PackDaemonAsync("tar", directory, existing ? "--daemon:server.service" : "--daemon-command:./server", "program.bin:server");
		var program = Assert.Single(PackageArtifactTest.ReadArchive(path, "tar"), entry => entry.Name == "server");
		Assert.Equal(MODE | UnixFileMode.UserExecute | UnixFileMode.GroupExecute, program.Mode);
		Assert.Equal(MODE, File.GetUnixFileMode(source));
	}

	[Fact]
	public async Task Daemon_RootedAliasUsesTheInstalledPathAsync()
	{
		using var directory = new MigrationTestDirectory();
		directory.WriteProgram("program.bin");
		var path = await PackDaemonAsync("tar", directory, "--daemon-command:./server", "--daemon-directory:bin", "program.bin:/opt/zongsoft/server/bin/server");
		var entries = PackageArtifactTest.ReadArchive(path, "tar");
		Assert.Equal(Utility.Unix.Mode755, Assert.Single(entries, entry => entry.Name == ".root/opt/zongsoft/server/bin/server").Mode);
		Assert.Contains("\nExecStart=/opt/zongsoft/server/bin/server\n", Encoding.UTF8.GetString(Assert.Single(entries, entry => entry.Name == "example.service").Content));
	}

	[Theory]
	[InlineData("tar", true)]
	[InlineData("deb", true)]
	[InlineData("rpm", true)]
	[InlineData("tar", false)]
	public async Task Daemon_ExistingServiceFromSubdirectoryKeepsItsContentsAsync(string format, bool all)
	{
		using var directory = new MigrationTestDirectory();
		var unit = directory.Write("units/server.service", "[Service]\nWorkingDirectory=/opt/zongsoft/server\nExecStart=/usr/bin/node main.js\n");
		directory.Write("main.js", "application");
		var path = await PackDaemonAsync(format, directory, all ? ["--daemon:units/server.service"] : ["--daemon:units/server.service", "main.js"]);
		var service = Assert.Single(PackageArtifactTest.ReadArchive(path, format), entry => entry.Name.EndsWith(".service", StringComparison.Ordinal));
		Assert.Equal(format == "tar" ? "server.service" : "opt/zongsoft/server/server.service", service.Name);
		Assert.Equal(File.ReadAllBytes(unit), service.Content);
	}

	[Theory]
	[InlineData("example.service")]
	[InlineData("/opt/zongsoft/server/example.service")]
	public async Task Daemon_ExistingServiceRejectsConflictingPayloadAsync(string target)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("units/example.service", "[Service]\nExecStart=/usr/bin/true\n");
		directory.Write("other", "payload");
		await Assert.ThrowsAsync<InvalidOperationException>(() => PackDaemonAsync("tar", directory, "--daemon:units/example.service", "other:" + target));
	}

	[Fact]
	public async Task Daemon_GenerationDoesNotOverwritePayloadAsync()
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("unit.txt", "existing payload");
		await Assert.ThrowsAsync<InvalidOperationException>(() => PackDaemonAsync("tar", directory, "--daemon-command:python3 -m app", "unit.txt:example.service"));
	}

	private static Task<string> PackDaemonAsync(string format, MigrationTestDirectory directory, params string[] options) =>
		ExecuteAsync(format, directory.Path, ["--name:example", "--version:1.0.0", "--output:out", "--install-path:/opt/zongsoft/server", .. options]);
	#endregion
}
