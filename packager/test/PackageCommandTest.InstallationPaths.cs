using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;

using Zongsoft.Services;

namespace Zongsoft.Tools.Packager.Tests;

partial class PackageCommandTest
{
	[Theory]
	[InlineData("tar")]
	[InlineData("deb")]
	[InlineData("rpm")]
	public async Task InstallationPathsUseCanonicalNamesForFilesDirectoriesAndServiceAsync(string format)
	{
		using var directory = new MigrationTestDirectory();
		directory.WriteProgram("release/server");
		directory.Write("config/settings", "value");
		directory.Write("unit", "external");

		var path = await ExecuteAsync(format, directory.Path, "--name:example", "--version:1.0.0", "--output:out",
			"--install-path:/opt//zongsoft/./server/", "--daemon:api", "--daemon-directory:./bin//.",
			"--daemon-command:././server --config=./data//file", "release/server:bin//./server",
			"config:data//./config", "unit:/etc//./api/config");
		var entries = PackageArtifactTest.ReadArchive(path, format);
		var prefix = format == "tar" ? "" : "opt/zongsoft/server/";
		var program = Assert.Single(entries, entry => entry.Name == prefix + "bin/server");
		Assert.True(program.Mode.HasFlag(UnixFileMode.UserExecute));
		Assert.Contains(entries, entry => entry.Name == prefix + "data/config" && entry.IsDirectory);
		Assert.Contains(entries, entry => entry.Name == prefix + "data/config/settings");
		Assert.Contains(entries, entry => entry.Name == (format == "tar" ? ".root/" : "") + "etc/api/config");
		Assert.Contains(entries, entry => entry.Name == prefix + ".bindings");
		var service = Encoding.UTF8.GetString(Assert.Single(entries, entry => entry.Name == prefix + "api.service").Content);
		Assert.Contains("\nWorkingDirectory=/opt/zongsoft/server/bin\n", service);
		Assert.Contains("\nExecStart=/opt/zongsoft/server/bin/server --config=./data//file\n", service);
	}

	[Theory]
	[InlineData("tar", "bin/worker", "/opt/zongsoft/server/bin/settings")]
	[InlineData("deb", "/opt/zongsoft/server/bin/worker", "bin/settings")]
	[InlineData("rpm", "bin/worker", "/opt/zongsoft/server/bin/settings")]
	public async Task InstallationPathsResolveGeneratedCommandAcrossRelativeAndRootedAliasesAsync(string format, string worker, string settings)
	{
		using var directory = new MigrationTestDirectory();
		directory.WriteProgram("app");
		directory.Write("data", "settings");

		var path = await PackDaemonAsync(format, directory, "--daemon-directory:bin", "--daemon-command:./worker ./settings",
			"app:" + worker, "data:" + settings);
		var entries = PackageArtifactTest.ReadArchive(path, format);
		var unit = Assert.Single(entries, entry => entry.Name.EndsWith("example.service", StringComparison.Ordinal));
		Assert.Contains("\nExecStart=/opt/zongsoft/server/bin/worker /opt/zongsoft/server/bin/settings\n", Encoding.UTF8.GetString(unit.Content));
	}

	[Theory]
	[InlineData("tar", "example.service/child")]
	[InlineData("deb", "/opt/zongsoft/server/example.service/child")]
	[InlineData("rpm", "/opt/zongsoft/server/.bindings/child")]
	[InlineData("tar", ".version/child")]
	[InlineData("tar", "/opt/zongsoft/server/.version/child")]
	[InlineData("deb", ".version/child")]
	[InlineData("deb", "/opt/zongsoft/server/.version/child")]
	[InlineData("rpm", ".version/child")]
	[InlineData("rpm", "/opt/zongsoft/server/.version/child")]
	public async Task InstallationPathsRejectImplicitDirectoriesAtGeneratedFilesAsync(string format, string alias)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("one", "data");

		await Assert.ThrowsAsync<InvalidOperationException>(() => PackDaemonAsync(format, directory, "--daemon-command:worker", "one:" + alias));
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
	}

	[Theory]
	[InlineData("tar")]
	[InlineData("deb")]
	[InlineData("rpm")]
	public async Task InstallationPathsHandleEquivalentAliasesBeforeWritingTheArchiveAsync(string format)
	{
		using var directory = new MigrationTestDirectory();
		var source = directory.WriteProgram("one");
		directory.Write("two", "second");
		var path = await PackDaemonAsync(format, directory, "--daemon:api", "--daemon-command:./bin/server",
			"one:bin//server", "two:bin/./server", "one:bin/Server", "two:./.edition");
		var prefix = format == "tar" ? "" : "opt/zongsoft/server/";
		var entries = PackageArtifactTest.ReadArchive(path, format);
		Assert.Equal(File.ReadAllBytes(source), Assert.Single(entries, entry => entry.Name == prefix + "bin/server").Content);
		Assert.Contains(entries, entry => entry.Name == prefix + "bin/Server");
		Assert.DoesNotContain(entries, entry => entry.Name.EndsWith(".edition", StringComparison.Ordinal));
	}

	[Theory]
	[InlineData("tar")]
	[InlineData("deb")]
	[InlineData("rpm")]
	public async Task InstallationPathsReserveDocumentsAtTheFilesystemRootAsync(string format)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("data", "content");
		await Assert.ThrowsAsync<InvalidOperationException>(() => ExecuteAsync(format, directory.Path, "--name:example",
			"--version:1.0.0", "--output:out", "--daemon:none", "--install-path:/", "data:/.application"));
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
	}

	[Theory]
	[InlineData("tar", ".version")]
	[InlineData("tar", "/opt/zongsoft/server/.version")]
	[InlineData("deb", ".version")]
	[InlineData("deb", "/opt/zongsoft/server/.version")]
	[InlineData("rpm", ".version")]
	[InlineData("rpm", "/opt/zongsoft/server/.version")]
	public async Task InstallationPathsRejectVersionDirectoryBeforeReplacementAsync(string format, string alias)
	{
		using var directory = new MigrationTestDirectory();
		Directory.CreateDirectory(Path.Combine(directory.Path, "empty"));
		var error = await Assert.ThrowsAsync<InvalidOperationException>(() => PackDaemonAsync(format, directory, "--daemon-directory:.version",
			"--daemon-command:worker", "empty:" + alias));
		Assert.Contains(".version", error.Message);
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
	}

	[Fact]
	public async Task InstallationPathsReplaceBothVersionFileAliasesBeforeCheckingThePayloadAsync()
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("old", "old version");
		var path = await PackDaemonAsync("tar", directory, "--daemon:none", "old:.version", "old:/opt/zongsoft/server/.version");
		var version = Assert.Single(PackageArtifactTest.ReadArchive(path, "tar"), entry => entry.Name.EndsWith(".version", StringComparison.Ordinal));
		Assert.Equal(".version", version.Name);
		using var content = new MemoryStream(version.Content);
		Assert.Equal(new ApplicationIdentifier("example", null, new Version(1, 0, 0)), ApplicationIdentifier.Load(content));
	}

	[Theory]
	[InlineData("tar", "/opt/zongsoft/server")]
	[InlineData("tar", "/opt/zongsoft")]
	[InlineData("deb", "/opt")]
	[InlineData("rpm", "/opt/zongsoft")]
	public async Task InstallationPathsRejectFilesBlockingTheInstallRootAsync(string format, string target)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("data", "content");
		var error = await Record.ExceptionAsync(() => PackDaemonAsync(format, directory, "--daemon:none", "data:" + target));
		Assert.NotNull(error);
		Assert.Contains("directory-conflict", error.Message);
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
	}

	[Theory]
	[InlineData("tar", "bin/logs")]
	[InlineData("deb", "/opt/zongsoft/server/bin/logs")]
	[InlineData("rpm", "bin/logs")]
	public async Task InstallationPathsReserveLogsForGeneratedServicesOnlyAsync(string format, string target)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("data", "content");
		directory.Write("worker.service", "[Service]\nWorkingDirectory=/opt/zongsoft/server/bin\nExecStart=worker\n");
		var error = await Assert.ThrowsAsync<InvalidOperationException>(() => PackDaemonAsync(format, directory, "--daemon-directory:bin",
			"--daemon-command:worker", "data:" + target));
		Assert.Contains("/opt/zongsoft/server/bin/logs", error.Message);
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
		var path = await PackDaemonAsync(format, directory, "--daemon:worker.service", "data:" + target);
		Assert.True(File.Exists(path));
	}

	[Fact]
	public async Task InstallationPathsKeepSourceTraversalAndApplyExclusionsToTheInstalledTargetAsync()
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("shared.txt", "external");
		directory.Write("source/settings", "excluded");
		var path = await ExecuteAsync("tar", Path.Combine(directory.Path, "source"), "--name:example", "--version:1.0.0",
			"--daemon:none", "--output:../out", "--exclude:config/local/settings", "../shared.txt", "settings:config//./local/settings");
		var entries = PackageArtifactTest.ReadArchive(path, "tar");
		Assert.Contains(entries, entry => entry.Name == "shared.txt");
		Assert.DoesNotContain(entries, entry => entry.Name.EndsWith("/settings", StringComparison.Ordinal));
	}

	[Theory]
	[InlineData("./install.sh")]
	[InlineData(".//uninstall.sh/child")]
	[InlineData("./.root//etc/config")]
	public async Task InstallationPathsProtectReservedTarTargetsAsync(string alias)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("one", "data");
		await Assert.ThrowsAsync<InvalidOperationException>(() => PackDaemonAsync("tar", directory, "--daemon:none", "one:" + alias));
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
	}

	[Theory]
	[InlineData("one:../escape")]
	[InlineData("one:/etc//../escape")]
	[InlineData("one:config/./../escape")]
	[InlineData("one:config/../../escape")]
	[InlineData("--install-path:/opt/../escape")]
	public async Task InstallationPathsRejectParentSegmentsAsync(string argument)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("one", "data");
		await Assert.ThrowsAsync<InvalidDataException>(() => ExecuteAsync("tar", directory.Path,
			"--name:example", "--version:1.0.0", "--output:out", "--daemon:none", argument));
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
	}
}
