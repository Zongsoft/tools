using System.IO;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class PlanningTest
{
	[Theory]
	[InlineData("tar.gz", "dotnet", "dotnet exec ./api.DLL")]
	[InlineData("deb", "aspnet", "dotnet /opt/api/bin/api.DLL")]
	[InlineData("rpm", "aspnetcore", "/opt/api/bin/api")]
	public void FrameworkSettingsRejectDevelopmentConfigurationOnlyForBuiltInRuntimes(string format, string runtime, string command)
	{
		var file = "api." + format;
		var framework = runtime == "dotnet" ? "Microsoft.NETCore.App" : "Microsoft.AspNetCore.App";
		PackageFixtures.Write(Path.Combine(_root, file), "api", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["api.service"] = $"[Service]\nWorkingDirectory=/opt/api/bin\nExecStart={command}\n",
			["bin/api.dll"] = "assembly",
			["bin/api.DLL"] = "assembly",
			["bin/api.runtimeconfig.json"] = $$$$"""{"runtimeOptions":{"framework":{"name":"{{{{framework}}}}","version":"10.0.0"}}}""",
			["bin//api.runtimeconfig.dev.json"] = """{"runtimeOptions":{"rollForward":"Disable"}}""",
		}, binaries: new() { ["bin/api"] = ElfFixtures.CreateAppHost("api.dll") });

		var input = this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\n[api]\npackage={file}\nruntime={runtime}\n");
		foreach(var planning in new[] { true, false })
		{
			var manifest = ManifestFactory.Create(CreateContext(input), planning: planning, make: !planning);
			var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));
			Assert.Equal(2, error.Code);
			Assert.Contains("/opt/api/bin/api.runtimeconfig.dev.json", error.Message);

			manifest.Components[0]["runtime"] = "provided";
			Assert.Null(Assert.Single(ServicePlanner.Prepare(manifest)).Runtime);
		}
	}

	[Theory]
	[InlineData("dotnet", "dotnet exec ./api.dll")]
	[InlineData("aspnet", "dotnet api.dll")]
	[InlineData("provided", "dotnet api.DLL")]
	[InlineData("dotnet", "server")]
	[InlineData("provided", "server")]
	public void FrameworkSettingsProtectDevelopmentConfigurationEvenWhenAbsent(string runtime, string command)
	{
		var name = command == "server" ? "server" : "api";
		var settings = $"runtime={runtime}\nfile!docs/{name}.runtimeconfig.dev.json=local.txt";
		var input = command == "server" ? this.WriteAppHost("api.deb", command, settings) : this.WriteEntrypointPackage("api.deb", command, settings);
		var draft = new ContainerBundleBuilder(new RejectRunner()).Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		var manifest = ManifestFactory.Create(CreateContext(draft), make: true);
		manifest.Components[0][$"file!bin/{name}.runtimeconfig.dev.json"] = "local.txt";
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));
		Assert.Equal(2, error.Code);
		Assert.Contains($"/bin/{name}.runtimeconfig.dev.json", error.Message);
	}

	[Fact]
	public void FrameworkSettingsUseTheResolvedAssemblyWhenTheFileIsALink()
	{
		var input = this.WriteLinkedEntry("dotnet", "dotnet exec current/app.dll", "app.dll", "payload", System.Formats.Tar.TarEntryType.RegularFile);
		this.Write("local.txt", "external");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var source = Assert.Single(ServicePlanner.Prepare(manifest));
		Assert.Equal("current/app.dll", source.Entry.File);
		Assert.Equal("/opt/api/bin/payload.runtimeconfig.json", source.Entry.FrameworkConfiguration);

		manifest.Components[0]["file!bin/payload.runtimeconfig.dev.json"] = "local.txt";
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));
		Assert.Contains("/opt/api/bin/payload.runtimeconfig.dev.json", error.Message);
	}

	[Theory]
	[InlineData("/bin/cat")]
	[InlineData("/usr/bin/cat")]
	public void FrameworkSettingsPreventPackagesFromReplacingTheMetadataReader(string target)
	{
		PackageFixtures.Write(Path.Combine(_root, "api.tar.gz"), "api", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["api.service"] = "[Service]\nWorkingDirectory=/opt/api\nExecStart=dotnet api.dll\n",
			["api.dll"] = "assembly",
			["api.runtimeconfig.json"] = """{"runtimeOptions":{"framework":{"name":"Microsoft.AspNetCore.App","version":"10.0.0"}}}""",
			[".root" + target] = "unrelated",
		});

		var input = this.Write("input.container", "name=demo\nversion=1.0\nsource=.\n[api]\npackage=api.tar.gz\nruntime=aspnet\n");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));
		Assert.Equal(2, error.Code);
		Assert.Contains(target, error.Message);
	}

	[Theory]
	[InlineData("tar.gz", "debian@13", "10[.]0[.]3")]
	[InlineData("deb", "debian@13", "10[.]0[.]3")]
	[InlineData("rpm", "rocky@9", "dotnet-runtime-10.0-10.0.3-*")]
	public void FrameworkSettingsPinOnlyDisabledFrameworksFromTheFirstInstall(string format, string upstream, string patch)
	{
		var input = this.WriteFrameworkPackage(format, "aspnet", "\uFEFF" + """
			{"runtimeOptions":{
				"rollForward":"disable",
				"framework":{"name":"Microsoft.NETCore.App","version":"10.0.3"},
				"frameworks":[{"name":"Microsoft.AspNetCore.App","version":"10.0.1","rollForward":"LatestPatch"}]
			}}
			""");
		var draft = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache")).Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		var app = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(draft), make: true)));
		var distribution = new ContainerManifest().GetDistribution(upstream);
		var recipe = RuntimePlan.GetRecipe(distribution, app.Runtime, null);
		Assert.Contains(patch, recipe);
		Assert.Contains("aspnetcore-runtime-10.0 ", recipe);

		const string HIGHER = "Microsoft.AspNetCore.App 10.0.2 [/shared]\nMicrosoft.NETCore.App 10.0.4 [/shared]\n";
		const string BOTH = HIGHER + "Microsoft.NETCore.App 10.0.3 [/shared]\n";
		var metadata = Dependency("10.0.2", "10.0.2");
		var error = Assert.Throws<ContainerizationException>(() => app.Runtime.Verify(HIGHER, metadata));
		Assert.Contains("Microsoft.NETCore.App 10.0.3", error.Message);
		Assert.Equal("aspnetcore@10.0.2;dotnet@10.0.3", app.Runtime.Verify(BOTH, metadata));

		var manifest = new ContainerManifest { ["stage"] = "complete" };
		app.Component["runtime-id"] = "aspnetcore@10.0.2;dotnet@10.0.4";
		Assert.Equal(2, Assert.Throws<ContainerizationException>(() => RuntimeResolver.Resolve(app, manifest, null)).Code);

		app.Component["runtime-id"] = app.Runtime.Verify(BOTH, metadata);
		var locked = RuntimeResolver.Resolve(app, manifest, null);
		Assert.Equal(app.Component["runtime-id"], locked.Verify(BOTH, metadata));
		Assert.Throws<ContainerizationException>(() => locked.Verify(BOTH + "Microsoft.AspNetCore.App 10.0.3 [/shared]\n", metadata));
		var replay = RuntimePlan.GetRecipe(distribution, locked, null, true);
		Assert.Contains(patch, replay);
		Assert.Contains(format == "rpm" ? "aspnetcore-runtime-10.0-10.0.2-*" : "10[.]0[.]2", replay);
	}

	[Fact]
	public void FrameworkSettingsAllowLocalDisableToOverrideMinor()
	{
		var path = this.WriteFrameworkPackage("deb", "dotnet", """
			{"runtimeOptions":{"rollForward":"Minor","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0","rollForward":"Disable"}}}
			""");
		var runtime = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(path)))).Runtime;

		Assert.Throws<ContainerizationException>(() => runtime.Verify("Microsoft.NETCore.App 10.0.14 [/shared]"));
		Assert.Equal("dotnet@10.0.0", runtime.Verify("Microsoft.NETCore.App 10.0.0 [/shared]"));
		Assert.Contains("10[.]0[.]0", RuntimePlan.GetRecipe(new ContainerManifest().GetDistribution("debian@13"), runtime, null));
	}

	[Theory]
	[InlineData("""{"frameworks":[]}""", "framework")]
	[InlineData("""{"framework":{"name":"Contoso.App","version":"10.0.3"}}""", "framework")]
	[InlineData("""{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.3"},"frameworks":[{"name":"Microsoft.NETCore.App","version":"10.0.4"}]}""", "framework")]
	[InlineData("""{"rollForward":"LatestMajor","framework":{"name":"Microsoft.NETCore.App","version":"10.0.3"}}""", "rollForward")]
	[InlineData("""{"frameworks":[{"name":"Microsoft.NETCore.App","version":"10.0.3","rollForward":"LatestMinor"}]}""", "rollForward")]
	[InlineData("""{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.3","rollForward":true}}""", "rollForward")]
	[InlineData("""{"applyPatches":false,"framework":{"name":"Microsoft.NETCore.App","version":"10.0.3"}}""", "applyPatches")]
	[InlineData("""{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.3","rollForwardOnNoCandidateFx":0}}""", "rollForwardOnNoCandidateFx")]
	[InlineData("""{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.3"},"includedFrameworks":[]}""", "includedFrameworks")]
	[InlineData("""{"includedFrameworks":[{"name":"Microsoft.NETCore.App","version":"10.0.3"}],"frameworks":[{"name":"Microsoft.NETCore.App","version":"10.0.3"}]}""", "includedFrameworks")]
	public void FrameworkSettingsRejectUnsupportedPoliciesBeforePlanningOrMaking(string options, string field)
	{
		var input = this.WriteFrameworkPackage("tar.gz", "dotnet", "{\"runtimeOptions\":" + options + "}");
		var planning = ManifestFactory.Create(CreateContext(input), planning: true);
		var error = Assert.Throws<ContainerizationException>(() => new ContainerBundleBuilder(new RejectRunner()).Plan(planning));
		Assert.Equal(2, error.Code);
		Assert.Contains(field, error.Message);
		Assert.False(File.Exists(planning.ManifestPath));

		var manifest = ManifestFactory.Create(CreateContext(input), make: true);
		Assert.Contains(field, Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest)).Message);
	}

	[Theory]
	[InlineData("dIsAbLe", null, true)]
	[InlineData("Minor", null, false)]
	[InlineData("Major", "Disable", true)]
	[InlineData("Disable", "latestPatch", false)]
	public void FrameworkSettingsUseTheEffectiveEnvironmentForEveryFramework(string service, string selection, bool exact)
	{
		var input = this.WriteFrameworkPackage("deb", "aspnet", """
			{"runtimeOptions":{
				"rollForward":"Disable",
				"framework":{"name":"Microsoft.NETCore.App","version":"10.0.3","rollForward":"Minor"},
				"frameworks":[{"name":"Microsoft.AspNetCore.App","version":"10.0.1"}]
			}}
			""", service, selection);
		var draft = new ContainerBundleBuilder(new RejectRunner()).Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		var app = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(draft), make: true)));
		var recipe = RuntimePlan.GetRecipe(new ContainerManifest().GetDistribution("debian@13"), app.Runtime, null);

		Assert.Equal(selection ?? service, app.Environment["DOTNET_ROLL_FORWARD"]);
		Assert.Equal(exact, recipe.Contains("10[.]0[.]1"));
		Assert.Equal(exact, recipe.Contains("10[.]0[.]3"));

		const string HIGHER = "Microsoft.AspNetCore.App 10.0.9 [/shared]\nMicrosoft.NETCore.App 10.0.9 [/shared]\n";
		const string BOTH = HIGHER + "Microsoft.AspNetCore.App 10.0.1 [/shared]\nMicrosoft.NETCore.App 10.0.3 [/shared]\n";
		var identity = exact ? "aspnetcore@10.0.1;dotnet@10.0.3" : "aspnetcore@10.0.9;dotnet@10.0.9";
		var metadata = exact ? Dependency("10.0.1", "10.0.3") : Dependency("10.0.9", "10.0.9");
		Assert.Equal(identity, app.Runtime.Verify(BOTH, metadata));

		var replay = new ContainerManifest { ["stage"] = "complete" };
		app.Component["runtime-id"] = identity;
		Assert.Equal(identity, RuntimeResolver.Resolve(app, replay, null).Verify(BOTH, metadata));

		if(exact)
		{
			Assert.Throws<ContainerizationException>(() => app.Runtime.Verify(HIGHER, metadata));
			Assert.Throws<ContainerizationException>(() => app.Runtime.Verify(BOTH, Dependency("10.0.1", "10.0.1")));
			app.Component["runtime-id"] = "aspnetcore@10.0.1;dotnet@10.0.9";
			Assert.Throws<ContainerizationException>(() => RuntimeResolver.Resolve(app, replay, null));
		}
	}

	[Fact]
	public void FrameworkSettingsEmptyManifestPolicyRestoresTheFilePolicy()
	{
		var input = this.WriteFrameworkPackage("rpm", "dotnet", """
			{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.3","rollForward":"Minor"}}}
			""", "Disable", "");
		var app = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input), make: true)));
		Assert.Empty(app.Environment["DOTNET_ROLL_FORWARD"]);
		Assert.Equal("dotnet@10.0.9", app.Runtime.Verify("Microsoft.NETCore.App 10.0.9 [/shared]"));
	}

	[Fact]
	public void FrameworkSettingsLeaveProvidedRuntimePoliciesToTheImage()
	{
		var input = this.WriteFrameworkPackage("deb", "provided", """
			{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.3"}}}
			""", "LatestMajor");
		var app = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input), make: true)));
		Assert.Null(app.Runtime);
		Assert.Equal("LatestMajor", app.Environment["DOTNET_ROLL_FORWARD"]);
	}

	[Theory]
	[InlineData("Major", null)]
	[InlineData("Minor", "LatestMinor")]
	[InlineData("Disable", "LatestMajor")]
	[InlineData("Disable", "unknown")]
	public void FrameworkSettingsRejectUnsupportedEnvironmentPolicies(string service, string selection)
	{
		var input = this.WriteFrameworkPackage("rpm", "dotnet", """
			{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.3"}}}
			""", service, selection);

		foreach(var planning in new[] { true, false })
		{
			var manifest = ManifestFactory.Create(CreateContext(input), planning: planning, make: !planning);
			var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));
			Assert.Equal(2, error.Code);
			Assert.Contains("DOTNET_ROLL_FORWARD", error.Message);
		}
	}

	[Theory]
	[InlineData("Disable")]
	[InlineData("LatestMajor")]
	public void FrameworkSettingsEvaluatePolicyVariablesWhenMaking(string value)
	{
		var input = this.WriteFrameworkPackage("tar.gz", "dotnet", """
			{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.3"}}}
			""", "Major", "${framework_policy}");
		var draft = new ContainerBundleBuilder(new RejectRunner()).Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		Assert.Contains("${framework_policy}", File.ReadAllText(draft));

		this.Write(".env", $"framework_policy={value}\n");
		var manifest = ManifestFactory.Create(CreateContext(draft), make: true);

		if(value == "Disable")
		{
			var runtime = Assert.Single(ServicePlanner.Prepare(manifest)).Runtime;
			Assert.Throws<ContainerizationException>(() => runtime.Verify("Microsoft.NETCore.App 10.0.4 [/shared]"));
		}
		else
			Assert.Contains("DOTNET_ROLL_FORWARD", Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest)).Message);
	}

	[Fact]
	public void FrameworkSettingsUseAvailableManifestVariablesWithoutChangingTheDraft()
	{
		this.Write(".env", "framework_policy=Disable\n");
		var input = this.WriteFrameworkPackage("deb", "dotnet", """
			{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.3"}}}
			""", "Major", "${framework_policy}");
		var app = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input), planning: true)));
		Assert.Empty(app.MissingSettings);
		Assert.Equal("${framework_policy}", app.Component["environment!DOTNET_ROLL_FORWARD"]);
		Assert.Throws<ContainerizationException>(() => app.Runtime.Verify("Microsoft.NETCore.App 10.0.4 [/shared]"));
	}

	[Fact]
	public void FrameworkSettingsLeaveServiceValuesLiteralAndMatchEnvironmentNamesExactly()
	{
		const string CONFIG = """{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.3"}}}""";
		this.Write(".env", "framework_policy=Disable\n");
		var input = this.WriteFrameworkPackage("deb", "dotnet", CONFIG, "${framework_policy}");
		var planning = ManifestFactory.Create(CreateContext(input), planning: true);
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(planning));
		Assert.Contains("DOTNET_ROLL_FORWARD", error.Message);

		input = this.WriteFrameworkPackage("deb", "dotnet", CONFIG);
		File.AppendAllText(input, "environment!dotnet_roll_forward=${framework_policy}\n");
		var app = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input), planning: true)));
		Assert.Equal("dotnet@10.0.4", app.Runtime.Verify("Microsoft.NETCore.App 10.0.4 [/shared]"));
	}

	private static RuntimePlan.FrameworkMetadata Dependency(string version, string minimum) =>
		new($"/shared/{version}/Microsoft.AspNetCore.App.runtimeconfig.json",
			$$$$"""{"runtimeOptions":{"rollForward":"LatestPatch","framework":{"name":"Microsoft.NETCore.App","version":"{{{{minimum}}}}"}}}""");

	private string WriteFrameworkPackage(string format, string runtime, string config, string service = null, string selection = null)
	{
		var file = "api." + format;
		var environment = service == null ? "" : $"Environment=DOTNET_ROLL_FORWARD={service}\n";
		var settings = selection == null ? "" : $"environment!DOTNET_ROLL_FORWARD={selection}\n";
		PackageFixtures.Write(Path.Combine(_root, file), "api", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["api.service"] = $"[Service]\nWorkingDirectory=/opt/api\nExecStart=dotnet api.dll\n{environment}",
			["api.dll"] = "assembly",
			["api.runtimeconfig.json"] = config,
		});
		return this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\n[api]\npackage={file}\nruntime={runtime}\n{settings}");
	}
}
