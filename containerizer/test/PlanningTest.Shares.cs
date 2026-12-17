using System.Linq;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class PlanningTest
{
	[Fact]
	public void SharedDataAllowsMultipleReadersWithoutStartupDependencies()
	{
		var input = this.Write("input.container", """
			name=demo
			version=1.0
			source=.
			[reader]
			template=redis
			settings=port=none;storage=temporary
			data!/logs=Writer:Access
			[writer]
			template=redis
			data!/var/log/site=access
			[observer]
			template=zipkin
			data!/in=writer:access
			""");
		var draft = new ContainerBundleBuilder(new RejectRunner()).Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		var services = ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(draft), make: true));
		var writer = Assert.Single(services[1].Plan.Mounts, mount => mount.Shared);

		Assert.Equal("/var/lib/containerizer/data/demo/.shared/writer/access", writer.Source);
		Assert.True(writer.Owned);
		Assert.False(writer.ReadOnly);
		Assert.Equal("/var/lib/containerizer/data/demo/writer", Assert.Single(services[1].Plan.Mounts, mount => !mount.Shared).Source);
		Assert.True(Assert.Single(services[0].Plan.Mounts, mount => !mount.Shared).Temporary);

		foreach(var source in services.Where(service => service.Plan.Id != "writer"))
		{
			var reader = Assert.Single(source.Plan.Mounts, mount => mount.Shared);
			Assert.Equal(writer.Source, reader.Source);
			Assert.False(reader.Owned);
			Assert.False(reader.Temporary);
			Assert.True(reader.ReadOnly);
			Assert.Null(reader.User);
			Assert.Empty(source.Plan.Dependencies);
		}
	}

	[Theory]
	[InlineData("data!/logs=missing:access")]
	[InlineData("data!/logs=writer:missing")]
	[InlineData("data!/logs=reader:access")]
	[InlineData("data!/logs=/var/log")]
	[InlineData("data!/logs=writer:access:rw")]
	[InlineData("data!/logs=writer:../access")]
	[InlineData("data!/logs=")]
	[InlineData("data!logs=writer:access")]
	[InlineData("data!/../logs=writer:access")]
	[InlineData("data!/data/sub=writer:access")]
	[InlineData("data!/logs=writer:access\nfile!/logs/config=sample.txt")]
	[InlineData("data!/logs=events\ndata!/out=events")]
	[InlineData("data!/logs=events\nsettings=storage=temporary;port=none")]
	public void InvalidSharesFailBeforePublishingTheDraft(string declaration)
	{
		this.Write("sample.txt", "fixture");
		var input = this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\n[reader]\ntemplate=redis\n{declaration}\n[writer]\ntemplate=redis\nsettings=port=none\ndata!/var/log/site=access\n");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var failure = Assert.Throws<ContainerizationException>(() => new ContainerBundleBuilder(new RejectRunner()).Plan(manifest));
		Assert.Equal(2, failure.Code);
		Assert.Contains("reader", failure.Message);
	}
}
