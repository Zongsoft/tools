using System.IO;
using System.Text;
using System.Formats.Tar;
using System.IO.Compression;
using System.Threading.Tasks;
using System.Collections.Generic;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class PlanningTest
{
	[Theory]
	[InlineData("api.tar.gz", "/opt/zongsoft/api/bin/server", "", "bin/server")]
	[InlineData("api.deb", "/opt/zongsoft/api/bin/server", "", "./bin/server")]
	[InlineData("api.rpm", "/opt/zongsoft/api/bin/server", "runtime=provided", "/bin/sh")]
	[InlineData("api.rpm", "/opt/zongsoft/api/bin/./server", "", "/opt/zongsoft/api/bin/server")]
	[InlineData("api.deb", "/usr/local/bin/server", "user=root", "/usr/local/bin/server")]
	[InlineData("api.tar.gz", "server", "environment!PATH=/opt/custom:/usr/bin", "/opt/custom/server")]
	[InlineData("api.deb", "dotnet ./api.dll", "runtime=dotnet", "bin/api.dll")]
	[InlineData("api.deb", "dotnet ./api.DLL", "runtime=dotnet", "bin/api.DLL")]
	[InlineData("api.rpm", "dotnet /opt/zongsoft/api/bin/api.dll", "runtime=aspnet", "./bin/api.dll")]
	[InlineData("api.tar.gz", "dotnet api.dll", "runtime=provided", "bin/api.dll")]
	[InlineData("api.deb", "dotnet exec ./api.dll extra.dll", "runtime=dotnet", "bin/api.dll")]
	[InlineData("api.rpm", "dotnet exec api.dll --info", "runtime=provided", "bin/api.dll")]
	[InlineData("api.deb", "/opt/zongsoft/api/bin/api", "runtime=dotnet", "bin/api")]
	[InlineData("api.rpm", "/opt/zongsoft/api/bin/api", "runtime=aspnet", "bin/api.dll")]
	[InlineData("api.deb", "/opt/zongsoft/api/bin/api", "runtime=provided", "bin/api.dll")]
	[InlineData("api.deb", "java -Xmx128m -jar ./api.jar", "runtime=java", "bin/api.jar")]
	[InlineData("api.rpm", "/usr/bin/java -jar /opt/zongsoft/api/lib//api.jar", "runtime=provided", "./lib/api.jar")]
	[InlineData("api.tar.gz", "node ./main.js --settings other.js", "runtime=nodejs", "bin/main.js")]
	[InlineData("api.deb", "node --enable-source-maps main.mjs", "runtime=node", "./bin/main.mjs")]
	[InlineData("api.deb", "node --require ./other.js main.js", "runtime=node", "bin/main.js")]
	[InlineData("api.tar.gz", "node --import=./other.js -- ./main.mjs", "runtime=provided", "bin/main.mjs")]
	[InlineData("api.rpm", "/opt/zongsoft/api/bin/tools/node ./main.cjs", "runtime=provided", "bin/main.cjs")]
	[InlineData("api.tar.gz", "node --require ./other.js -- ./manage", "runtime=provided", "bin/manage")]
	[InlineData("api.deb", "/usr/bin/node /opt/zongsoft/api/bin/worker", "runtime=provided", "bin/worker")]
	[InlineData("api.tar.gz", "python -X dev -W ignore ./app.py", "runtime=python", "bin/app.py")]
	[InlineData("api.deb", "python3 -uB ./app.pyz", "runtime=python", "./bin/app.pyz")]
	[InlineData("api.rpm", "python3 -- ./app.py", "runtime=provided", "bin/app.py")]
	[InlineData("api.deb", "python --check-hash-based-pycs always app.py", "runtime=provided", "bin/app.py")]
	[InlineData("api.tar.gz", "python3 -u --check-hash-based-pycs never -m app.worker", "runtime=provided", "bin/app/worker.py")]
	[InlineData("api.rpm", "/usr/bin/python3.13 --check-hash-based-pycs default -- ./manage", "runtime=provided", "./bin/manage")]
	[InlineData("api.deb", "python manage --settings config.json", "runtime=provided\nuser=root", "bin/manage")]
	[InlineData("api.tar.gz", "java -jar worker --profile prod", "runtime=provided", "bin/worker")]
	[InlineData("api.rpm", "/usr/bin/java -Xmx256m -jar ./worker", "runtime=provided", "/opt/zongsoft/api/bin/worker")]
	[InlineData("api.deb", "python /opt/other/run", "runtime=provided", "/opt/other/run")]
	[InlineData("api.tar.gz", "python tools/manage", "runtime=provided", "bin/tools")]
	[InlineData("api.deb", "python manage", "runtime=provided", "bin/manage/__main__.py")]
	[InlineData("api.tar.gz", "python3 -m app.worker", "runtime=python", "bin/app/worker.py")]
	[InlineData("api.deb", "python -m app.worker", "runtime=python", "bin/app/worker/__main__.py")]
	[InlineData("api.rpm", "python -m app", "runtime=python\nenvironment!PYTHONPATH=/opt/plugins", "/opt/plugins/app.py")]
	[InlineData("api.rpm", "python -m app", "runtime=provided", "bin/app.pyc")]
	[InlineData("api.deb", "python -m app", "runtime=python", "bin/app/__main__.pyc")]
	[InlineData("api.tar.gz", "python -m app.worker", "runtime=python", "bin/app/__init__.pyc")]
	[InlineData("api.tar.gz", "python -IS -m http.server", "runtime=python@3.13", "/opt/python/lib/python3.13/http/server.py")]
	[InlineData("api.deb", "python -I -m worker", "runtime=python@3.13", "/opt/python/lib/python3.13/site-packages/worker.pyc")]
	[InlineData("api.tar.gz", "python -IS -m worker", "runtime=python@3.13", "/opt/python/lib/python3.13/lib-dynload/worker.py")]
	[InlineData("api.deb", "python -E -m jobs.worker", "runtime=python@3.13", "/opt/python/lib/python3.13/lib-dynload/jobs/__init__.pyc")]
	[InlineData("api.rpm", "python -P -m jobs.worker", "runtime=python@3.13", "/opt/python/lib/python3.13/lib-dynload/jobs/worker/__main__.py")]
	[InlineData("api.tar.gz", "python -IS -m worker", "runtime=python@3.13", "/opt/python/lib/python313.zip")]
	[InlineData("api.deb", "python -m app", "runtime=provided", "bin/app.so")]
	[InlineData("api.tar.gz", "python -m app.worker", "runtime=python", "bin/app/__init__.abi3.so")]
	public void EntrypointMountsCannotReplaceApplicationFiles(string package, string command, string settings, string target)
	{
		var input = this.WriteEntrypointPackage(package, command, $"{settings}\nwritable=*\nfile!{target}=local.txt");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var error = Assert.Throws<ContainerizationException>(() => new ContainerBundleBuilder(new RejectRunner()).Plan(manifest));
		Assert.Equal(2, error.Code);
		Assert.Contains("api", error.Message);
		Assert.Contains(target.StartsWith('/') ? target : "/opt/zongsoft/api/" + target.TrimStart('.', '/'), error.Message);
		Assert.False(File.Exists(manifest.ManifestPath));
	}

	[Theory]
	[InlineData("java -jar api.jar", "java", "/opt/java/bin/java")]
	[InlineData("java -jar api.jar", "java", "/usr/bin/java")]
	[InlineData("node main.js", "node", "/opt/nodejs/bin/node")]
	[InlineData("node main.js", "node", "/usr/bin/node")]
	[InlineData("python3 app.py", "python", "/opt/python/bin/python")]
	[InlineData("python app.py", "python", "/opt/python/bin/python3")]
	[InlineData("python3 app.py", "python@3.13", "/opt/python/bin/python3.13")]
	[InlineData("dotnet api.dll", "dotnet", "/usr/bin/dotnet")]
	[InlineData("dotnet api.dll", "aspnet", "/usr/share/dotnet/dotnet")]
	[InlineData("java -jar api.jar", "java", "/opt/java/bin")]
	[InlineData("node main.js", "node", "/opt/nodejs/bin/node/settings.json")]
	public void EntrypointMountsProtectRuntimeProgramsAndTheirPaths(string command, string runtime, string target)
	{
		var input = this.WriteEntrypointPackage("api.tar.gz", command, $"runtime={runtime}\nfile!{target}=local.txt");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));
		Assert.Equal(2, error.Code);
		Assert.Contains(target, error.Message);
	}

	[Theory]
	[InlineData("/opt/api/current/server", "versions/v1/server")]
	[InlineData("node ./start.js", "versions/v1/main.js")]
	[InlineData("node ./current/server", "versions/v1/server")]
	[InlineData("python ./current/server", "versions/v1/server")]
	[InlineData("java -jar ./current/server", "versions/v1/server")]
	public void EntrypointMountsFollowProgramAndScriptLinksInsideThePackage(string command, string target)
	{
		using(var file = File.Create(Path.Combine(_root, "api.tar.gz")))
		using(var gzip = new GZipStream(file, CompressionLevel.Fastest))
		using(var writer = new TarWriter(gzip))
		{
			writer.WriteEntry(new PaxGlobalExtendedAttributesTarEntry(new Dictionary<string, string>
			{
				["PackageName"] = "api",
				["Version"] = "1.0",
				["Architecture"] = "x64",
				["InstallPath"] = "/opt/api",
			}));
			WriteFile(".bindings", """{"version":1,"bindings":[],"sites":[]}""");
			var unit = $"[Service]\nWorkingDirectory=/opt/api\nExecStart={command}\n";
			WriteFile("api.service", unit);
			WriteFile(".application", PackageFixtures.Application("/opt/api", "api.service", unit));
			WriteFile(target, "application");
			writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "current") { LinkName = "versions/v1" });
			writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "start.js") { LinkName = "current/main.js" });

			void WriteFile(string name, string text)
			{
				using var content = new MemoryStream(Encoding.UTF8.GetBytes(text));
				writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = content });
			}
		}

		this.Write("api.sh", "fixture");
		this.Write("local.txt", "external");
		var input = this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\n[api]\npackage=api.tar.gz\nruntime=provided\nfile!{target}=local.txt\n");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));
		Assert.Equal(2, error.Code);
		Assert.Contains("/opt/api/" + target, error.Message);
	}

	[Theory]
	[InlineData("python --unknown mode app.py")]
	[InlineData("python -c code")]
	[InlineData("python -- -")]
	[InlineData("python --check-hash-based-pycs invalid app.py")]
	[InlineData("python --check-hash-based-pycs")]
	[InlineData("python -m")]
	[InlineData("java com.example.Main -jar api.jar")]
	[InlineData("java -m demo/Main -jar api.jar")]
	[InlineData("java -cp -jar api.jar")]
	[InlineData("java -jar @options")]
	[InlineData("java -cp lib example.Main")]
	[InlineData("java -jar")]
	public void EntrypointMountsRequireAnIdentifiableProvidedEntry(string command)
	{
		var input = this.WriteEntrypointPackage("api.deb", command, "runtime=provided");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		Assert.Null(Assert.Single(ServicePlanner.Prepare(manifest)).Runtime);

		manifest.Components[0]["file!config.json"] = "local.txt";
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));
		Assert.Equal(2, error.Code);
		Assert.Contains("file!", error.Message);
		Assert.Contains(command.Split(' ')[0], error.Message);
	}

	[Theory]
	[InlineData("python --check-hash-based-pycs always app.py --settings other.py")]
	[InlineData("python -u -- manage --config other.py")]
	[InlineData("node --require ./other.js -- manage --settings other.py")]
	[InlineData("java -Xmx256m -jar worker --config other.py")]
	[InlineData("python -I --check-hash-based-pycs never -m app.worker")]
	public void EntrypointMountsAllowOtherFilesForProvidedInterpreters(string command)
	{
		var input = this.WriteEntrypointPackage("api.rpm", command, "runtime=provided\nfile!config.json=local.txt\nfile!bin/other.py=local.txt\nfile!bin/app/worker.py=local.txt");
		var source = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input), planning: true)));
		Assert.Null(source.Runtime);
		Assert.Equal(3, source.Configuration.Count);
		Assert.Equal(command.Split(' '), source.Plan.Entrypoint);
	}

	[Theory]
	[InlineData("/opt/zongsoft/api/bin/server", "", "bin/server")]
	[InlineData("python --check-hash-based-pycs always app.py", "runtime=provided", "bin/app.py")]
	[InlineData("python manage", "runtime=provided", "bin/manage")]
	[InlineData("node ./manage", "runtime=provided", "bin/manage")]
	[InlineData("java -jar worker", "runtime=provided", "bin/worker")]
	[InlineData("java --add-opens=java.base/java.lang=ALL-UNNAMED -jar api.jar -jar other.jar", "runtime=java", "bin/api.jar")]
	[InlineData("java -cp lib -jar worker -jar api.jar", "runtime=provided", "bin/worker")]
	public async Task EntrypointMountsAreRecheckedOnDraftReplayBeforeOpeningTheEngineAsync(string command, string settings, string target)
	{
		var input = this.WriteEntrypointPackage("api.tar.gz", command, $"{settings}\nfile!config.json=local.txt");
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		var draft = builder.Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		var content = File.ReadAllText(draft).Replace("file!config.json", "file!./" + target);
		File.WriteAllText(draft, content);

		var manifest = ManifestFactory.Create(CreateContext(draft), make: true);
		var error = await Assert.ThrowsAsync<ContainerizationException>(() => builder.BuildAsync(manifest, TestContext.Current.CancellationToken));

		Assert.Equal(2, error.Code);
		Assert.Contains("/opt/zongsoft/api/" + target, error.Message);
		Assert.Equal(content, File.ReadAllText(draft));
	}

	[Theory]
	[InlineData("python@3.13", "-S", "/opt/python/lib/python3.13/site-packages/worker.py")]
	[InlineData("python@3.13", "-I", "/opt/python/lib/python3.13/lib-dynload/other.py")]
	[InlineData("python@3.13", "-I", "/opt/python/lib/python3.12/lib-dynload/worker.py")]
	[InlineData("python@3.13", "-I", "/opt/python/lib/python312.zip")]
	[InlineData("python@3.13", "-I", "/opt/python/lib/python3.13/lib-dynload/worker.cpython-312-x86_64-linux-gnu.so")]
	[InlineData("provided", "-I", "/opt/python/lib/python3.13/lib-dynload/worker.py")]
	public void PythonModuleMountsRespectTheSelectedInterpreterLayout(string runtime, string flags, string target)
	{
		var input = this.WriteEntrypointPackage("api.deb", $"python {flags} -m worker", $"runtime={runtime}\nfile!{target}=local.txt");
		var app = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input), planning: true)));
		Assert.Single(app.Configuration);
	}

	[Theory]
	[InlineData("python -I -m api", "bin/api.py")]
	[InlineData("python -E -m api", "/opt/plugins/api.py")]
	[InlineData("python -P -m tasks", "bin/tasks/__main__.py")]
	public void EntrypointMountsRespectPythonModuleSearchOptions(string command, string target)
	{
		var input = this.WriteEntrypointPackage("api.tar.gz", command, $"runtime=python\nenvironment!PYTHONPATH=/opt/plugins\nfile!{target}=local.txt");
		var app = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input), planning: true)));
		Assert.Single(app.Configuration);
	}

	[Fact]
	public void EntrypointMountsKeepOtherScriptsSettingsCertificatesAndCaseDistinctTargets()
	{
		var input = this.WriteEntrypointPackage("api.deb", "node main.js --settings other.js", """
			runtime=nodejs
			file!bin/other.js=local.txt
			file!bin/Main.js=local.txt
			file!bin/main.js.map=local.txt
			file!main.js=local.txt
			file!config.json=local.txt
			file!/etc/api/tls.crt=local.txt
			file!/opt/nodejs/bin/node.conf=local.txt
			""");
		var app = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input), planning: true)));
		Assert.Equal(7, app.Configuration.Count);
		Assert.Equal(["node", "main.js", "--settings", "other.js"], app.Plan.Entrypoint);
	}

	[Theory]
	[InlineData("runtime=node")]
	[InlineData("runtime=provided\nenvironment!PATH=/usr/bin")]
	[InlineData("runtime=provided\nenvironment!PATH=.:/usr/bin")]
	[InlineData("runtime=provided\nenvironment!PATH=:/usr/bin")]
	[InlineData("runtime=provided\nenvironment!PATH=/usr/bin:")]
	public void EntrypointMountsAllowConfigurationBelowSkippedPathDirectories(string settings)
	{
		var input = this.WriteEntrypointPackage("api.tar.gz", "node node/server.js", settings + "\nfile!bin/node/config.json=local.txt");
		var app = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input), planning: true)));
		Assert.Null(app.Entry.Program);
		Assert.Single(app.Configuration);
	}

	[Theory]
	[InlineData("runtime=provided\nenvironment!PATH=/usr/bin", false)]
	[InlineData("runtime=provided\nenvironment!PATH=.:/usr/bin", true)]
	[InlineData("runtime=provided\nenvironment!PATH=:/usr/bin", true)]
	[InlineData("runtime=provided\nenvironment!PATH=/usr/bin:", true)]
	public void EntrypointMountsUseWorkingDirectoryOnlyWhenSearched(string settings, bool conflicts)
	{
		var input = this.WriteEntrypointPackage("api.tar.gz", "server", settings + "\nfile!bin/server=local.txt");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);

		if(conflicts)
			Assert.Contains("/bin/server", Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest)).Message);
		else
			Assert.Single(Assert.Single(ServicePlanner.Prepare(manifest)).Configuration);
	}

	private string WriteEntrypointPackage(string package, string command, string settings)
	{
		const string ROOT = "/opt/zongsoft/api";
		var framework = settings.Contains("runtime=aspnet") ? "Microsoft.AspNetCore.App" : "Microsoft.NETCore.App";
		this.Write("local.txt", "external");
		PackageFixtures.Write(Path.Combine(_root, package), "api", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["api.service"] = $"[Service]\nWorkingDirectory={ROOT}/bin\nExecStart={command}\n",
			["bin/server"] = "#!/bin/sh\nexit 0\n",
			["bin/api.runtimeconfig.json"] = $$$$"""{"runtimeOptions":{"framework":{"name":"{{{{framework}}}}","version":"10.0.0"}}}""",
			["bin/api.dll"] = "assembly",
			["bin/api.DLL"] = "other assembly",
			["bin/api.jar"] = "jar",
			["lib/api.jar"] = "jar",
			["bin/main.js"] = "script",
			["bin/main.mjs"] = "script",
			["bin/main.cjs"] = "script",
			["bin/node/server.js"] = "script",
			["bin/other.js"] = "settings",
			["bin/manage"] = "script",
			["bin/tools/manage"] = "script",
			["bin/tools/node"] = "#!/bin/sh\nexit 0\n",
			["bin/worker"] = "archive",
			["bin/app.py"] = "source",
			["bin/app.pyz"] = "archive",
			["config.json"] = "original",
		}, binaries: new() { ["bin/api"] = ElfFixtures.CreateAppHost("api.dll") }, installPath: ROOT);
		return this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\n[api]\npackage={package}\n{settings}\n");
	}
}
