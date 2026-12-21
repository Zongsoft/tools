using System;
using System.IO;
using System.Collections.Generic;

using Zongsoft.Components;
using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class PlanningTest
{
	[Theory]
	[InlineData("api.tar.gz", "java -Xmx256m -Dmode=test")]
	[InlineData("api.deb", "/usr/bin/java -cp lib --add-opens java.base/java.lang=ALL-UNNAMED")]
	[InlineData("api.rpm", "java --module-path=modules --add-modules java.sql")]
	public void JavaEntryStopsAtTheLaunchJarOnDraftReplay(string package, string launcher)
	{
		var command = $"{launcher} -jar ./api.jar -jar settings.jar --module demo";
		var input = this.WriteEntrypointPackage(package, command, "runtime=jre\nfile!bin/settings.jar=local.txt");
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		var draft = builder.Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		var app = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(draft), make: true)));

		Assert.Equal("./api.jar", app.Entry.File);
		Assert.Equal(command.Split(' '), app.Plan.Entrypoint);
		Assert.Single(app.Configuration);
	}

	[Theory]
	[InlineData("java com.example.Main -jar api.jar")]
	[InlineData("java -classpath lib com.example.Main -jar api.jar")]
	[InlineData("java --module demo/Main -jar api.jar")]
	[InlineData("java --source=21 -jar api.jar")]
	[InlineData("java --version -jar api.jar")]
	[InlineData("java -p -jar api.jar")]
	[InlineData("java --add-exports -jar api.jar")]
	[InlineData("java @options -jar api.jar")]
	[InlineData("java -jar @app.jar")]
	[InlineData("java -jar -option.jar")]
	public void JavaEntryRejectsAmbiguousOrNonJarLaunches(string command)
	{
		var input = this.WriteEntrypointPackage("api.deb", command, "runtime=java");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var error = Assert.Throws<ContainerizationException>(() => new ContainerBundleBuilder(new RejectRunner()).Plan(manifest));

		Assert.Equal(2, error.Code);
		Assert.Contains("-jar", error.Message);
		Assert.False(File.Exists(manifest.ManifestPath));
	}

	[Theory]
	[InlineData("x64", "x64")]
	[InlineData("arm64", "aarch64")]
	public void Java8VerifiesTheRuntimeBuildAndLocksTheReleaseVersion(string architecture, string target)
	{
		var input = this.WriteRuntimePackage("api.tar.gz", "java -jar api.jar", "runtime=jre@8", architecture);
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var app = Assert.Single(ServicePlanner.Prepare(manifest));
		var runtime = app.Runtime;

		Assert.Equal("java@8", app.Component["runtime"]);
		Assert.Contains($"OpenJDK8U-jre_{target}_linux_hotspot_8u514b01.tar.gz", runtime.Release.Url);
		Assert.Equal("temurin@8.0.514+1", runtime.Verify("OpenJDK Runtime Environment (Temurin)(build 1.8.0_514-b01)"));
		Assert.Throws<ContainerizationException>(() => runtime.Verify("OpenJDK Runtime Environment (Temurin)(build 1.8.0_514-b02)"));
		Assert.Throws<ContainerizationException>(() => runtime.Verify("OpenJDK 64-Bit Server VM (Temurin)(build 25.514-b01, mixed mode)"));
	}

	[Theory]
	[InlineData("api.tar.gz", "Java", "java -Xmx256m -jar api.jar --flag", "java", "api.jar", "x64")]
	[InlineData("api.deb", "JRE@17", "/usr/bin/java -jar /opt/api/a.jar", "java@17", "/opt/api/a.jar", "arm64")]
	[InlineData("api.rpm", "java@25", "java -jar a.jar", "java@25", "a.jar", "x64")]
	[InlineData("api.rpm", "NODE", "node server.js", "nodejs", "server.js", "arm64")]
	[InlineData("api.tar.gz", "NodeJS@22", "node --enable-source-maps ./server.cjs", "nodejs@22", "./server.cjs", "x64")]
	[InlineData("api.deb", "node@26", "/usr/bin/node server.mjs", "nodejs@26", "server.mjs", "arm64")]
	[InlineData("api.tar.gz", "node@24.5", "node server.js", "nodejs@24.5", "server.js", "x64")]
	[InlineData("api.tar.gz", "java@21.0.8", "java -jar a.jar", "java@21.0.8", "a.jar", "x64")]
	public void RuntimeSelectionIsOfflineAndUsesTheTargetPlatform(string package, string runtime, string entry, string expected, string file, string architecture)
	{
		var path = this.WriteRuntimePackage(package, entry, $"runtime={runtime}", architecture);
		var planning = ManifestFactory.Create(CreateContext(path), planning: true);
		var draft = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache")).Plan(planning);
		var manifest = ManifestFactory.Create(CreateContext(draft), make: true);
		var app = Assert.Single(ServicePlanner.Prepare(manifest));
		var plan = app.Runtime;
		var version = expected.Contains('@') ? expected.Split('@')[1] : plan.Definition.Default;

		Assert.Equal(expected, app.Component["runtime"]);
		Assert.Null(app.Component["runtime-id"]);
		Assert.Equal(file, app.Entry.File);
		Assert.Equal(entry.Split(' '), app.Plan.Entrypoint);
		Assert.StartsWith(version, plan.Release.Version, StringComparison.Ordinal);
		Assert.Equal(64, plan.Release.Hash.Length);
		Assert.StartsWith("https://", plan.Release.Url, StringComparison.Ordinal);
		Assert.Contains(architecture == "arm64" && expected.StartsWith("java", StringComparison.Ordinal) ? "aarch64" : architecture, plan.Release.Url);
		var upstream = app.Component.ResolveUpstream(manifest);
		var recipe = RuntimePlan.GetRecipe(upstream, plan, app.Libraries);

		Assert.Contains(plan.Release.Hash, recipe);
		if(plan.Definition.Name == "nodejs")
			Assert.Contains(upstream.Format == "deb" ? "libatomic1" : "libatomic", recipe);
	}

	[Theory]
	[InlineData("api.tar.gz", "dotnet exec --runtimeconfig other.json api.dll", "dotnet")]
	[InlineData("api.deb", "dotnet --fx-version 99.0.0 api.dll", "dotnet")]
	[InlineData("api.rpm", "dotnet --info api.dll", "dotnet")]
	[InlineData("api.rpm", "/usr/bin/dotnet exec --runtimeconfig other.json api.dll", "provided")]
	[InlineData("api.deb", "dotnet exec --additional-deps extra.json api.dll", "dotnet")]
	[InlineData("api.tar.gz", "dotnet exec --roll-forward Major api.dll", "dotnet")]
	[InlineData("api.deb", "dotnet exec --runtimeconfig=other.json api.dll", "dotnet")]
	[InlineData("api.tar.gz", "dotnet run api.dll", "dotnet")]
	[InlineData("api.deb", "dotnet exec -- api.dll", "dotnet")]
	[InlineData("api.rpm", "dotnet exec", "provided")]
	[InlineData("api.deb", "dotnet --info api.dll", "provided")]
	[InlineData("api.tar.gz", "dotnet -api.dll", "provided")]
	[InlineData("api.rpm", "dotnet exec @api.dll", "provided")]
	[InlineData("api.rpm", "dotnet .dll", "provided")]
	public void DotnetEntryRejectsUnsupportedHostArgumentsBeforePlanningOrMaking(string package, string entry, string runtime)
	{
		this.Write("local.json", "{}");
		var input = this.WriteRuntimePackage(package, entry, $"runtime={runtime}\nfile!other.json=local.json");
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		var planning = ManifestFactory.Create(CreateContext(input), planning: true);
		var error = Assert.Throws<ContainerizationException>(() => builder.Plan(planning));
		Assert.Equal(2, error.Code);
		Assert.Contains("command", error.Message);
		Assert.False(File.Exists(planning.ManifestPath));

		var manifest = ManifestFactory.Create(CreateContext(input), make: true);
		Assert.Equal(2, Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest)).Code);
	}

	[Theory]
	[InlineData("dotnet api.dll --fx-version 99.0.0 extra.dll", "api.dll")]
	[InlineData("dotnet exec ./api.DLL --runtimeconfig other.json extra.dll", "./api.DLL")]
	[InlineData("/usr/bin/dotnet exec /opt/api/api.dll --info", "/opt/api/api.dll")]
	public void DotnetEntryUsesOnlyTheApplicationAssemblyAndKeepsItsArguments(string entry, string file)
	{
		var input = this.WriteRuntimePackage("api.deb", entry, "runtime=aspnet@10.0", framework: "Microsoft.AspNetCore.App");
		var planning = ManifestFactory.Create(CreateContext(input), planning: true);
		var draft = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache")).Plan(planning);
		var source = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(draft), make: true)));

		Assert.Equal(file, source.Entry.File);
		Assert.Equal(new Version(10, 0, 3), source.Runtime.Minimum);
		Assert.Equal(entry.Split(' '), source.Plan.Entrypoint);
	}

	[Theory]
	[InlineData("dotnet", "Microsoft.NETCore.App", "dotnet")]
	[InlineData("NET@10.0", "Microsoft.NETCore.App", "dotnet@10.0")]
	[InlineData("aspnet", "Microsoft.AspNetCore.App", "aspnetcore")]
	[InlineData("AspNetCore@10.0.3", "Microsoft.AspNetCore.App", "aspnetcore@10.0.3")]
	public void FrameworkSelectionIsExplicitAndOnlyTheEntryMetadataSuppliesItsVersion(string value, string framework, string canonical)
	{
		var path = this.WriteRuntimePackage("api.deb", "dotnet ./api.dll", $"runtime={value}", framework: framework);
		var source = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(path))));

		Assert.Equal(canonical, source.Component["runtime"]);
		Assert.Equal(framework, source.Runtime.Definition.Framework);
		Assert.Equal(new Version(10, 0, 3), source.Runtime.Minimum);
	}

	[Theory]
	[InlineData("dotnet api.dll")]
	[InlineData("dotnet api.DLL")]
	[InlineData("/opt/api/api")]
	[InlineData("/opt/api/api --info other.dll")]
	public void BothFrameworkAndAppHostEntriesRequireExplicitAspNetSelection(string entry)
	{
		var path = this.WriteRuntimePackage("api.deb", entry, "", framework: "Microsoft.AspNetCore.App");
		var manifest = ManifestFactory.Create(CreateContext(path));
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));

		Assert.Contains("runtime", error.Message);
		manifest.Components[0]["runtime"] = "aspnet";

		var application = Assert.Single(ServicePlanner.Prepare(manifest));
		Assert.Equal("aspnetcore", application.Runtime.Definition.Name);
		Assert.Equal("dotnet", application.Runtime.Definition.Executable);
		Assert.Equal(entry.Split(' '), application.Plan.Entrypoint);
	}

	[Theory]
	[InlineData("dotnet api.dll", "")]
	[InlineData("dotnet api.dll", "runtime=")]
	[InlineData("dotnet api.dll", "runtime=net@11.0")]
	[InlineData("dotnet api.dll", "runtime=aspnet")]
	[InlineData("dotnet api.dll", "runtime=net@10")]
	[InlineData("dotnet api.dll", "runtime=net@10.0.1")]
	[InlineData("/opt/api/api", "runtime=java")]
	[InlineData("java -jar app.jar", "")]
	[InlineData("java -jar app.jar", "runtime=node")]
	[InlineData("java -jar app.jar", "runtime=java@latest")]
	[InlineData("java -jar app.jar", "runtime=java@21.0.13")]
	[InlineData("java -jar app.jar", "runtime=java@")]
	[InlineData("java -jar app.jar", "runtime=java@21;nodejs")]
	[InlineData("java -jar app.jar", "runtime=java\nruntime-sha256=a")]
	[InlineData("java -jar app.jar", "runtime=java\nruntime-id=temurin@21")]
	[InlineData("java -jar app.jar", "dependences=nginx")]
	[InlineData("java -jar app.jar", "dependences=runtime-10.0.0")]
	[InlineData("java -cp dir main", "runtime=jre")]
	[InlineData("java -jar worker", "runtime=java")]
	[InlineData("node app.js", "")]
	[InlineData("node app.js", "runtime=node@99")]
	[InlineData("node app.js", "runtime=node@24.5.1")]
	[InlineData("py -m worker", "runtime=py")]
	[InlineData("python -m worker", "runtime=cpython")]
	[InlineData("node app.js", "runtime=cpp")]
	[InlineData("node app.js", "runtime=bogus")]
	[InlineData("node app.js", "runtime=provided@22")]
	[InlineData("node -e code", "runtime=node")]
	public void InvalidRuntimeFailsBeforeTheEngine(string entry, string settings)
	{
		var input = this.WriteRuntimePackage("api.tar.gz", entry, settings);
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		var error = Assert.Throws<ContainerizationException>(() => builder.Plan(ManifestFactory.Create(CreateContext(input), planning: true)));

		Assert.Equal(2, error.Code);
	}

	[Theory]
	[InlineData("dotnet api.dll", "Microsoft.NETCore.App")]
	[InlineData("dotnet api.dll", "Microsoft.AspNetCore.App")]
	[InlineData("java -jar api.jar", null)]
	[InlineData("node app.js", null)]
	public void DirectPackageDraftRequiresUserSelectionBeforeMake(string entry, string framework)
	{
		this.WriteRuntimePackage("example.tar.gz", entry, "", framework: framework);
		var messages = new List<string>();
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"), output: value => messages.Add(CommandOutletContent.GetFullText(value)));
		var draft = builder.Plan(this.Create(Path.Combine(_root, "example.tar.gz")));

		Assert.Contains("runtime=", File.ReadAllLines(draft));
		Assert.Contains(messages, message => message.Contains("runtime", StringComparison.Ordinal));
		var incomplete = ManifestFactory.Create(CreateContext(draft), make: true);
		Assert.Equal(2, Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(incomplete)).Code);

		incomplete.Components[0]["runtime"] = "provided";
		Assert.Null(Assert.Single(ServicePlanner.Prepare(incomplete)).Runtime);
	}

	private string WriteRuntimePackage(string package, string entry, string settings, string architecture = "x64", string framework = "Microsoft.NETCore.App")
	{
		var name = package.Split('.')[0];
		var data = new Dictionary<string, string>
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["api.jar"] = "archive",
			["a.jar"] = "archive",
			["app.jar"] = "archive",
			["main.py"] = "script",
			["app.py"] = "script",
			["server.py"] = "script",
			["worker.py"] = "script",
			["app.pyz"] = "archive",
			["api.dll"] = "assembly",
			["api.DLL"] = "other assembly",
			["helper.js"] = "preload",
			["bootstrap.mjs"] = "preload",
			["server.js"] = "script",
			["server.cjs"] = "script",
			["server.mjs"] = "script",
			["app.js"] = "script",
			[name + ".service"] = $"[Service]\nWorkingDirectory=/opt/{name}\nExecStart={entry}\n",
		};

		if(framework != null)
		{
			data["api.runtimeconfig.json"] = $$$$"""{"runtimeOptions":{"framework":{"name":"{{{{framework}}}}","version":"10.0.3"}}}""";
			data["other/api.runtimeconfig.json"] = "invalid unrelated metadata";
		}

		var appHost = entry.Split(' ', 2)[0] == "/opt/api/api";
		PackageFixtures.Write(Path.Combine(_root, package), name, data, architecture, appHost ? new() { ["api"] = ElfFixtures.CreateAppHost("api.dll") } : null);
		return this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\narchitecture={architecture}\n[api]\npackage={package}\n{settings}\n");
	}
}
