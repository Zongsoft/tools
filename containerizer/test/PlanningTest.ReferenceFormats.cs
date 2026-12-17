using System;
using System.Threading.Tasks;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class PlanningTest
{
	[Theory]
	[InlineData("none")]
	[InlineData("13306")]
	public void ReferenceFormatUsesTheInternalAddressAndLocalSettings(string publication)
	{
		this.Write("client.template", """
			version=1
			image=example.com/team/client
			command=["connect"]

			[settings mysql]
			reference=mysql
			port=default
			state=initialized
			format=jdbc:mysql://${address}/${settings:database}?characterEncoding=${settings['db-charset']}
			environment=DATABASE_URL
			argument=--url

			[settings database]
			default=default_db

			[settings db-charset]
			default=UTF-8
			""");

		var input = this.Write("input.container", $$"""
			name=demo
			version=1.0
			source=.
			migration#1={{this.WriteMigration("1.0")}}
			migration#1.provides=store:initialized

			[client]
			template=client.template
			settings=mysql=Store;database=job_stage

			[store]
			template=mysql
			settings=root-password=test;port={{publication}}
			""");
		var manifest = ManifestFactory.Create(CreateContext(input), make: true);
		var client = ServicePlanner.Prepare(manifest)[0];

		const string URL = "jdbc:mysql://store:3306/job_stage?characterEncoding=UTF-8";
		Assert.Equal(URL, client.Environment["DATABASE_URL"]);
		Assert.Equal(["connect", "--url", URL], client.Plan.Command);
		Assert.Equal(["store:initialized"], client.Plan.Dependencies);
		Assert.Equal("Store", client.Component.Settings["mysql"]);
		Assert.Null(client.Component["environment!DATABASE_URL"]);
	}

	[Fact]
	public void ReferenceFormatsAreScopedToTheSelectedServiceAndPort()
	{
		this.Write("server.template", "version=1\nimage=example.com/team/server\n[ports]\ndefault=127.0.0.1:8888:8080\nadmin=127.0.0.1:9999:9090\n");
		const string TEMPLATE = """
			version=1
			image=example.com/team/client

			[settings admin]
			reference=server.template
			port=admin
			format=Host=${host};Port=${port#00000};Database=${settings:database}
			argument=--admin
			default=first

			[settings registry]
			reference=server.template
			format=${host}/${address}
			argument=--registry
			default=second

			[settings database]
			default=main

			[settings optional]
			reference=server.template
			environment=OPTIONAL
			argument=--optional
			format=http://${address}
			default=missing
			""";
		this.Write("client.template", TEMPLATE);
		var input = this.Write("input.container", "name=demo\nversion=1.0\nsource=.\n[client]\ntemplate=client.template\nsettings=optional=\n[first]\ntemplate=server.template\nsettings=admin-port=19090\n[second]\ntemplate=server.template\nsettings=port=none\n");
		var client = ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input)))[0];

		Assert.Equal(["--admin", "Host=first;Port=09090;Database=main", "--registry", "second/second"], client.Plan.Command);
		Assert.Equal(["first", "second"], client.Plan.Dependencies);
		Assert.Equal("", client.Environment["OPTIONAL"]);

		this.Write("client.template", TEMPLATE.Replace("${host}/${address}", "${port}", StringComparison.Ordinal));
		var failure = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input))));
		Assert.Contains("registry.format", failure.Message);
	}

	[Theory]
	[InlineData("${service}")]
	[InlineData("store")]
	public void ReferenceFormatPreservesDraftExpressionsAndLiteralResults(string service)
	{
		this.Write("client.template", """
			version=1
			image=example.com/team/client
			[settings cache]
			reference=redis
			port=default
			format=redis://${address}/${settings:database}
			environment=ENDPOINT
			[settings database]
			required=true
			""");
		var input = this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\n[client]\ntemplate=client.template\nenvironment!ENDPOINT={service}\nsettings=database=${{db}}\n[store]\ntemplate=redis\n");
		var plan = ManifestFactory.Create(CreateContext(input), planning: true);
		var path = new ContainerBundleBuilder(new RejectRunner()).Plan(plan);
		var manifest = ManifestFactory.Create(CreateContext(path), make: true);

		Assert.Equal(service, manifest.Components[0]["environment!ENDPOINT"]);
		Assert.Equal("${db}", manifest.Components[0].Settings["database"]);
		manifest.Evaluator.SetVariable("service", "store");
		manifest.Evaluator.SetVariable("db", @"\${literal}");
		var client = ServicePlanner.Prepare(manifest)[0];

		Assert.Equal("redis://store:6379/${literal}", client.Environment["ENDPOINT"]);
		Assert.Equal("store", client.Component["environment!ENDPOINT"]);
		Assert.Equal("${literal}", client.Component.Settings["database"]);
	}

	[Theory]
	[InlineData("format=${host}")]
	[InlineData("reference=redis\nformat=")]
	[InlineData("reference=redis\nformat=${port}")]
	[InlineData("reference=redis\nformat=${settings:missing}")]
	[InlineData("reference=redis\nformat=${settings['not-found']}")]
	[InlineData("reference=redis\nformat=${settings:host}")]
	[InlineData("reference=redis\nformat=private-format-${settings:secret}-${outside}")]
	[InlineData("reference=redis\nformat=${host")]
	public async Task InvalidReferenceFormatsFailBeforeImageResolutionAsync(string declaration)
	{
		this.Write("client.template", $"version=1\nimage=example.com/team/client\n[settings cache]\n{declaration}\nenvironment=ENDPOINT\ndefault=redis\n[settings secret]\ndefault=private-setting\n");
		var input = this.Write("input.container", "name=demo\nversion=1.0\nsource=.\n[client]\ntemplate=client.template\n[redis]\n");
		var manifest = ManifestFactory.Create(CreateContext(input), make: true);
		manifest.Evaluator.SetVariable("outside", "private-global");
		manifest.Evaluator.SetVariable("missing", "wrong-fallback");
		var failure = await Assert.ThrowsAsync<ContainerizationException>(() => new ContainerBundleBuilder(new RejectRunner()).BuildAsync(manifest, TestContext.Current.CancellationToken));

		Assert.Equal(2, failure.Code);
		Assert.Contains("client", failure.Message);
		Assert.Contains("cache.format", failure.Message);
		Assert.DoesNotContain("private-", failure.ToString());
	}
}
