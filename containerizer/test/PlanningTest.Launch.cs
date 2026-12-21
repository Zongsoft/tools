using System;
using System.IO;
using System.Text;
using System.Collections.Generic;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class PlanningTest
{
	[Theory]
	[InlineData("node --require ./helper.js ./server.mjs", "./server.mjs")]
	[InlineData("node -r ./helper.js --import ./bootstrap.mjs server.cjs", "server.cjs")]
	[InlineData("/usr/bin/node --require=./helper.js --enable-source-maps -- ./server.js --import other.js", "./server.js")]
	[InlineData("node --import=./bootstrap.mjs --loader ./helper.js /opt/api/server.mjs", "/opt/api/server.mjs")]
	[InlineData("node -r./helper.js --max-old-space-size=256 --conditions=prod server.js", "server.js")]
	[InlineData("node --inspect=127.0.0.1:9229 --trace-warnings server.js -- other.mjs", "server.js")]
	public void NodeLaunchKeepsArgumentsAndFindsTheMainScript(string command, string expected)
	{
		var input = this.WriteRuntimePackage("api.rpm", command, "runtime=node");
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		var draft = builder.Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		var app = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(draft), make: true)));
		Assert.Equal(expected, app.Entry.File);
		Assert.Equal(command.Split(' '), app.Plan.Entrypoint);
	}

	[Theory]
	[InlineData("node --require ./helper.js missing.mjs")]
	[InlineData("node --import ./bootstrap.mjs")]
	[InlineData("node --require= app.js")]
	[InlineData("node -r -- app.js")]
	[InlineData("node --")]
	[InlineData("node --unknown helper.js app.js")]
	[InlineData("node --eval helper.js app.js")]
	[InlineData("node -p app.js")]
	[InlineData("node --check app.js")]
	[InlineData("node app.ts server.js")]
	[InlineData("node api")]
	[InlineData("node - app.js")]
	public void NodeLaunchRejectsMissingOrAmbiguousScripts(string command)
	{
		var input = this.WriteRuntimePackage("api.deb", command, "runtime=nodejs");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var error = Assert.Throws<ContainerizationException>(() => new ContainerBundleBuilder(new RejectRunner()).Plan(manifest));
		Assert.Equal(2, error.Code);
		Assert.Contains("Node.js", error.Message);
		Assert.False(File.Exists(manifest.ManifestPath));
	}

	[Theory]
	[InlineData("node --unknown helper.js app.js")]
	[InlineData("node -- -")]
	[InlineData("node --eval api")]
	[InlineData("node .")]
	[InlineData("node ./dist/")]
	public void NodeLaunchDoesNotGuessTheEntryForProvidedFileMounts(string command)
	{
		this.Write("config.txt", "external");
		var input = this.WriteRuntimePackage("api.tar.gz", command, "runtime=provided");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		Assert.Null(Assert.Single(ServicePlanner.Prepare(manifest)).Runtime);

		manifest.Components[0]["file!settings.json"] = "config.txt";
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));
		Assert.Equal(2, error.Code);
		Assert.Contains("Node.js", error.Message);
	}

	[Theory]
	[InlineData("java -jar api.jar", "java", "environment!PATH=/nonexistent", "PATH")]
	[InlineData("node app.js", "node", "environment!PATH=", "PATH")]
	[InlineData("python3 app.py", "python", "environment!PATH=/usr/bin", "PATH")]
	[InlineData("dotnet api.dll", "dotnet", "environment!PATH=/tmp", "PATH")]
	[InlineData("java -jar api.jar", "java", "environment!JAVA_HOME=/tmp", "JAVA_HOME")]
	[InlineData("python3 app.py", "python", "environment!PYTHONHOME=/usr", "PYTHONHOME")]
	[InlineData("dotnet api.dll", "dotnet", "environment!DOTNET_ROOT=/tmp", "DOTNET_ROOT")]
	[InlineData("/opt/api/api", "dotnet", "environment!DOTNET_ROOT_X64=/tmp", "DOTNET_ROOT_X64")]
	[InlineData("/opt/api/bin/java -jar api.jar", "java", "", "/opt/api/bin/java")]
	[InlineData("/opt/api/node app.js", "node", "", "/opt/api/node")]
	[InlineData("/opt/api/dotnet api.dll", "dotnet", "", "/opt/api/dotnet")]
	public void RuntimeLaunchRejectsInconsistentEnvironmentOrBundledPrograms(string entry, string runtime, string settings, string field)
	{
		var input = this.WriteRuntimePackage("api.tar.gz", entry, $"runtime={runtime}\n{settings}");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));
		Assert.Equal(2, error.Code);
		Assert.Contains(field, error.Message);
	}

	[Theory]
	[InlineData("bin/java", "environment!PATH=/opt/api/bin:/usr/bin")]
	[InlineData(".root/opt/java/bin/java", "")]
	[InlineData(".root/usr/bin/java", "")]
	public void RuntimeLaunchRejectsPackageShadowingOfTheProbeOrCommand(string path, string settings)
	{
		var input = this.WriteJavaLauncher(path, "java", settings);
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input))));
		Assert.Equal(2, error.Code);
		Assert.Contains("runtime=provided", error.Message);
	}

	[Fact]
	public void RuntimeLaunchUsesComponentOverridesBeforeServiceEnvironmentAndAllowsProvided()
	{
		var input = this.WriteJavaLauncher("bin/java", "java", "");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		Assert.Equal(2, Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest)).Code);

		manifest.Components[0]["environment!PATH"] = "/opt/java/bin:/usr/bin";
		var source = Assert.Single(ServicePlanner.Prepare(manifest));
		Assert.Equal("/opt/java/bin:/usr/bin", source.Environment["PATH"]);
		Assert.Equal("/opt/java/bin/java", source.Runtime.Executable);

		input = this.WriteJavaLauncher("bin/java", "/opt/api/bin/java", "runtime=provided");
		var app = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input))));
		Assert.Null(app.Runtime);
		Assert.Equal("/opt/api/bin/java", app.Plan.Entrypoint[0]);
	}

	[Theory]
	[InlineData("tar.gz", "#!/bin/sh\nexit 0\n", "/bin/sh")]
	[InlineData("deb", "#! /usr/bin/env python3\n", "/usr/bin/env")]
	[InlineData("rpm", "#!/usr/bin/env -S python3 -u\n", "/usr/bin/env")]
	[InlineData("rpm", "#!\t/opt/tools/runner -q\n", "/opt/tools/runner")]
	public void NativeLaunchAllowsScriptsWithAnInterpreter(string format, string text, string interpreter)
	{
		var app = Assert.Single(ServicePlanner.Prepare(this.NativeApplication(format, Encoding.UTF8.GetBytes(text))));
		Assert.Null(app.Runtime);
		Assert.Equal(interpreter, app.Libraries.Interpreter);
		Assert.False(app.Libraries.RequiresVerification);
	}

	[Theory]
	[InlineData("tar.gz", "python3", "", "/usr/bin/python3")]
	[InlineData("deb", "python3", "environment!PATH=${missing}", "/usr/bin/env")]
	[InlineData("deb", "-S python3 -u", "environment!PATH=${tools}:/usr/bin", "/opt/tools/python3")]
	[InlineData("rpm", "/opt/tools/python3", "environment!PATH=/bin", "/opt/tools/python3")]
	[InlineData("rpm", "-S ./bin/python3 -u", "", "/opt/demo/bin/python3")]
	public void ScriptMountsProtectTheProgramSelectedByEnv(string format, string command, string settings, string target)
	{
		this.Write(".env", "tools=/opt/tools\n");
		this.Write("local.txt", "config");
		var manifest = this.NativeApplication(format, Encoding.UTF8.GetBytes($"#!/usr/bin/env {command}\n"),
			$"runtime=provided\n{settings}\nfile!{target}=local.txt");
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));
		Assert.Equal(2, error.Code);
		Assert.Contains(target, error.Message);
	}

	[Fact]
	public void ScriptMountsRejectAmbiguousEnvOptions()
	{
		this.Write("local.txt", "config");
		var manifest = this.NativeApplication("tar.gz", "#!/usr/bin/env -S -i python3\n"u8.ToArray(), "file!settings=local.txt");
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));
		Assert.Equal(2, error.Code);
		Assert.Contains("-i", error.Message);
	}

	[Fact]
	public void ScriptMountsHonorTheSearchPathOfEnv()
	{
		this.Write("local.txt", "config");
		var manifest = this.NativeApplication("deb", "#!/usr/bin/env python3\n"u8.ToArray(),
			"environment!PATH=/opt/tools\nfile!/usr/bin/python3=local.txt");
		Assert.Single(ServicePlanner.Prepare(manifest));
	}

	[Theory]
	[InlineData("tar.gz", "plain text")]
	[InlineData("deb", "MZ\0\0windows")]
	[InlineData("rpm", "")]
	[InlineData("rpm", "#!")]
	[InlineData("tar.gz", "#!/bin/sh\r\nexit 0\n")]
	[InlineData("deb", "#!python\n")]
	[InlineData("rpm", "#!/usr/bin/env\n")]
	[InlineData("rpm", "#!/bin/\0sh\n")]
	[InlineData("tar.gz", "#!/../bin/sh\n")]
	[InlineData("deb", "#!/bin/sh/.\n")]
	public void NativeLaunchRejectsUnrecognizedFormatsEvenWithProvidedOrLibraries(string format, string text)
	{
		var manifest = this.NativeApplication(format, Encoding.UTF8.GetBytes(text), "runtime=provided\nlibraries=zlib");
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));
		Assert.Equal(2, error.Code);
		Assert.Contains("/opt/demo/entry", error.Message);
	}

	[Fact]
	public void NativeLaunchRejectsTruncatedInterpreterLines()
	{
		var script = "#!/usr/bin/" + new string('x', 256) + "\n";
		var manifest = this.NativeApplication("rpm", Encoding.UTF8.GetBytes(script));
		Assert.Equal(2, Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest)).Code);
	}

	[Theory]
	[InlineData(24)]
	[InlineData(68)]
	public void NativeLaunchRequiresAnExecutableEntrySegment(int offset)
	{
		var bytes = ElfFixtures.Create(pie: true);
		Array.Clear(bytes, offset, sizeof(int));
		var manifest = this.NativeApplication("tar.gz", bytes);
		Assert.Equal(2, Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest)).Code);
	}

	[Theory]
	[InlineData("/opt/api/bin/missing", "")]
	[InlineData("/opt/api/missing", "")]
	[InlineData("server.js", "environment!PATH=/opt/api:/usr/bin")]
	public void NativeLaunchChecksInstalledProgramsIncludingPathLookups(string command, string settings)
	{
		var input = this.WriteRuntimePackage("api.tar.gz", command, settings, framework: null);
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));
		Assert.Contains("/opt/api/", error.Message);
	}

	private string WriteJavaLauncher(string path, string command, string settings)
	{
		PackageFixtures.Write(Path.Combine(_root, "api.deb"), "api", new Dictionary<string, string>
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["api.service"] = $"[Service]\nWorkingDirectory=/opt/api\nExecStart={command} -jar api.jar\nEnvironment=PATH=/missing\n",
			["api.jar"] = "archive",
			[path] = "#!/bin/sh\nexit 1\n",
		});
		var runtime = command == "java" ? "runtime=java" : "";
		return this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\n[api]\npackage=api.deb\n{runtime}\n{settings}\n");
	}
}
