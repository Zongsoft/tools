using System.IO;
using System.Threading.Tasks;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class PlanningTest
{
	[Theory]
	[InlineData("", "SIGTERM")]
	[InlineData("KillSignalOther=unsupported", "SIGTERM")]
	[InlineData("[Install]\nKillSignal=ignored", "SIGTERM")]
	[InlineData("KillSignal = \tSIGINT  ", "SIGINT")]
	[InlineData("KillSignal=usr1", "SIGUSR1")]
	[InlineData("KillSignal=sigquit", "SIGQUIT")]
	[InlineData("KillSignal=15", "SIGTERM")]
	[InlineData("KillSignal=31", "SIGSYS")]
	[InlineData("KillSignal=34", "SIGRTMIN")]
	[InlineData("KillSignal=64", "SIGRTMAX")]
	[InlineData("KillSignal=SIGRTMIN+3", "SIGRTMIN+3")]
	[InlineData("KillSignal=SIGRTMAX-30", "SIGRTMIN")]
	[InlineData("KillSignal=rtmax-28", "SIGRTMIN+2")]
	[InlineData("KillSignal=RTMIN+16", "SIGRTMAX-14")]
	public void MainServiceStopSignalIsNormalizedOnPlanningAndReplay(string directive, string expected)
	{
		var input = this.WriteUserPackage("api.deb", directive, "");
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		var planning = ManifestFactory.Create(CreateContext(input), planning: true);
		Assert.Equal(expected, Assert.Single(ServicePlanner.Prepare(planning)).Plan.StopSignal);
		var draft = builder.Plan(planning);
		var replay = ManifestFactory.Create(CreateContext(draft), make: true);
		Assert.Equal(expected, Assert.Single(ServicePlanner.Prepare(replay)).Plan.StopSignal);
	}

	[Theory]
	[InlineData("KillSignal")]
	[InlineData("KillSignal SIGINT")]
	[InlineData("KillSignal\tSIGINT")]
	[InlineData("KillSignal=  ")]
	[InlineData("KillSignal=SIGINT\nKillSignal=SIGINT")]
	[InlineData("KillSignal=\n[Service]\nKillSignal=SIGINT")]
	[InlineData("KillSignal=SIGTERM\n[Service]\nKillSignal=SIGINT")]
	[InlineData("KillSignal=SIGTERM extra")]
	[InlineData("KillSignal=SIGUNKNOWN")]
	[InlineData("KillSignal=SIG9")]
	[InlineData("KillSignal=SIGRTMIN-1")]
	[InlineData("KillSignal=SIGRTMAX-31")]
	[InlineData("KillSignal=RTMIN+31")]
	[InlineData("KillSignal=0")]
	[InlineData("KillSignal=-1")]
	[InlineData("KillSignal=32")]
	[InlineData("KillSignal=33")]
	[InlineData("KillSignal=65")]
	public async Task InvalidMainServiceStopSignalFailsBeforePublishingOrOpeningTheEngineAsync(string directive)
	{
		var input = this.WriteUserPackage("api.rpm", directive, "");
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		var planning = ManifestFactory.Create(CreateContext(input), planning: true);
		var error = Assert.Throws<ContainerizationException>(() => builder.Plan(planning));
		Assert.Equal(2, error.Code);
		Assert.Contains("KillSignal", error.Message);
		Assert.False(File.Exists(planning.ManifestPath));

		var make = ManifestFactory.Create(CreateContext(input), make: true);
		error = await Assert.ThrowsAsync<ContainerizationException>(() => builder.BuildAsync(make, TestContext.Current.CancellationToken));
		Assert.Equal(2, error.Code);
		Assert.Contains("KillSignal", error.Message);
	}
}
