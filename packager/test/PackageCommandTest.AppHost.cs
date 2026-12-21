using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Buffers.Binary;
using System.Threading.Tasks;

namespace Zongsoft.Tools.Packager.Tests;

partial class PackageCommandTest
{
	[Theory]
	[InlineData("tar", "--runtime:dotnet")]
	[InlineData("deb", "--runtime:aspnet")]
	[InlineData("rpm", "--runtime:provided")]
	public async Task AppHostRequiresTheAssemblyBesideTheSelectedProgramAsync(string format, string runtime)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("worker.service", "[Service]\nWorkingDirectory=/opt/zongsoft/server\nEnvironment=PATH=/opt/zongsoft/server/bin:/usr/bin\nExecStart=worker\n");
		WriteAppHost(directory, "worker", "worker.dll");
		directory.Write("worker.dll", "decoy");
		directory.Write("worker.runtimeconfig.json", FRAMEWORK_REQUIREMENTS);
		var error = await Assert.ThrowsAsync<InvalidDataException>(() => PackDaemonAsync(format, directory, "--architecture:x64", "--daemon:worker.service", runtime,
			"worker:bin/worker", "worker.dll", "worker.dll:bin/Worker.dll", "worker.runtimeconfig.json:bin/worker.runtimeconfig.json"));

		Assert.Contains("/opt/zongsoft/server/bin/worker.dll", error.Message);
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
	}

	[Theory]
	[InlineData("tar", "bin:/usr/bin")]
	[InlineData("deb", "/missing:/opt/zongsoft/server/bin:/usr/bin")]
	[InlineData("rpm", "./bin:/usr/bin")]
	public async Task AppHostSelectionPreservesTheBareCommandAndUsesTheServicePathAsync(string format, string search)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("worker.service", $"[Service]\nWorkingDirectory=/opt/zongsoft/server\nEnvironment=PATH={search}\nExecStart=worker --info\n");
		WriteAppHost(directory, "worker", "worker.dll");
		directory.Write("worker.dll", "assembly");
		directory.Write("worker.runtimeconfig.json", FRAMEWORK_REQUIREMENTS);
		var path = await PackDaemonAsync(format, directory, "--architecture:x64", "--daemon:worker.service", "--runtime:aspnet",
			"worker:bin/worker", "worker.dll:bin/worker.dll", "worker.runtimeconfig.json:bin/worker.runtimeconfig.json");
		var entries = PackageArtifactTest.ReadArchive(path, format);
		var program = Assert.Single(entries, item => item.Name.EndsWith("bin/worker", StringComparison.Ordinal));
		Assert.True(program.Mode.HasFlag(UnixFileMode.UserExecute));
		var document = Assert.Single(entries, item => item.Name.EndsWith(".application", StringComparison.Ordinal));
		using var json = JsonDocument.Parse(document.Content);
		Assert.Equal("worker", json.RootElement.GetProperty("command")[0].GetString());
	}

	[Fact]
	public async Task AppHostSelectionNeverFallsBackToTheWorkingDirectoryAsync()
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("worker.service", "[Service]\nWorkingDirectory=/opt/zongsoft/server\nExecStart=worker\n");
		WriteAppHost(directory, "worker", "worker.dll");
		directory.Write("worker.dll", "assembly");
		directory.Write("worker.runtimeconfig.json", FRAMEWORK_REQUIREMENTS);
		var error = await Assert.ThrowsAsync<InvalidDataException>(() => PackDaemonAsync("tar", directory, "--architecture:x64", "--daemon:worker.service", "--runtime:aspnet",
			"worker", "worker.dll", "worker.runtimeconfig.json"));
		Assert.Contains("PATH", error.Message);
	}

	[Theory]
	[InlineData("tar", false)]
	[InlineData("deb", true)]
	[InlineData("rpm", false)]
	public async Task ScriptBesideFrameworkConfigurationDoesNotRequireAnAssemblyAsync(string format, bool provided)
	{
		using var directory = new MigrationTestDirectory();
		directory.WriteProgram("worker");
		directory.Write("worker.runtimeconfig.json", FRAMEWORK_REQUIREMENTS);
		string[] settings = provided ? ["--runtime:provided"] : [];
		var path = await PackDaemonAsync(format, directory, [.. settings, "--daemon-command:./worker", "worker", "worker.runtimeconfig.json"]);
		Assert.True(File.Exists(path));
	}

	private static void WriteAppHost(MigrationTestDirectory directory, string name, string assembly)
	{
		// 构造只有一个可读、可写、可执行 PT_LOAD 段的 x64 ELF，宿主绑定与文件名无关。
		var data = new byte[3072];
		"\u007fELF"u8.CopyTo(data);
		data[4] = 2;
		data[5] = data[6] = 1;
		data[16] = 2;
		data[18] = 62;
		BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(24), 256);
		data[32] = 64;
		data[54] = 56;
		data[56] = data[64] = 1;
		data[68] = 7;
		BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(96), data.Length);
		BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(104), data.Length);
		Convert.FromHexString("8B1202B96A612038727B930214D7A03213F5B9E6EFAE3318EE3B2DCE24B36AAE").CopyTo(data, 520);
		Encoding.UTF8.GetBytes(assembly, data.AsSpan(1024));
		File.WriteAllBytes(Path.Combine(directory.Path, name), data);
	}
}
