using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace Zongsoft.Tools.Packager.Tests;

partial class PackageCommandTest
{
	[Theory]
	[InlineData("dotnet exec --runtimeconfig other.json example.dll")]
	[InlineData("dotnet --fx-version 99.0.0 example.dll")]
	[InlineData("dotnet --info example.dll")]
	[InlineData("dotnet exec --roll-forward Major example.dll")]
	[InlineData("dotnet --depsfile other.json example.dll")]
	[InlineData("dotnet run example.dll")]
	[InlineData("dotnet exec exec example.dll")]
	[InlineData("dotnet --unknown=example.dll")]
	[InlineData("dotnet @example.dll")]
	[InlineData("dotnet exec .dll")]
	[InlineData("dotnet bin/../example.dll")]
	[InlineData("dotnet exec")]
	[InlineData("dotnet")]
	public async Task DotnetEntryRejectsUnsupportedHostArgumentsAsync(string command)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("example.dll", "assembly");
		directory.Write("example.runtimeconfig.json", FRAMEWORK_REQUIREMENTS);
		directory.Write("other.json", "{}");

		var error = await Assert.ThrowsAsync<InvalidDataException>(() => PackDaemonAsync("deb", directory, "--runtime:aspnet", "--daemon-command:" + command,
			"example.dll", "example.runtimeconfig.json", "other.json"));
		Assert.Contains("command", error.Message);
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
	}

	[Theory]
	[InlineData("tar", null)]
	[InlineData("rpm", "provided")]
	public async Task DotnetEntryChecksExistingUnitsWithoutBuiltInRuntimeAsync(string format, string runtime)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("example.dll", "assembly");
		directory.Write("worker.service", "[Service]\nWorkingDirectory=/opt/zongsoft/server\nExecStart=/usr/bin/dotnet exec --runtimeconfig other.json example.dll\n");
		string[] options = runtime == null ? [] : ["--runtime:" + runtime];

		var error = await Assert.ThrowsAsync<InvalidDataException>(() => PackDaemonAsync(format, directory, ["--daemon:worker.service", "example.dll", .. options]));
		Assert.Contains("command", error.Message);
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
	}

	[Theory]
	[InlineData("tar")]
	[InlineData("deb")]
	[InlineData("rpm")]
	public async Task DotnetEntryKeepsApplicationArgumentsAfterTheAssemblyAsync(string format)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("example.dll", "assembly");
		directory.Write("example.runtimeconfig.json", FRAMEWORK_REQUIREMENTS);
		var path = await PackDaemonAsync(format, directory, "--runtime:aspnet", "--daemon-command:dotnet exec ./example.dll --runtimeconfig other.json --info helper.dll",
			"example.dll", "example.runtimeconfig.json");
		var document = Assert.Single(PackageArtifactTest.ReadArchive(path, format), item => item.Name.EndsWith(".application", StringComparison.Ordinal));
		using var json = JsonDocument.Parse(document.Content);
		Assert.Equal(["dotnet", "exec", "/opt/zongsoft/server/example.dll", "--runtimeconfig", "other.json", "--info", "helper.dll"],
			json.RootElement.GetProperty("command").Deserialize<string[]>());
	}

	[Theory]
	[InlineData("tar")]
	[InlineData("deb")]
	[InlineData("rpm")]
	public async Task ApplicationNameDeterminesPackageAndInstallPathForAnInstanceAsync(string format)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("Example.Web.dll", "assembly");
		directory.Write("Example.Web.runtimeconfig.json", FRAMEWORK_REQUIREMENTS);
		var path = await ExecuteAsync(format, directory.Path, "--name:company.server", "--version:1.0.0", "--output:out",
			"--daemon:backend@worker", "--daemon-command:dotnet ./Example.Web.dll", "--runtime:aspnet",
			"Example.Web.dll", "Example.Web.runtimeconfig.json");
		Assert.StartsWith("company.server@", Path.GetFileName(path), StringComparison.Ordinal);
		var entries = PackageArtifactTest.ReadArchive(path, format);
		var prefix = format == "tar" ? "" : "opt/company/server/";
		Assert.Contains(entries, item => item.Name == prefix + "backend@worker.service");
		using var json = JsonDocument.Parse(Assert.Single(entries, item => item.Name == prefix + ".application").Content);
		Assert.Equal(["dotnet", "/opt/company/server/Example.Web.dll"], json.RootElement.GetProperty("command").Deserialize<string[]>());
		Assert.Equal("aspnetcore", json.RootElement.GetProperty("runtime").GetString());
	}

	[Theory]
	[InlineData("tar")]
	[InlineData("deb")]
	[InlineData("rpm")]
	public async Task ApplicationDocumentUsesInstalledPathsAndIndependentServiceIdentityAsync(string format)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("release.jar", "archive");
		directory.Write("helper.service", "[Service]\nExecStart=/bin/false");
		directory.Write(".env", "runtime=python\nlibraries=cpp;openssl;openssl@3;libstdc++;zlib\n");
		var path = await PackDaemonAsync(format, directory, "--daemon:worker@east", "--daemon-directory:bin", "--runtime:JRE@21",
			"--daemon-command:java -jar ./worker.jar --mode test", "release.jar:bin/worker.jar", "helper.service");
		var entries = PackageArtifactTest.ReadArchive(path, format);
		var prefix = format == "tar" ? "" : "opt/zongsoft/server/";
		var document = Assert.Single(entries, item => item.Name == prefix + ".application");
		Assert.Equal(Utility.Unix.Mode644, document.Mode);
		Assert.StartsWith("example@", Path.GetFileName(path), StringComparison.Ordinal);
		Assert.Contains(entries, entry => entry.Name == prefix + "helper.service");
		Assert.Contains(entries, entry => entry.Name == prefix + "worker@east.service");
		using var json = JsonDocument.Parse(document.Content);
		var root = json.RootElement;
		Assert.Equal(6, root.EnumerateObject().Count());
		Assert.Equal(1, root.GetProperty("version").GetInt32());
		Assert.Equal("worker@east.service", root.GetProperty("service").GetString());
		Assert.Equal("bin", root.GetProperty("directory").GetString());
		Assert.Equal(["java", "-jar", "/opt/zongsoft/server/bin/worker.jar", "--mode", "test"], root.GetProperty("command").Deserialize<string[]>());
		Assert.Equal("java@21", root.GetProperty("runtime").GetString());
		Assert.Equal(["libstdc++", "openssl@3", "zlib"], root.GetProperty("libraries").Deserialize<string[]>());
		Assert.False(File.Exists(Path.Combine(directory.Path, ".application")));
	}

	[Theory]
	[InlineData("-cp lib -Xmx256m -Dprofile=prod")]
	[InlineData("--enable-preview --enable-native-access ALL-UNNAMED --finalization=disabled")]
	[InlineData("-agentlib:jdwp=transport=dt_socket -esa -ea:com.example...")]
	[InlineData("-classpath lib -ea -XX:+UseG1GC")]
	[InlineData("--class-path=lib -p modules --add-modules java.sql")]
	[InlineData("--module-path modules --add-opens java.base/java.lang=ALL-UNNAMED")]
	[InlineData("--add-exports=java.base/sun.nio.ch=ALL-UNNAMED -javaagent:agent.jar")]
	public async Task ApplicationJavaEntryPreservesOptionsAndArgumentsAsync(string options)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("main.jar", "archive");
		var command = $"java {options} -jar main.jar -jar other.jar --version";
		var path = await PackDaemonAsync("tar", directory, "--runtime:jre", "--daemon-command:" + command, "main.jar");
		using var json = JsonDocument.Parse(Assert.Single(PackageArtifactTest.ReadArchive(path, "tar"), entry => entry.Name == ".application").Content);
		Assert.Equal(command.Split(' '), json.RootElement.GetProperty("command").Deserialize<string[]>());
	}

	[Theory]
	[InlineData("java com.example.Main -jar main.jar")]
	[InlineData("java -cp lib com.example.Main -jar main.jar")]
	[InlineData("java -m demo/Main -jar main.jar")]
	[InlineData("java --module=demo/Main -jar main.jar")]
	[InlineData("java --source 21 Main.java -jar main.jar")]
	[InlineData("java Main.java -jar main.jar")]
	[InlineData("java --dry-run -jar main.jar")]
	[InlineData("java -version -jar main.jar")]
	[InlineData("java -Xlog:help -jar main.jar")]
	[InlineData("java -Xshare:dump -jar main.jar")]
	[InlineData("java --finalization -jar main.jar")]
	[InlineData("java -cp=lib -jar main.jar")]
	[InlineData("java -jar @main.jar")]
	[InlineData("java @options -jar main.jar")]
	[InlineData("java -cp -jar main.jar")]
	[InlineData("java --module-path -jar main.jar")]
	[InlineData("java --add-opens= -jar main.jar")]
	[InlineData("java --unknown -jar main.jar")]
	[InlineData("java -jar")]
	[InlineData("java -jar -jar main.jar")]
	[InlineData("java -jar missing.jar -jar main.jar")]
	public async Task ApplicationJavaEntryRequiresAnExecutableJarAsync(string command)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("main.jar", "archive");
		await Assert.ThrowsAsync<InvalidDataException>(() => PackDaemonAsync("deb", directory, "--runtime:java", "--daemon-command:" + command, "main.jar"));
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
	}

	[Theory]
	[InlineData("tar")]
	[InlineData("deb")]
	[InlineData("rpm")]
	public async Task ApplicationDocumentUsesExistingServiceAndOmitsDefaultsAsync(string format)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("units/worker@one.service", "[Unit]\nDescription=Worker\n[Service]\nWorkingDirectory=/opt/zongsoft/server\nExecStart=/opt/zongsoft/server/worker --start\nEnvironment=TOKEN=private\n");
		directory.WriteProgram("worker");
		var path = await PackDaemonAsync(format, directory, "--daemon:units/worker@one.service", "worker");
		var document = Assert.Single(PackageArtifactTest.ReadArchive(path, format), item => item.Name.EndsWith(".application", StringComparison.Ordinal));
		using var json = JsonDocument.Parse(document.Content);
		var root = json.RootElement;
		Assert.Equal(4, root.EnumerateObject().Count());
		Assert.Equal("worker@one.service", root.GetProperty("service").GetString());
		Assert.Equal(".", root.GetProperty("directory").GetString());
		Assert.Equal(["/opt/zongsoft/server/worker", "--start"], root.GetProperty("command").Deserialize<string[]>());
		Assert.DoesNotContain("private", root.GetRawText());
	}

	[Theory]
	[InlineData("tar")]
	[InlineData("deb")]
	[InlineData("rpm")]
	public async Task ApplicationServiceKeepsSystemdSettingsInTheUnitOnlyAsync(string format)
	{
		using var directory = new MigrationTestDirectory();
		const string UNIT = "\uFEFF[Service]\r\nWorkingDirectory=/opt/zongsoft/server/bin\r\nExecStart=python3 -m worker --key=value\r\n" +
			"DynamicUser=yes\r\nUser=worker\r\nGroup=staff\r\nEnvironment=\"LABEL=local only\"\r\nEnvironmentFile=/etc/worker.env\r\n" +
			"KillSignal=\r\nKillSignal=SIGINT\r\n[Install]\r\nExecStart=ignore\r\n";

		directory.Write("worker.service", UNIT);
		directory.Write("worker.py", "entry");
		var path = await PackDaemonAsync(format, directory, "--daemon:worker.service", "--runtime:py", "worker.py:bin/worker.py");
		var entries = PackageArtifactTest.ReadArchive(path, format);
		var prefix = format == "tar" ? "" : "opt/zongsoft/server/";
		Assert.Equal(Encoding.UTF8.GetBytes(UNIT), Assert.Single(entries, entry => entry.Name == prefix + "worker.service").Content);

		using var document = JsonDocument.Parse(Assert.Single(entries, entry => entry.Name == prefix + ".application").Content);
		var root = document.RootElement;
		Assert.Equal(5, root.EnumerateObject().Count());
		Assert.Equal("worker.service", root.GetProperty("service").GetString());
		Assert.Equal("bin", root.GetProperty("directory").GetString());
		Assert.Equal(["python3", "-m", "worker", "--key=value"], root.GetProperty("command").Deserialize<string[]>());
		Assert.Equal("python", root.GetProperty("runtime").GetString());
	}

	[Theory]
	[InlineData("tar")]
	[InlineData("deb")]
	[InlineData("rpm")]
	public async Task ApplicationDocumentIsAbsentForFileOnlyPackagesAsync(string format)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("file", "content");
		var path = await PackDaemonAsync(format, directory, "--daemon:none", "file");
		Assert.DoesNotContain(PackageArtifactTest.ReadArchive(path, format), item => item.Name.EndsWith(".application", StringComparison.Ordinal));
	}

	[Theory]
	[InlineData("--runtime:java")]
	[InlineData("--libraries:zlib")]
	public async Task ApplicationRequirementsNeedAServiceAsync(string option)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("file", "content");
		await Assert.ThrowsAsync<InvalidDataException>(() => PackDaemonAsync("tar", directory, "--daemon:none", option, "file"));
		await Assert.ThrowsAsync<InvalidDataException>(() => PackDaemonAsync("tar", directory, option, "file"));
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
	}

	[Theory]
	[InlineData("tar", ".application")]
	[InlineData("deb", "/opt/zongsoft/server/.application")]
	[InlineData("rpm", ".application/other")]
	public async Task ApplicationDocumentReservesTheInstallationRootTargetAsync(string format, string alias)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("file", "content");
		await Assert.ThrowsAsync<InvalidOperationException>(() => PackDaemonAsync(format, directory, "--daemon:none", "file:" + alias));
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
	}

	[Theory]
	[InlineData("tar")]
	[InlineData("deb")]
	[InlineData("rpm")]
	public async Task ApplicationRequirementsWriteCanonicalNamesAcrossFormatsAsync(string format)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("console.dll", "assembly");
		directory.Write("console.runtimeconfig.json", """{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.3"}}}""");
		var path = await PackDaemonAsync(format, directory, "--runtime:NeT@10.0", "--daemon-command:dotnet console.dll",
			"--libraries:zstd;StDc++;GLIBC;LibAtomic;CPP;libgcc;ICU;libunwind;OpenSSL@3;libstdc++;ZLIB",
			"console.dll", "console.runtimeconfig.json");

		var name = format == "tar" ? ".application" : "opt/zongsoft/server/.application";
		using var json = JsonDocument.Parse(Assert.Single(PackageArtifactTest.ReadArchive(path, format), item => item.Name == name).Content);
		Assert.Equal("dotnet@10.0", json.RootElement.GetProperty("runtime").GetString());
		Assert.Equal(["glibc", "icu", "libatomic", "libgcc", "libstdc++", "libunwind", "openssl@3", "zlib", "zstd"],
			json.RootElement.GetProperty("libraries").Deserialize<string[]>());
	}

	[Theory]
	[InlineData("NODE@24", "node --require helper.js server.js", "nodejs@24")]
	[InlineData("py", "python3 -u app.py", "python")]
	[InlineData("python3@3.13", "python3.13 -m worker", "python@3.13")]
	[InlineData("provided", "./worker", "provided")]
	[InlineData("python", "python --check-hash-based-pycs default app.py", "python")]
	[InlineData("provided", "python worker", "provided")]
	[InlineData("provided", "java -jar worker", "provided")]
	[InlineData("provided", "node --require helper.js worker", "provided")]
	[InlineData("aspnet", "dotnet example.dll", "aspnetcore")]
	[InlineData("aspnetcore@10.0", "dotnet example.dll", "aspnetcore@10.0")]
	public async Task ApplicationRuntimeUsesTheInstalledEntryWithoutChoosingADefaultAsync(string runtime, string command, string expected)
	{
		using var directory = new MigrationTestDirectory();
		directory.WriteProgram("worker");
		directory.Write("server.js", "main");
		directory.Write("helper.js", "helper");
		directory.Write("app.py", "main");
		directory.Write("example.dll", "main");
		directory.Write("example.runtimeconfig.json", FRAMEWORK_REQUIREMENTS);
		var path = await PackDaemonAsync("tar", directory, "--runtime:" + runtime, "--daemon-command:" + command,
			"worker", "server.js", "helper.js", "app.py", "example.dll", "example.runtimeconfig.json");
		using var json = JsonDocument.Parse(Assert.Single(PackageArtifactTest.ReadArchive(path, "tar"), item => item.Name == ".application").Content);
		Assert.Equal(expected, json.RootElement.GetProperty("runtime").GetString());
	}

	[Theory]
	[InlineData("--runtime:", "node server.js")]
	[InlineData("--runtime:java@latest", "java -jar server.jar")]
	[InlineData("--runtime:provided@1", "node server.js")]
	[InlineData("--runtime:py", "py -m worker")]
	[InlineData("--runtime:cpython", "python -m worker")]
	[InlineData("--runtime:cpp", "node server.js")]
	[InlineData("--runtime:unknown", "node server.js")]
	[InlineData("--runtime:java", "node server.js")]
	[InlineData("--runtime:node", "node --require server.js missing.js")]
	[InlineData("--runtime:python@3.13", "python3.12 -m demo")]
	[InlineData("--runtime:python", "python server.js")]
	[InlineData("--runtime:java", "java -jar server.js")]
	[InlineData("--runtime:aspnet@10", "dotnet example.dll")]
	[InlineData("--runtime:net", "dotnet example.dll")]
	[InlineData("--runtime:aspnet@11.0", "dotnet example.dll")]
	[InlineData("--runtime:dotnet", "dotnet missing.dll")]
	[InlineData("--libraries:", "node server.js")]
	[InlineData("--libraries:openssl@3;openssl@1.1", "node server.js")]
	[InlineData("--libraries:zlib;;cpp", "node server.js")]
	[InlineData("--libraries:cpp@1;stdc++@2", "node server.js")]
	[InlineData("--libraries:libstdc++6", "node server.js")]
	[InlineData("--libraries:node", "node server.js")]
	[InlineData("--libraries:unknown", "node server.js")]
	[InlineData("--libraries:openssl@*", "node server.js")]
	public async Task ApplicationInvalidDeclarationsFailBeforePublicationAsync(string option, string command)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("server.js", "main");
		directory.Write("example.dll", "assembly");
		directory.Write("missing.dll", "assembly");
		directory.Write("example.runtimeconfig.json", FRAMEWORK_REQUIREMENTS);
		await Assert.ThrowsAsync<InvalidDataException>(() => PackDaemonAsync("deb", directory, option, "--daemon-command:" + command,
			"server.js", "example.dll", "missing.dll", "example.runtimeconfig.json"));
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
	}

	[Theory]
	[InlineData("tar")]
	[InlineData("deb")]
	[InlineData("rpm")]
	public async Task ApplicationExpandsRelativeProgramsOnlyWhenGeneratingTheServiceAsync(string format)
	{
		using var directory = new MigrationTestDirectory();
		directory.WriteProgram("worker");
		var path = await PackDaemonAsync(format, directory, "--daemon-directory:bin", "--daemon-command:./worker --config=./settings.json", "worker:bin/worker");
		var entries = PackageArtifactTest.ReadArchive(path, format);
		var service = Assert.Single(entries, entry => entry.Name.EndsWith(".service", StringComparison.Ordinal));
		var document = Assert.Single(entries, entry => entry.Name.EndsWith(".application", StringComparison.Ordinal));
		using var json = JsonDocument.Parse(document.Content);
		Assert.Contains("\nExecStart=/opt/zongsoft/server/bin/worker --config=./settings.json\n", Encoding.UTF8.GetString(service.Content));
		Assert.Equal(["/opt/zongsoft/server/bin/worker", "--config=./settings.json"], json.RootElement.GetProperty("command").Deserialize<string[]>());
	}

	[Theory]
	[InlineData("tar", "./worker")]
	[InlineData("deb", "./worker")]
	[InlineData("rpm", "./worker")]
	[InlineData("tar", "bin/worker")]
	[InlineData("tar", "../worker")]
	public async Task ApplicationRejectsRelativeServiceProgramsAsync(string format, string program)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("worker.service", $"[Service]\nWorkingDirectory=/opt/zongsoft/server\nExecStart=  {program} --start\n");
		directory.WriteProgram("worker");
		var error = await Assert.ThrowsAsync<InvalidDataException>(() => PackDaemonAsync(format, directory, "--daemon:worker.service", "worker"));
		Assert.Contains("ExecStart", error.Message);
		Assert.Contains(program, error.Message);
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
	}

	[Theory]
	[InlineData("[Service]\nExecStart=/usr/bin/true")]
	[InlineData("[Service]\nWorkingDirectory=/srv\nExecStart=/usr/bin/true")]
	[InlineData("[Service]\nWorkingDirectory=/opt/zongsoft/server\nExecStart=/opt/zongsoft/server/missing")]
	[InlineData("[Service]\nWorkingDirectory=/opt/zongsoft/server\nExecStart=/bin/sh -c test")]
	[InlineData("[Service]\nWorkingDirectory=/opt/zongsoft/server\nExecStart=one\nExecStart=two")]
	public async Task ApplicationExistingUnitsRequireAnUnambiguousForegroundCommandAsync(string service)
	{
		using var directory = new MigrationTestDirectory();
		directory.Write("api.service", service);
		await Assert.ThrowsAsync<InvalidDataException>(() => PackDaemonAsync("tar", directory, "--daemon:api.service"));
	}

	[Theory]
	[InlineData("x86", 3)]
	[InlineData("arm", 40)]
	public async Task ApplicationChecksTheNativeElfArchitectureBeforePackagingAsync(string architecture, byte machine)
	{
		using var directory = new MigrationTestDirectory();
		var file = Path.Combine(directory.Path, "program");
		var data = new byte[52];
		"\u007fELF"u8.CopyTo(data);
		data[4] = data[5] = data[6] = 1;
		data[16] = 2;
		data[18] = machine;
		data[24] = 1;
		File.WriteAllBytes(file, data);

		await Assert.ThrowsAsync<InvalidDataException>(() => PackDaemonAsync("tar", directory, "--architecture:x64", "--daemon-command:./program", "program"));
		Assert.False(Directory.Exists(Path.Combine(directory.Path, "out")));
		var path = await PackDaemonAsync("tar", directory, "--architecture:" + architecture, "--daemon-command:./program", "program");
		Assert.Contains(PackageArtifactTest.ReadArchive(path, "tar"), item => item.Name == ".application");
	}

	private const string FRAMEWORK_REQUIREMENTS = """
		{"runtimeOptions":{"frameworks":[
			{"name":"Microsoft.AspNetCore.App","version":"10.0.0"},
			{"name":"Microsoft.NETCore.App","version":"10.0.5"}
		]}}
		""";
}
