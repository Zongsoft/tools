using System;
using System.IO;
using System.Threading.Tasks;
using System.Runtime.InteropServices;

namespace Zongsoft.Tools.Packager.Tests;

partial class PackageCommandTest
{
	[Theory]
	[InlineData("tar", false, "")]
	[InlineData("deb", true, "MZ\0\0windows")]
	[InlineData("rpm", false, "plain text")]
	[InlineData("tar", true, "#!")]
	[InlineData("deb", false, "#!/bin/sh\r\nexit 0\n")]
	[InlineData("rpm", true, "#!python\n")]
	[InlineData("tar", false, "#!/usr/bin/env\n")]
	[InlineData("deb", true, "#!/bin/\0sh\n")]
	[InlineData("rpm", false, "#!/bin/sh/.\n")]
	[InlineData("tar", true, "\u007fELF")]
	public async Task ExecutableRejectsInvalidLinuxProgramsBeforePublicationAsync(string format, bool existing, string content)
	{
		using var directory = new MigrationTestDirectory();
		directory.WriteProgram("worker", content);
		if(existing)
			directory.Write("worker.service", "[Service]\nWorkingDirectory=/opt/zongsoft/server\nEnvironment=PATH=bin:/usr/bin\nExecStart=worker\n");

		var option = existing ? "--daemon:worker.service" : "--daemon-command:./bin/worker";
		var error = await Assert.ThrowsAsync<InvalidDataException>(() => PackDaemonAsync(format, directory, option, "--runtime:provided", "worker:bin/worker"));
		Assert.Contains("bin/worker", error.Message);
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
	}

	[Theory]
	[InlineData("tar", "#!/bin/sh\nexit 0\n")]
	[InlineData("deb", "#! /usr/bin/env python3\n")]
	[InlineData("rpm", "#!/usr/bin/env -S python3 -u\n")]
	[InlineData("tar", "#!\t/opt/tools/runner -q")]
	public async Task ExecutableAcceptsLinuxScriptsAndKeepsTheirBytesAsync(string format, string script)
	{
		using var directory = new MigrationTestDirectory();
		var source = directory.WriteProgram("worker", script);
		var path = await PackDaemonAsync(format, directory, "--daemon-command:./worker", "worker");
		var entry = Assert.Single(PackageArtifactTest.ReadArchive(path, format), item => Path.GetFileName(item.Name) == "worker");
		Assert.Equal(File.ReadAllBytes(source), entry.Content);
		Assert.True(entry.Mode.HasFlag(UnixFileMode.UserExecute));
	}

	[Fact]
	public async Task ExecutableRejectsTruncatedInterpreterLinesAsync()
	{
		using var directory = new MigrationTestDirectory();
		directory.WriteProgram("worker", "#!/usr/bin/" + new string('x', 256) + "\n");
		await Assert.ThrowsAsync<InvalidDataException>(() => PackDaemonAsync("tar", directory, "--daemon-command:./worker", "worker"));
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
	}

	[Theory]
	[InlineData(Platform.Windows)]
	[InlineData(Platform.OSX)]
	public void ExecutableDoesNotRequireLinuxFormatsOnOtherPlatforms(Platform platform)
	{
		using var directory = new MigrationTestDirectory();
		directory.WriteProgram("worker", "other platform");
		var options = new PackageOptions
		{
			["source"] = directory.Path.Replace('\\', '/'),
			["daemon"] = "worker",
			["daemon-command"] = "./worker",
		};
		var package = new Package.Tar("example", null, new Version(1, 0), platform, Architecture.X64, options)
		{
			InstallPath = "/opt/example",
			Scripts = new(":", ":", ":", ":"),
		};
		package.Entries.Load(directory.Path, ["worker"]);
		package.Scriptor.Script();

		using var snapshot = package.Entries.PrepareDocuments();
		Assert.Contains(package.Entries, entry => entry.EntryName == ".application");
	}
}
