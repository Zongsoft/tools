using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class PlanningTest
{
	[Fact]
	public void RocketMQServicesUseTheSameReleaseAndConnectByDefault()
	{
		var services = ServicePlanner.Prepare(this.Create("rocketmq-namesrv", "rocketmq-broker"));
		var namesrv = services[0].Plan;
		var broker = services[1].Plan;

		Assert.Equal("docker.io/apache/rocketmq", namesrv.Image.Repository);
		Assert.Equal(namesrv.Image.Repository, broker.Image.Repository);
		Assert.Matches(@"^\d+\.\d+\.\d+$", namesrv.Image.SourceTag);
		Assert.Equal(namesrv.Image.SourceTag, broker.Image.SourceTag);
		Assert.Equal(["sh", "mqnamesrv"], namesrv.Command);
		Assert.Equal(["sh", "mqbroker", "--enable-proxy"], broker.Command);
		Assert.Equal(["rocketmq-namesrv"], broker.Dependencies);
		Assert.Equal("rocketmq-namesrv:9876", services[1].Environment["NAMESRV_ADDR"]);

		Assert.Equal(9876, Assert.Single(namesrv.Ports).Host);
		Assert.Equal(10911, Assert.Single(broker.Ports, port => port.Name == "port").Host);
		Assert.Equal(0, Assert.Single(broker.Ports, port => port.Name == "remoting-port").Host);
		Assert.Equal(0, Assert.Single(broker.Ports, port => port.Name == "grpc-port").Host);
		Assert.Contains("/9876", namesrv.Health.Test[^1]);
		Assert.Contains("/10911", broker.Health.Test[^1]);
		Assert.Contains("/8080", broker.Health.Test[^1]);
		Assert.Contains("/8081", broker.Health.Test[^1]);
		Assert.Contains("-nt /proc/1", broker.Health.Test[^1]);
		Assert.Contains("mqadmin clusterList -n \"$NAMESRV_ADDR\"", broker.Health.Test[^1]);

		Assert.Empty(namesrv.Mounts);
		var store = Assert.Single(broker.Mounts);
		Assert.Equal("/home/rocketmq/store", store.Target);
		Assert.Equal("rocketmq", store.User);
		Assert.False(store.Temporary);
	}

	[Theory]
	[InlineData("none", 0)]
	[InlineData("19876", 19876)]
	public void RocketMQBrokerUsesTheNameServerInternalPortAfterReplay(string publication, int host)
	{
		var input = this.Write("input.container", $"""
			name=demo
			version=1.0
			source=.

			[queue]
			template=rocketmq-broker
			settings=namesrv=registry;port=none;grpc-port=18081;storage=temporary

			[registry]
			template=rocketmq-namesrv
			settings=port={publication}
			""");
		var plan = ManifestFactory.Create(CreateContext(input), planning: true);
		var path = new ContainerBundleBuilder(new RejectRunner()).Plan(plan);
		var services = ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(path), make: true));
		var broker = services[0];

		Assert.Equal("registry", broker.Component.Settings["namesrv"]);
		Assert.Equal("registry:9876", broker.Environment["NAMESRV_ADDR"]);
		Assert.Equal(["registry"], broker.Plan.Dependencies);
		Assert.Equal(host, Assert.Single(services[1].Plan.Ports).Host);
		Assert.Equal(0, Assert.Single(broker.Plan.Ports, port => port.Container == 10911).Host);
		Assert.Equal(18081, Assert.Single(broker.Plan.Ports, port => port.Container == 8081).Host);
		Assert.True(Assert.Single(broker.Plan.Mounts).Temporary);
	}

	[Theory]
	[InlineData("")]
	[InlineData("settings=namesrv=\n[rocketmq-namesrv]")]
	[InlineData("settings=namesrv=store\n[store]\ntemplate=redis")]
	public void RocketMQBrokerRequiresANameServer(string declaration)
	{
		var input = this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\n[rocketmq-broker]\n{declaration}\n");
		var manifest = ManifestFactory.Create(CreateContext(input), make: true);
		Assert.Equal(2, Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest)).Code);
	}

	[Fact]
	public void RocketMQDashboardUsesTheNameServerAndEmbeddedProxyByDefault()
	{
		var services = ServicePlanner.Prepare(this.Create("rocketmq-namesrv", "rocketmq-broker", "rocketmq-dashboard"));
		var dashboard = services[2];

		Assert.Equal("docker.io/apacherocketmq/rocketmq-dashboard", dashboard.Plan.Image.Repository);
		Assert.Equal("2.1.0", dashboard.Plan.Image.SourceTag);
		Assert.Equal(["rocketmq-namesrv", "rocketmq-broker"], dashboard.Plan.Dependencies);
		Assert.Equal("rocketmq-namesrv:9876", dashboard.Environment["ROCKETMQ_CONFIG_NAMESRVADDRS"]);
		Assert.Equal("rocketmq-broker:8080", dashboard.Environment["ROCKETMQ_CONFIG_PROXYADDRS"]);
		Assert.Equal("8082", dashboard.Environment["SERVER_PORT"]);
		Assert.Contains("$SERVER_PORT", dashboard.Plan.Health.Test[^1]);
		Assert.Empty(dashboard.Plan.Mounts);

		var port = Assert.Single(dashboard.Plan.Ports);
		Assert.Equal("127.0.0.1", port.Address);
		Assert.Equal(8082, port.Host);
		Assert.Equal(8082, port.Container);
	}

	[Theory]
	[InlineData("none", 0)]
	[InlineData("18080", 18080)]
	public void RocketMQDashboardResolvesRenamedServicesAfterReplay(string publication, int host)
	{
		var input = this.Write("input.container", $"""
			name=demo
			version=1.0
			source=.

			[console]
			template=rocketmq-dashboard
			settings=namesrv=registry;proxy=queue;port=none
			environment!SERVER_PORT=9191

			[queue]
			template=rocketmq-broker
			settings=namesrv=registry;remoting-port={publication};grpc-port=18081

			[registry]
			template=rocketmq-namesrv
			settings=port=none
			""");
		var plan = ManifestFactory.Create(CreateContext(input), planning: true);
		var path = new ContainerBundleBuilder(new RejectRunner()).Plan(plan);
		var services = ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(path), make: true));
		var dashboard = services[0];

		Assert.Equal("registry", dashboard.Component.Settings["namesrv"]);
		Assert.Equal("queue", dashboard.Component.Settings["proxy"]);
		Assert.Equal(["registry", "queue"], dashboard.Plan.Dependencies);
		Assert.Equal("registry:9876", dashboard.Environment["ROCKETMQ_CONFIG_NAMESRVADDRS"]);
		Assert.Equal("queue:8080", dashboard.Environment["ROCKETMQ_CONFIG_PROXYADDRS"]);
		Assert.Equal("9191", dashboard.Environment["SERVER_PORT"]);
		Assert.Contains("$SERVER_PORT", dashboard.Plan.Health.Test[^1]);
		Assert.Equal(0, Assert.Single(dashboard.Plan.Ports).Host);
		Assert.Equal(host, Assert.Single(services[1].Plan.Ports, port => port.Container == 8080).Host);
	}

	[Fact]
	public void RocketMQDashboardAllowsAnExplicitlyEmptyProxy()
	{
		var manifest = this.Create("rocketmq-namesrv", "rocketmq-dashboard");
		manifest.Components[1]["settings"] = "proxy=";
		var dashboard = ServicePlanner.Prepare(manifest)[1];

		Assert.Equal(["rocketmq-namesrv"], dashboard.Plan.Dependencies);
		Assert.Equal("", dashboard.Environment["ROCKETMQ_CONFIG_PROXYADDRS"]);
	}

	[Theory]
	[InlineData("namesrv=;proxy=")]
	[InlineData("namesrv=missing;proxy=")]
	[InlineData("proxy=missing")]
	[InlineData("proxy=rocketmq-namesrv")]
	public void RocketMQDashboardValidatesServiceReferences(string settings)
	{
		var input = this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\n[rocketmq-namesrv]\n[rocketmq-dashboard]\nsettings={settings}\n");
		var manifest = ManifestFactory.Create(CreateContext(input), make: true);
		Assert.Equal(2, Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest)).Code);
	}
}
