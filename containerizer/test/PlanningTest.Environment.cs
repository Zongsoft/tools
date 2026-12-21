using System.IO;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class PlanningTest
{
	[Fact]
	public void ServiceEnvironmentResetKeepsManifestOverridesAndLastAssignments()
	{
		var input = this.WriteServiceEnvironment("""
			Environment=OLD=old REMOVED=discarded
			Environment=
			Environment =    MODE=second	'MODE=third' SERVICE=
			Environment=MODE=last PROFILE=unit
			""", "environment!PROFILE=manifest\nenvironment!OLD=retained");
		var source = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input), planning: true)));
		Assert.Equal(4, source.Environment.Count);
		Assert.Equal("last", source.Environment["MODE"]);
		Assert.Equal("", source.Environment["SERVICE"]);
		Assert.Equal("manifest", source.Environment["PROFILE"]);
		Assert.Equal("retained", source.Environment["OLD"]);
	}

	[Theory]
	[InlineData("Environment=KEEP=old\nEnvironment=\nEnvironment=KEEP=new", "new")]
	[InlineData("Environment=KEEP=one KEEP=two", "two")]
	[InlineData("Environment=KEEP=one\nEnvironment=KEEP=", "")]
	[InlineData("Environment=   'KEEP=中文 测试'   ", "中文 测试")]
	[InlineData("Environment=KEEP='wrong'", null)]
	[InlineData("Environment=KEEP=\"two words\"", null)]
	[InlineData("Environment=\"KEEP=bad\"OTHER=more", null)]
	[InlineData("Environment='KEEP=unfinished", null)]
	[InlineData("Environment=\"KEEP=trailing \"", null)]
	[InlineData("Environment='KEEP= leading'", null)]
	[InlineData("Environment=KEEP=one orphan", null)]
	[InlineData("Environment=KEEP=one\\\nMORE=value", null)]
	[InlineData(@"Environment=KEEP=one\q", null)]
	[InlineData("Environment=KEEP=%i", null)]
	[InlineData("Environment=KEEP=ok 1KEY=value", null)]
	[InlineData("Environment=BAD-NAME=value", null)]
	[InlineData("Environment=BAD.NAME=value", null)]
	[InlineData("Environment==value", null)]
	[InlineData("Environment=BRANCH=one branch=two", null)]
	[InlineData("Environment=profile=unit", null)]
	[InlineData("Environment=BAD\nEnvironment=\nEnvironment=KEEP=ok", null)]
	[InlineData("EnvironmentFile=-/etc/host.env", null)]
	[InlineData("PassEnvironment=HOST", null)]
	[InlineData("UnsetEnvironment=HOST", null)]
	public void ServiceEnvironmentValidatesAssignmentsBeforePublishingADraft(string directives, string expected)
	{
		var input = this.WriteServiceEnvironment(directives, "environment!PROFILE=override");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));

		if(expected != null)
		{
			var draft = builder.Plan(manifest);
			var source = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(draft), make: true)));
			Assert.Equal(expected, source.Environment["KEEP"]);
			return;
		}

		var error = Assert.Throws<ContainerizationException>(() => builder.Plan(manifest));
		Assert.Equal(2, error.Code);
		Assert.Contains("Environment", error.Message);
		Assert.Contains("api.service", error.Message);
		Assert.False(File.Exists(manifest.ManifestPath));
	}

	[Theory]
	[InlineData("java", "java -jar api.jar", "JAVA_HOME")]
	[InlineData("python", "python app.py", "PYTHONHOME")]
	[InlineData("dotnet", "dotnet api.dll", "DOTNET_ROOT")]
	[InlineData("aspnet", "dotnet api.dll", "DOTNET_ROOT_X64")]
	public void RuntimeHomesEvaluateAvailableSettingsAndDeferMissingOnes(string runtime, string command, string name)
	{
		var input = this.WriteEntrypointPackage("api.deb", command, $"runtime={runtime}\nenvironment!{name}=" + "${selected_home}");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		Assert.Contains("environment!" + name, Assert.Single(ServicePlanner.Prepare(manifest)).MissingSettings);

		this.Write(".env", "selected_home=/opt/other\n");
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input), planning: true)));
		Assert.Contains(name, error.Message);
		Assert.DoesNotContain("/opt/other", error.Message);
	}

	[Theory]
	[InlineData("python", "python -m app", true, true)]
	[InlineData("provided", "python3 -m app", true, true)]
	[InlineData("python", "python -P -m app", true, false)]
	[InlineData("provided", "python -E -m app", false, false)]
	[InlineData("python", "python -I -m app", false, false)]
	[InlineData("python", "python app.py", false, false)]
	public void PythonModuleSettingsAreIndependentOfFileMounts(string runtime, string command, bool path, bool safe)
	{
		var input = this.WriteEntrypointPackage("api.tar.gz", command, "runtime=" + runtime +
			"\nenvironment!PYTHONPATH=${vendor_path}\nenvironment!PYTHONSAFEPATH=${safe_path}");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var source = Assert.Single(ServicePlanner.Prepare(manifest));
		Assert.Equal(path, source.MissingSettings.Contains("environment!PYTHONPATH"));
		Assert.Equal(safe, source.MissingSettings.Contains("environment!PYTHONSAFEPATH"));

		manifest.Components[0]["file!settings.json"] = "local.txt";
		var mounted = Assert.Single(ServicePlanner.Prepare(manifest));
		Assert.Equal(source.MissingSettings, mounted.MissingSettings);
	}

	[Theory]
	[InlineData("python", "python -m app")]
	[InlineData("provided", "python -m app")]
	public void PythonModuleSearchPathsEvaluateSettingsWithoutChangingDrafts(string runtime, string command)
	{
		var input = this.WriteEntrypointPackage("api.tar.gz", command, "runtime=" + runtime +
			"\nenvironment!PYTHONPATH=${vendor_path}\nenvironment!PYTHONSAFEPATH=${safe_path}\nfile!bin/app.py=local.txt\nfile!vendor/app.py=local.txt");
		var planning = ManifestFactory.Create(CreateContext(input), planning: true);
		var source = Assert.Single(ServicePlanner.Prepare(planning));
		Assert.Contains("environment!PYTHONPATH", source.MissingSettings);
		Assert.Contains("environment!PYTHONSAFEPATH", source.MissingSettings);

		this.Write(".env", "vendor_path=/opt/other\nsafe_path=1\n");
		var draft = new ContainerBundleBuilder(new RejectRunner()).Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		Assert.Contains("${vendor_path}", File.ReadAllText(draft));
		Assert.DoesNotContain("/opt/other", File.ReadAllText(draft));
		Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(draft), make: true)));

		this.Write(".env", "vendor_path=/opt/zongsoft/api/vendor\nsafe_path=1\n");
		foreach(var plan in new[] { true, false })
		{
			var manifest = ManifestFactory.Create(CreateContext(draft, "--output:changed"), planning: plan, make: !plan);
			Assert.Contains("/vendor/app.py", Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest)).Message);
		}
	}

	private string WriteServiceEnvironment(string directives, string settings)
	{
		PackageFixtures.Write(Path.Combine(_root, "api.deb"), "api", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["api.service"] = $"[Service]\nWorkingDirectory=/opt/api\nExecStart=/opt/api/server\n{directives}\n",
			["server"] = "#!/bin/sh\nexit 0\n",
		}, installPath: "/opt/api");
		return this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\n[api]\npackage=api.deb\n{settings}\n");
	}
}
