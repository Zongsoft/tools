using System;
using System.IO;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class PlanningTest
{
	[Fact]
	public void ImageDependenciesSurvivePlanningAndResolveForwardReferences()
	{
		var input = this.Write("input.container", $"""
			name=demo
			version=1.0
			source=.
			migration#1={this.WriteMigration("1.0")}
			migration#1.provides=store:initialized

			[api]
			image=team/api:1
			dependencies=worker:healthy;store;worker

			[worker]
			image=team/worker:1
			dependencies=store:initialized

			[store]
			template=mysql
			settings=root-password=test;port=none
			""");
		var draft = new ContainerBundleBuilder(new RejectRunner()).Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		var manifest = ManifestFactory.Create(CreateContext(draft), make: true);
		var sources = ServicePlanner.Prepare(manifest);

		Assert.Equal("worker:healthy;store;worker", manifest.Components[0]["dependencies"]);
		Assert.Null(manifest.Components[0]["dependences"]);
		Assert.Equal(["worker", "store"], sources[0].Plan.Dependencies);
		Assert.Equal(["store:initialized"], sources[1].Plan.Dependencies);
		Assert.Null(sources[1].Plan.Health.Test);
	}

	[Theory]
	[InlineData("missing", "", "missing")]
	[InlineData("api", "", "api → api")]
	[InlineData("worker", "dependencies=api:healthy", "api → worker → api")]
	[InlineData("worker:ready", "", "worker:ready")]
	[InlineData("worker:initialized", "", "worker:initialized")]
	[InlineData("redis:initialized", "", "redis:initialized")]
	public void InvalidImageDependenciesAreRejectedBeforeWritingTheDraft(string dependency, string worker, string detail)
	{
		var input = this.Write("input.container", $"""
			name=demo
			version=1.0
			source=.
			[api]
			image=team/api:1
			dependencies={dependency}
			[worker]
			image=team/worker:1
			{worker}
			[redis]
			""");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var error = Assert.Throws<ContainerizationException>(() => new ContainerBundleBuilder(new RejectRunner()).Plan(manifest));

		Assert.Equal(2, error.Code);
		Assert.Contains(detail, error.Message);
		Assert.False(File.Exists(manifest.ManifestPath));
	}

	[Fact]
	public void InitializedReferenceRetainsItsPortAndMigrationAcrossReplay()
	{
		this.Write("client.template", """
			version=1
			image=example.com/team/client
			dependencies=store

			[settings database]
			reference=mysql
			state=initialized
			port=default
			environment=DATABASE
			""");

		var input = this.Write("input.container", $"""
			name=demo
			version=1.0
			source=.
			migration#7.provides=store:initialized
			migration#7={this.WriteMigration("1.0")}
			migration#7.dependencies=store:healthy;redis

			[client]
			template=client.template
			settings=database=Store

			[store]
			template=mysql
			settings=root-password=test;port=13306

			[redis]
			""");
		var plan = ManifestFactory.Create(CreateContext(input), planning: true);
		var draft = new ContainerBundleBuilder(new RejectRunner()).Plan(plan);
		var manifest = ManifestFactory.Create(CreateContext(draft), make: true);
		var client = ServicePlanner.Prepare(manifest)[0];

		Assert.Contains("migration#1.provides=store:initialized", File.ReadAllText(draft));
		Assert.Equal(["store:healthy", "redis"], Assert.Single(manifest.Migrations).Dependencies);
		Assert.Equal(["store:initialized"], client.Plan.Dependencies);
		Assert.Equal("store:3306", client.Environment["DATABASE"]);
		Assert.Throws<ContainerizationException>(() => ManifestFactory.Create(CreateContext(draft, "--migration:" + _root), make: true));
	}

	[Fact]
	public void ComponentCanOverrideAnInitializedReferenceToAnExistingDatabase()
	{
		this.Write("client.template", "version=1\nimage=example.com/team/client\n[settings cache]\nreference=redis\nstate=initialized\nargument=--host\ndefault=redis\n");
		var input = this.Write("input.container", "name=demo\nversion=1.0\nsource=.\n[client]\ntemplate=client.template\ndependencies=redis:healthy\n[redis]\n");
		var client = ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input)))[0];

		Assert.Equal(["redis"], client.Plan.Dependencies);
		Assert.Equal(["--host", "redis"], client.Plan.Command);
	}

	[Theory]
	[InlineData("state=healthy")]
	[InlineData("reference=redis\nstate=running")]
	[InlineData("reference=redis\nstate=")]
	[InlineData("reference=redis\nstate=${status}")]
	public void ReferenceStateMustBeLiteralAndSupported(string declaration)
	{
		this.Write("client.template", $"version=1\nimage=example.com/team/client\n[settings cache]\nargument=--host\n{declaration}\n");
		var input = this.Write("input.container", "name=demo\nversion=1.0\nsource=.\n[client]\ntemplate=client.template\n[redis]\n");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		Assert.Equal(2, Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest)).Code);
	}

	[Theory]
	[InlineData("redis:initialized", "")]
	[InlineData("redis:running", "")]
	[InlineData("redis:", "")]
	[InlineData("redis:healthy:initialized", "")]
	[InlineData("redis", "migration#1.provides=redis:healthy")]
	[InlineData("redis", "migration#1.provides=no-such-service:initialized")]
	[InlineData("redis", "migration#1.dependencies=redis:failed")]
	[InlineData("redis", "migration#1.dependencies=redis:initialized")]
	[InlineData("redis", "migration#1.dependencies=missing")]
	[InlineData("redis", "migration#1.provides=redis:initialized;redis:initialized")]
	[InlineData("redis", "migration#2.provides=redis:initialized")]
	[InlineData("redis", "migration#1.state=initialized")]
	public void InvalidDependenciesFailBeforeMakingImages(string dependency, string declarations)
	{
		var input = this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\nmigration#1={this.WriteMigration("1.0")}\n{declarations}\n[client]\ntemplate=redis\ndependencies={dependency}\nsettings=port=none\n[redis]\n");

		foreach(var planning in new[] { true, false })
		{
			var failure = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input), planning)));
			Assert.Equal(2, failure.Code);
		}
	}

	[Fact]
	public void MissingInitializationProviderIsDiagnosedDuringPlanning()
	{
		var input = this.Write("input.container", "name=demo\nversion=1.0\nsource=.\n[redis]\n[consumer]\ntemplate=redis\nsettings=port=none\ndependencies=redis:initialized\n");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var error = Assert.Throws<ContainerizationException>(() => new ContainerBundleBuilder(new RejectRunner()).Plan(manifest));
		Assert.Contains("redis:initialized", error.Message);
		Assert.False(File.Exists(manifest.ManifestPath));
	}

	[Fact]
	public void InitializationCycleReportsServicesAndMigrationsInVersionOrder()
	{
		var input = this.Write("input.container", $"""
			name=demo
			version=1.0
			source=.
			migration#1={this.WriteMigration("1.0")}
			migration#1.dependencies=observer
			migration#2={this.WriteMigration("2.0")}
			migration#2.provides=redis:initialized

			[observer]
			template=redis
			settings=port=none
			dependencies=redis:initialized

			[redis]
			""");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var failure = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));

		Assert.Contains("observer → migration#2 → migration#1 → observer", failure.Message);
	}

	private string WriteMigration(string version)
	{
		var prefix = $"demo(migrate)@{version}_linux-x64";
		this.Write(prefix + ".sh", "fixture");
		this.Write(prefix + ".tar.gz", "fixture");
		return prefix + ".tar.gz";
	}
}
