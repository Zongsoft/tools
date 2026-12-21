using System;
using System.IO;
using System.Threading.Tasks;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class PlanningTest
{
	[Theory]
	[InlineData("api.tar.gz")]
	[InlineData("api.deb")]
	[InlineData("api.rpm")]
	public void PackageStartupDependenciesStaySeparateFromRuntimeAndIngress(string package)
	{
		var document = WebFixtures.CreateDocument(new WebFixtures.Site("api", ["http://0.0.0.0:80"]));
		WebFixtures.WritePackage(Path.Combine(_root, package), "api", document, WebFixtures.Template(document), new()
		{
			["api.service"] = "[Service]\nWorkingDirectory=/opt/api\nExecStart=dotnet /opt/api/api.dll\n",
			["api.dll"] = "assembly",
			["api.runtimeconfig.json"] = """{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}""",
		});
		var input = this.Write("input.container", $"""
			name=demo
			version=1.0
			source=.
			[api]
			package={package}
			runtime=net@10.0.0
			dependencies=worker:healthy;worker
			[worker]
			image=team/worker:1
			health=["CMD","/app/probe"]
			[nginx]
			tag=stable
			""");
		var draft = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache")).Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		var manifest = ManifestFactory.Create(CreateContext(draft), make: true);
		var sources = ServicePlanner.Prepare(manifest);

		Assert.Equal("worker:healthy;worker", manifest.Components[0]["dependencies"]);
		Assert.Equal("dotnet@10.0.0", manifest.Components[0]["runtime"]);
		Assert.Equal(new Version(10, 0, 0), sources[0].Runtime.Minimum);
		Assert.Equal(["worker"], sources[0].Plan.Dependencies);
		Assert.Equal("stable", manifest.Components[2]["tag"]);
		Assert.Equal(["api"], sources[2].Plan.Dependencies);

		manifest.Components[0]["dependencies"] = "nginx";
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));
		Assert.Equal(Properties.Resources.NodeBuilder_9_Message, error.Message);
	}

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
		Assert.Null(manifest.Components[0]["runtime"]);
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
	public void InvalidApplicationDependenciesAreRejectedBeforeWritingTheDraft(string dependency, string worker, string detail)
	{
		PackageFixtures.Write(Path.Combine(_root, "api.tar.gz"), "api", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["api"] = "#!/bin/sh\nexit 0\n",
			["api.service"] = "[Service]\nWorkingDirectory=/opt/api\nExecStart=/opt/api/api\n",
		});

		foreach(var application in new[] { "image=team/api:1", "package=api.tar.gz" })
		{
			var input = this.Write("input.container", $"""
				name=demo
				version=1.0
				source=.
				[api]
				{application}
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
	}

	[Theory]
	[InlineData("image=team/api:1", "redis:initialized;redis:healthy", "redis")]
	[InlineData("image=team/api:1", "redis:healthy;redis:initialized", "redis")]
	[InlineData("image=team/api:1", "worker:initialized;worker:healthy", "worker")]
	[InlineData("image=team/api:1", "worker:healthy;worker:initialized", "worker")]
	[InlineData("package=api.tar.gz", "REDIS : initialized ; worker ; redis", "redis")]
	[InlineData("package=api.tar.gz", "redis;worker;Redis:initialized", "redis")]
	[InlineData("template=redis\nsettings=port=none", "redis:initialized;redis", "redis")]
	[InlineData("template=redis\nsettings=port=none", "Redis;REDIS:initialized", "redis")]
	public async Task ConflictingStartupDependenciesFailBeforePlanningOrBuildingAsync(string component, string dependencies, string target)
	{
		if(component.StartsWith("package=", StringComparison.Ordinal))
		{
			PackageFixtures.Write(Path.Combine(_root, "api.tar.gz"), "api", new()
			{
				[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
				["api"] = "#!/bin/sh\nexit 0\n",
				["api.service"] = "[Service]\nWorkingDirectory=/opt/api\nExecStart=/opt/api/api\n",
			});
		}

		var input = this.Write("input.container", $"""
			name=demo
			version=1.0
			source=.
			[api]
			{component}
			dependencies={dependencies}
			[worker]
			image=team/worker:1
			[redis]
			""");
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		var plan = ManifestFactory.Create(CreateContext(input), planning: true);
		var error = Assert.Throws<ContainerizationException>(() => builder.Plan(plan));

		Assert.Equal(2, error.Code);
		Assert.Contains("api", error.Message);
		Assert.Contains(target, error.Message);
		Assert.Contains("healthy", error.Message);
		Assert.Contains("initialized", error.Message);
		Assert.False(File.Exists(plan.ManifestPath));

		var manifest = ManifestFactory.Create(CreateContext(input), make: true);
		var failure = await Assert.ThrowsAsync<ContainerizationException>(() => builder.BuildAsync(manifest, TestContext.Current.CancellationToken));
		Assert.Equal(2, failure.Code);
		Assert.Equal(error.Message, failure.Message);
		Assert.False(File.Exists(manifest.ManifestPath));
	}

	[Theory]
	[InlineData("initialized", "store;STORE:healthy;other;store", "store")]
	[InlineData("healthy", "STORE:initialized;other;store : initialized", "store:initialized")]
	public void RepeatedStartupDependenciesOverrideTemplateDefaultsOncePerTarget(string state, string dependencies, string expected)
	{
		var input = this.WriteDependencyOverride(state, dependencies);
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		var draft = builder.Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		var manifest = ManifestFactory.Create(CreateContext(draft), make: true);
		var client = ServicePlanner.Prepare(manifest)[0];

		Assert.Equal(dependencies, client.Component["dependencies"]);
		Assert.Equal([expected, "other"], client.Plan.Dependencies);
		Assert.Equal(["--host", "store"], client.Plan.Command);
	}

	[Theory]
	[InlineData("store:healthy;store:initialized")]
	[InlineData("store:initialized;store:healthy")]
	public async Task ConflictingStartupDependenciesCannotOverrideAReferenceEvenWithAProviderAsync(string dependencies)
	{
		var input = this.WriteDependencyOverride("initialized", "store");
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		var draft = builder.Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		var edited = File.ReadAllText(draft).Replace("dependencies=store", $"dependencies={dependencies}");
		File.WriteAllText(draft, edited);

		var manifest = ManifestFactory.Create(CreateContext(draft), make: true);
		var error = await Assert.ThrowsAsync<ContainerizationException>(() => builder.BuildAsync(manifest, TestContext.Current.CancellationToken));

		Assert.Equal(2, error.Code);
		Assert.Contains("client", error.Message);
		Assert.Contains("store", error.Message);
		Assert.Equal(edited, File.ReadAllText(draft));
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

	private string WriteDependencyOverride(string state, string dependencies)
	{
		this.Write("client.template", $"""
			version=1
			image=example.com/team/client
			dependencies=store:healthy
			[settings cache]
			reference=redis
			state={state}
			argument=--host
			default=store
			""");
		return this.Write("input.container", $"""
			name=demo
			version=1.0
			source=.
			migration#1={this.WriteMigration("1.0")}
			migration#1.provides=store:initialized
			[client]
			template=client.template
			dependencies={dependencies}
			[store]
			template=redis
			settings=port=none
			[other]
			template=redis
			""");
	}

	private string WriteMigration(string version)
	{
		var prefix = $"demo(migrate)@{version}_linux-x64";
		this.Write(prefix + ".sh", "fixture");
		this.Write(prefix + ".tar.gz", "fixture");
		return prefix + ".tar.gz";
	}
}
