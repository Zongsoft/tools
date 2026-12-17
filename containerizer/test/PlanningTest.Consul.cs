using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class PlanningTest
{
	[Fact]
	public void ConsulAgentsShareTheReleaseAndOnlyPublishTheClientByDefault()
	{
		var services = ServicePlanner.Prepare(this.Create("consul-server", "consul-client"));
		var server = services[0].Plan;
		var client = services[1].Plan;

		Assert.Equal("docker.io/hashicorp/consul", server.Image.Repository);
		Assert.Equal(server.Image.Repository, client.Image.Repository);
		Assert.Matches(@"^\d+\.\d+\.\d+$", server.Image.SourceTag);
		Assert.Equal(server.Image.SourceTag, client.Image.SourceTag);
		Assert.Equal(["agent", "-server", "-bootstrap-expect=1", "-client=0.0.0.0", "-datacenter", "dc1"], server.Command);
		Assert.Equal(["agent", "-client=0.0.0.0", "-retry-join", "consul-server", "-datacenter", "dc1"], client.Command);
		Assert.Empty(server.Dependencies);
		Assert.Equal(["consul-server"], client.Dependencies);
		Assert.Equal(["CMD", "consul", "operator", "raft", "list-peers"], server.Health.Test);
		Assert.Equal(["CMD", "consul", "catalog", "nodes"], client.Health.Test);

		Assert.Equal(0, Assert.Single(server.Ports).Host);
		var port = Assert.Single(client.Ports);
		Assert.Equal("127.0.0.1", port.Address);
		Assert.Equal(8500, port.Host);
		Assert.Equal(8500, port.Container);
		Assert.All(services, service =>
		{
			var data = Assert.Single(service.Plan.Mounts);
			Assert.Equal("/consul/data", data.Target);
			Assert.Equal("consul", data.User);
			Assert.False(data.Temporary);
		});
		Assert.NotEqual(server.Mounts[0].Source, client.Mounts[0].Source);
	}

	[Theory]
	[InlineData("none", 0)]
	[InlineData("18500", 18500)]
	public void ConsulClientJoinsByServiceNameAfterReplay(string publication, int host)
	{
		var input = this.Write("input.container", $"""
			name=demo
			version=1.0
			source=.

			[agent]
			template=consul-client
			settings=server=registry;datacenter=stage;node=agent01;port=none;storage=temporary

			[registry]
			template=consul-server
			settings=port={publication};datacenter=stage;node=server01
			""");
		var plan = ManifestFactory.Create(CreateContext(input), planning: true);
		var path = new ContainerBundleBuilder(new RejectRunner()).Plan(plan);
		var services = ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(path), make: true));
		var client = services[0].Plan;
		var server = services[1].Plan;

		Assert.Equal("registry", services[0].Component.Settings["server"]);
		Assert.Equal(["registry"], client.Dependencies);
		Assert.Equal(["agent", "-client=0.0.0.0", "-retry-join", "registry", "-datacenter", "stage", "-node", "agent01"], client.Command);
		Assert.Equal(["agent", "-server", "-bootstrap-expect=1", "-client=0.0.0.0", "-datacenter", "stage", "-node", "server01"], server.Command);
		Assert.Equal(host, Assert.Single(server.Ports).Host);
		Assert.Equal(0, Assert.Single(client.Ports).Host);
		Assert.True(Assert.Single(client.Mounts).Temporary);
		Assert.False(Assert.Single(server.Mounts).Temporary);
	}

	[Theory]
	[InlineData("")]
	[InlineData("settings=server=\n[consul-server]")]
	[InlineData("settings=server=consul\n[consul]")]
	[InlineData("settings=server=consul-server:8500\n[consul-server]")]
	public void ConsulClientRequiresAServerRole(string declaration)
	{
		var input = this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\n[consul-client]\n{declaration}\n");
		var manifest = ManifestFactory.Create(CreateContext(input), make: true);
		Assert.Equal(2, Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest)).Code);
	}

	[Fact]
	public void ConsulDevelopmentAgentRemainsStandalone()
	{
		var agent = Assert.Single(ServicePlanner.Prepare(this.Create("consul"))).Plan;
		Assert.Equal(["agent", "-dev", "-client=0.0.0.0"], agent.Command);
		Assert.Empty(agent.Dependencies);
		Assert.Equal(8500, Assert.Single(agent.Ports).Host);
		Assert.Equal("/consul/data", Assert.Single(agent.Mounts).Target);
	}
}
