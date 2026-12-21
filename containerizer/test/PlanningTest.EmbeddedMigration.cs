using System.IO;
using System.Collections.Generic;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class PlanningTest
{
	[Theory]
	[InlineData("api.tar.gz")]
	[InlineData("api.deb")]
	[InlineData("api.rpm")]
	public void EmbeddedMigrationRejectsApplicationPackagesDuringPlanAndMake(string package)
	{
		const string PREFIX = ".migration/bootstrap(migrate)@1.0.0_linux-x64";
		this.WriteMigrationApplication(package, new()
		{
			[PREFIX + ".tar.gz"] = "archive",
			[PREFIX + ".sh"] = "script",
		});
		var input = this.Write("input.container", $"""
			name=demo
			version=1.0
			source=.
			[api]
			package={package}
			""");

		foreach(var planning in new[] { true, false })
		{
			var error = Assert.Throws<ContainerizationException>(() => ManifestFactory.Create(CreateContext(input), planning: planning, make: !planning));
			Assert.Equal(2, error.Code);
			Assert.Contains(package, error.Message);
			Assert.Contains("/opt/zongsoft/server/" + PREFIX, error.Message);
			Assert.Contains("migration#N", error.Message);
		}
	}

	[Theory]
	[InlineData("api.tar.gz", ".root/opt/zongsoft/server/.migration/bootstrap(migrate)@1.0_linux-x64.sh")]
	[InlineData("api.tar.gz", ".root/opt//zongsoft/server//.migration//bootstrap(migrate)@1.0_linux-x64.tar.gz")]
	[InlineData("api.deb", ".migration/bootstrap(migrate)@1.0_linux-x64.tar.gz")]
	[InlineData("api.rpm", ".migration/bootstrap(migrate)@1.0_linux-x64.sh")]
	public void EmbeddedMigrationRejectsSingleArtifactsWhenSelectingPackages(string package, string entry)
	{
		this.WriteMigrationApplication(package, new() { [entry] = "fixture" });
		var error = Assert.Throws<ContainerizationException>(() => PackageReader.Select(_root, "api", null, "x64"));
		Assert.Equal(2, error.Code);
		Assert.Contains("migration#N", error.Message);
	}

	[Fact]
	public void EmbeddedMigrationIsCheckedAgainWhenMakingADraftWithStandaloneMigration()
	{
		const string ARCHIVE = "demo(migrate)@1.0_linux-x64.tar.gz";
		this.WriteMigrationApplication("api.tar.gz", new()
		{
			[".migration/README.md"] = "notes",
			[".migration/notes.sh"] = "unrelated",
			[".migration-backup/" + ARCHIVE] = "backup",
			[".Migration/" + ARCHIVE] = "different case",
			["data/.migration/" + ARCHIVE] = "nested",
			[".root/opt/another/.migration/" + ARCHIVE] = "outside",
		});
		var input = this.Write("input.container", $"""
			name=demo
			version=1.0
			source=.
			migration#1={this.WriteMigration("1.0")}
			[api]
			package=api.tar.gz
			""");
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		var draft = builder.Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		Assert.Single(ManifestFactory.Create(CreateContext(draft), make: true).Migrations);

		this.WriteMigrationApplication("api.tar.gz", new() { [".migration/" + ARCHIVE] = "archive" });
		var error = Assert.Throws<ContainerizationException>(() => ManifestFactory.Create(CreateContext(draft), make: true));
		Assert.Equal(2, error.Code);
		Assert.Contains("migration#N", error.Message);
	}

	private void WriteMigrationApplication(string package, Dictionary<string, string> entries)
	{
		const string ROOT = "/opt/zongsoft/server";
		entries.Add(".bindings", """{"version":1,"bindings":[],"sites":[]}""");
		entries.Add("api.service", $"[Service]\nWorkingDirectory={ROOT}/bin\nExecStart={ROOT}/bin/server\n");
		entries.Add("bin/server", "#!/bin/sh\nexit 0\n");
		PackageFixtures.Write(Path.Combine(_root, package), "api", entries, installPath: ROOT);
	}
}
