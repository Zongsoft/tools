using System.IO;
using System.Text.Json;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class PlanningTest
{
	[Fact]
	public void ServiceContractKeepsContinuedArgumentsOutOfIdentityEnvironmentAndSignal()
	{
		const string SERVICE = "\uFEFF[Service]\r\nWorkingDirectory=/opt/company/server/bin\r\n" +
			"ExecStartPre=/usr/bin/echo \\\r\n # skip\r\n; skip\r\n  User=2301 \\\r\n\tEnvironment=IGNORED=1 \\\r\n  KillSignal=SIGINT\r\n" +
			"ExecStart=java -jar \\\r\n# skip\r\n\t./app.jar --mode prod\r\n" +
			"Environment=PATH_SUFFIX=end\\\\\r\nEnvironment=NEXT=present\r\nKillSignal=SIGQUIT\r\n";
		PackageFixtures.Write(Path.Combine(_root, "api.deb"), "api", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			[".application"] = DescribeApplication("java"),
			[MAIN_UNIT] = SERVICE,
			["bin/app.jar"] = "application",
		}, installPath: "/opt/company/server");
		var input = this.Write("input.container", "name=demo\nversion=1.0\nsource=.\n[api]\npackage=api.deb\nruntime=java\n");
		var draft = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache")).Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		var app = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(draft), make: true)));

		Assert.Equal(MAIN_COMMAND.Split(' '), app.Plan.Entrypoint);
		Assert.Equal("12001:12001", app.Plan.User);
		Assert.Equal("SIGQUIT", app.Plan.StopSignal);
		Assert.DoesNotContain("IGNORED", app.Environment.Keys);
		Assert.Equal("end\\", app.Environment["PATH_SUFFIX"]);
		Assert.Equal("present", app.Environment["NEXT"]);
	}

	[Fact]
	public void ServiceContractKeepsOnlyTheEffectiveMainServiceType()
	{
		var input = this.WriteServiceEnvironment("Type=forking\nType=exec\n[Unit]\nType=oneshot", "");
		Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input), planning: true)));
	}

	[Theory]
	[InlineData("Type=oneshot", "oneshot")]
	[InlineData("Type=simple\nType = forking", "forking")]
	[InlineData("Type=\\\n# continued\n oneshot", "oneshot")]
	public void ServiceContractRejectsIncompatibleProcessTypesBeforePlanOrMake(string directives, string type)
	{
		var input = this.WriteServiceEnvironment(directives, "");
		foreach(var planning in new[] { true, false })
		{
			var manifest = ManifestFactory.Create(CreateContext(input), planning: planning, make: !planning);
			var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));
			Assert.Equal(2, error.Code);
			Assert.Contains("Type=" + type, error.Message);
		}
	}

	[Fact]
	public void ServiceContractRejectsUnterminatedContinuations()
	{
		var input = this.WriteServiceEnvironment("ExecStartPost=/usr/bin/echo \\\n# no next argument", "");
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input), planning: true)));

		Assert.Equal(2, error.Code);
		Assert.Contains("continuation", error.Message);
	}

	[Theory]
	[InlineData("api@.service", "/opt/api/program", "service")]
	[InlineData("api.service", "/opt/api/program/", "command")]
	[InlineData("api.service", "/opt/api/program/.", "command")]
	public void ServiceContractRejectsTemplatesAndDirectoryProgramsInHandoff(string service, string program, string field)
	{
		var path = PackageFixtures.Write(Path.Combine(_root, "api.rpm"), "api", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			[".application"] = JsonSerializer.Serialize(new { version = 1, service, directory = ".", command = new[] { program } }),
			[service] = $"[Service]\nWorkingDirectory=/opt/api\nExecStart={program}\n",
			["program"] = "program",
		});

		var error = Assert.Throws<ContainerizationException>(() => PackageReader.Read(path));
		Assert.Equal(2, error.Code);
		Assert.Contains(".application", error.Message);
		Assert.Contains(field, error.Message);
	}
}
