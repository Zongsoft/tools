using System;
using System.IO;
using System.Threading.Tasks;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class PlanningTest
{
	[Theory]
	[InlineData("none", false)]
	[InlineData("19876", true)]
	public void ServiceReferencesUseContainerPortsAndRetainArgumentOrder(string publication, bool planning)
	{
		this.Write("server.template", "version=1\nimage=example.com/team/server\n[ports]\ndefault=127.0.0.1:9876:9876\nadmin=127.0.0.1:8080:8081\n");
		this.Write("client.template", """
			version=1
			image=example.com/team/client
			command=["agent"]

			[settings server]
			reference=./server.template
			argument=-join
			default=REGISTRY

			[settings mode]
			argument=-mode
			default=registry

			[settings namesrv]
			reference=server.template
			port=default
			environment=NAMESRV_ADDR
			argument=-address
			default=registry

			[settings admin]
			reference=server.template
			port=admin
			environment=ADMIN_ADDR
			default=registry
			""");

		var input = this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\n[client]\ntemplate=client.template\nsettings=namesrv=REGISTRY\n[Registry]\ntemplate=server.template\nsettings=port={publication}\n");
		var manifest = ManifestFactory.Create(CreateContext(input), planning);
		var client = ServicePlanner.Prepare(manifest)[0];

		Assert.Equal(["registry"], client.Plan.Dependencies);
		Assert.Equal(["agent", "-join", "registry", "-mode", "registry", "-address", "registry:9876"], client.Plan.Command);
		Assert.Equal("registry:9876", client.Environment["NAMESRV_ADDR"]);
		Assert.Equal("registry:8081", client.Environment["ADMIN_ADDR"]);
		Assert.Equal("REGISTRY", client.Component.Settings["namesrv"]);
		Assert.Null(client.Component["environment!NAMESRV_ADDR"]);
	}

	[Fact]
	public void ServiceReferenceDoesNotPublishANamedPort()
	{
		this.Write("server.template", "version=1\nimage=example.com/team/server\n[ports]\nDefault=127.0.0.1:19000:9000\n");
		this.Write("client.template", "version=1\nimage=example.com/team/client\n[settings upstream]\nreference=server.template\nport=Default\nargument=--connect\ndefault=server\n");
		var input = this.Write("input.container", "name=demo\nversion=1.0\nsource=.\n[server]\ntemplate=server.template\n[client]\ntemplate=client.template\n");
		var sources = ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input)));

		Assert.Equal(0, Assert.Single(sources[0].Plan.Ports).Host);
		Assert.Equal(["--connect", "server:9000"], sources[1].Plan.Command);
	}

	[Fact]
	public void ServiceReferencesMergeComponentDefaultsAndExplicitDependencies()
	{
		this.Write(".settings", "[prometheus]\ntemplate=client.template\nsettings=cache=redis\n[redis]\nsettings=port=none\n");
		this.Write("client.template", "version=1\nimage=example.com/team/client\ndependencies=redis\n[settings cache]\nreference=REDIS\nport=default\nenvironment=ENDPOINT\ndefault=missing\n");
		var client = ServicePlanner.Prepare(this.Create("redis", "prometheus"))[1];
		Assert.Equal("redis:6379", client.Environment["ENDPOINT"]);
		Assert.Equal(["redis"], client.Plan.Dependencies);
	}

	[Fact]
	public void ServiceReferencesPreserveVariablesThroughPlanAndValidateAtMake()
	{
		this.Write("client.template", "version=1\nimage=example.com/team/client\n[settings cache]\nreference=redis\nport=default\nenvironment=ENDPOINT\nrequired=true\n");
		var input = this.Write("input.container", "name=demo\nversion=1.0\nsource=.\n[client]\ntemplate=client.template\nsettings=cache=${target}\n[store]\ntemplate=redis\n");
		var plan = ManifestFactory.Create(CreateContext(input), planning: true);
		var path = new ContainerBundleBuilder(new RejectRunner()).Plan(plan);

		Assert.Equal("${target}", ContainerManifest.Read(path).Components[0].Settings["cache"]);
		var make = ManifestFactory.Create(CreateContext(path), make: true);
		make.Evaluator.SetVariable("target", "store");
		var client = ServicePlanner.Prepare(make)[0];
		Assert.Equal("store:6379", client.Environment["ENDPOINT"]);
		Assert.Equal(["store"], client.Plan.Dependencies);

		make = ManifestFactory.Create(CreateContext(path), make: true);
		make.Evaluator.SetVariable("target", "absent");
		Assert.Equal(2, Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(make)).Code);
	}

	[Theory]
	[InlineData("reference=redis", "cache=missing", "template=redis", "missing")]
	[InlineData("reference=redis", "cache=store:6379", "template=redis", "store:6379")]
	[InlineData("reference=redis", "cache=store", "template=valkey", "redis")]
	[InlineData("reference=redis", "cache=store", "image=redis", "redis")]
	[InlineData("reference=redis\nport=unknown", "cache=store", "template=redis", "unknown")]
	[InlineData("reference=redis\nport=6379", "cache=store", "template=redis", "6379")]
	[InlineData("port=default", "cache=store", "template=redis", "port")]
	[InlineData("reference=redis\nport=", "cache=store", "template=redis", "port")]
	[InlineData("reference=", "cache=store", "template=redis", "reference")]
	[InlineData("reference=${template}", "cache=store", "template=redis", "reference")]
	[InlineData("reference=redis\nport=${name}", "cache=store", "template=redis", "port")]
	public async Task InvalidServiceReferencesRejectDraftAndMakeAsync(string fields, string settings, string target, string detail)
	{
		this.Write("client.template", $"version=1\nimage=example.com/team/client\n[settings cache]\n{fields}\nenvironment=ENDPOINT\n");
		var input = this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\n[client]\ntemplate=client.template\nsettings={settings}\n[store]\n{target}\n");
		var plan = ManifestFactory.Create(CreateContext(input), planning: true);
		var failure = Assert.Throws<ContainerizationException>(() => new ContainerBundleBuilder(new RejectRunner()).Plan(plan));

		Assert.Equal(2, failure.Code);
		Assert.Contains("client", failure.Message, StringComparison.Ordinal);
		Assert.Contains("cache", failure.Message, StringComparison.Ordinal);
		Assert.Contains(detail, failure.Message, StringComparison.Ordinal);
		Assert.False(File.Exists(plan.ManifestPath));

		var make = ManifestFactory.Create(CreateContext(input), make: true);
		var error = await Assert.ThrowsAsync<ContainerizationException>(() => new ContainerBundleBuilder(new RejectRunner()).BuildAsync(make, TestContext.Current.CancellationToken));
		Assert.Equal(failure.Message, error.Message);
	}

	[Theory]
	[InlineData("one", "")]
	[InlineData("two", "[two]\ntemplate=peer.template\nsettings=peer=one\n")]
	public void ServiceReferencesRejectCycles(string name, string extra)
	{
		this.Write("peer.template", "version=1\nimage=example.com/team/peer\n[settings peer]\nreference=peer.template\nargument=-join\n");
		var input = this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\n[one]\ntemplate=peer.template\nsettings=peer={name}\n{extra}");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var failure = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));
		Assert.StartsWith(Properties.Resources.NodeBuilder_8_Message, failure.Message, StringComparison.Ordinal);
	}

	[Fact]
	public void ServiceReferencesRespectInstallationStages()
	{
		this.Write("gateway.template", "version=1\nimage=example.com/team/gateway\nkind=ingress\n");
		this.Write("client.template", "version=1\nimage=example.com/team/client\n[settings upstream]\nreference=gateway.template\nargument=-join\ndefault=gateway\n");
		var input = this.Write("input.container", "name=demo\nversion=1.0\nsource=.\n[client]\ntemplate=client.template\n[gateway]\ntemplate=gateway.template\n");
		var manifest = ManifestFactory.Create(CreateContext(input));
		var failure = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));
		Assert.Equal(Properties.Resources.NodeBuilder_9_Message, failure.Message);
	}

	[Fact]
	public void ServiceReferencesApplyChoicesToServiceNamesAndAllowAnEmptyOverride()
	{
		this.Write("client.template", "version=1\nimage=example.com/team/client\n[settings cache]\nreference=redis\nport=default\nargument=--connect\nvariable=cache_name\nchoices=store;replica\n");
		var input = this.Write("input.container", "name=demo\nversion=1.0\nsource=.\n[client]\ntemplate=client.template\n[store]\ntemplate=redis\n");
		var manifest = ManifestFactory.Create(CreateContext(input));
		manifest.Evaluator.SetVariable("cache_name", "store");
		Assert.Equal(["--connect", "store:6379"], ServicePlanner.Prepare(manifest)[0].Plan.Command);

		manifest.Components[0]["settings"] = "cache=";
		var client = ServicePlanner.Prepare(manifest)[0];
		Assert.Empty(client.Plan.Dependencies);
		Assert.Null(client.Plan.Command);

		manifest.Components[0]["settings"] = "cache=other";
		Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));
	}

	[Fact]
	public void ServiceReferencesRespectOptionalRequiredAndExplicitEnvironmentValues()
	{
		this.Write("client.template", "version=1\nimage=example.com/team/client\n[settings cache]\nreference=redis\nport=default\nenvironment=ENDPOINT\n[settings optional]\nreference=redis\nargument=-optional\n");
		var input = this.Write("input.container", "name=demo\nversion=1.0\nsource=.\n[client]\ntemplate=client.template\nenvironment!ENDPOINT=store\n[store]\ntemplate=redis\n");
		var manifest = ManifestFactory.Create(CreateContext(input));
		var client = ServicePlanner.Prepare(manifest)[0];
		Assert.Equal(["store"], client.Plan.Dependencies);
		Assert.Null(client.Plan.Command);
		Assert.Equal("store:6379", client.Environment["ENDPOINT"]);
		Assert.Equal("store", client.Component["environment!ENDPOINT"]);

		client.Component["settings"] = "cache=other";
		Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));

		this.Write("client.template", "version=1\nimage=example.com/team/client\n[settings peer]\nreference=redis\nargument=-join\nrequired=true\n");
		var plan = ManifestFactory.Create(CreateContext(input), planning: true);
		var peer = ServicePlanner.Prepare(plan)[0];
		Assert.Contains("peer", peer.MissingSettings);
		Assert.Empty(peer.Plan.Dependencies);
		Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input))));
	}
}
