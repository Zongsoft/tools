using System;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class PlanningTest
{
	[Theory]
	[InlineData("java@21.0.13", "java@21.0.13.1")]
	[InlineData("java@21.0.13.1", "java@21.0.13")]
	public void RuntimeRequirementsKeepThreePartVersionsExactDuringPlanningAndReplay(string requirement, string selection)
	{
		var input = this.WriteContract("tar.gz", DescribeApplication(requirement), $"runtime={selection}");
		var planning = ManifestFactory.Create(CreateContext(input), planning: true);
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(planning));
		Assert.Equal(2, error.Code);
		Assert.Contains($"{requirement} / {selection}", error.Message);

		var replay = ManifestFactory.Create(CreateContext(input), make: true);
		replay["stage"] = "complete";
		var component = Assert.Single(replay.Components);
		var release = RuntimeCatalog.Find("java").Releases[("x64", "21.0.13.1+2")];
		component["runtime-id"] = "temurin@" + release.Version;
		component["runtime-sha256"] = release.Hash;
		error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(replay));
		Assert.Equal(2, error.Code);
		Assert.Contains($"{requirement} / {selection}", error.Message);
	}

	[Theory]
	[InlineData("java@21", "java@21.0.13.1")]
	[InlineData("jre@21.0.13.1", "java@21.0")]
	[InlineData("java@21.0.13.1", "jre@21.0.13.1")]
	public void RuntimeRequirementsMatchExactVersionsWithoutBuildNumbers(string requirement, string selection)
	{
		var input = this.WriteContract("deb", DescribeApplication(requirement), $"runtime={selection}");
		var app = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input), planning: true)));
		Assert.StartsWith("21.0.13.1+", app.Runtime.Release.Version, StringComparison.Ordinal);
		var replay = new ContainerManifest { ["stage"] = "complete", ["architecture"] = "x64" };
		app.Component["runtime-id"] = "temurin@" + app.Runtime.Release.Version;
		app.Component["runtime-sha256"] = app.Runtime.Release.Hash;
		Assert.Equal(app.Runtime.Release, RuntimeResolver.Resolve(app, replay, null).Release);
	}
}
