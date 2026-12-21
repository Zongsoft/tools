using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Executor.Tests;

partial class InstallationManagerTest
{
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task PackageApplicationRechecksDependenciesOnStartAndRestartAsync(bool packagedWorker)
	{
		var path = this.CreateImageDependencyBundle();
		var plan = Files.Load(Path.Combine(path, ContainerBundlePlan.FileName), ProtocolJson.Default.ContainerBundlePlan);
		var web = plan.Services.Single(service => service.Id == "web");
		var worker = plan.Services.Single(service => service.Id == "worker");
		web.Package = new() { Name = "web", Format = "tar" };
		web.Dependencies.Add("redis:initialized");
		worker.Dependencies = ["redis"];

		if(packagedWorker)
			worker.Package = new() { Name = "worker", Format = "deb" };

		SavePlan(path, plan);
		await this.RunAsync("install", path);

		_host.Calls.Clear();
		await this.RunAsync("start", "--name", "example");
		Assert.Equal([
			"health:redis", "health:redis", "start:worker", "health:worker",
			"migration:check", "health:worker", "health:redis", "start:web", "health:web",
		], _host.Calls);

		_host.Calls.Clear();
		await this.RunAsync("restart", "web", "--name", "example");
		Assert.Equal(["migration:check", "health:worker", "health:redis", "restart:web"], _host.Calls);

		_host.Calls.Clear();
		_host.CheckingHealth = (service, _) => throw new ContainerizationException(6, service.Id);
		var failure = await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync("restart", "web", "--name", "example"));
		Assert.Equal(6, failure.Code);
		Assert.Equal(["migration:check", "health:worker"], _host.Calls);
		Assert.Equal(1, _host.MigrationApplyCount);
	}

	[Fact]
	public async Task ImageApplicationWaitsForCurrentUpstreamHealthBeforeStartingAsync()
	{
		var path = this.CreateImageDependencyBundle();
		var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var checks = 0;
		_host.CheckingHealth = (service, cancellation) =>
		{
			if(service.Id != "worker" || ++checks != 2)
				return Task.CompletedTask;

			entered.SetResult();
			return ready.Task.WaitAsync(cancellation);
		};

		var operation = this.RunAsync("install", path);

		try
		{
			await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
			Assert.Equal([
				"stop", "start:redis", "health:redis", "migration:apply", "migration:check",
				"health:redis", "health:redis", "health:redis", "start:worker", "health:worker", "health:worker",
			], _host.Calls);
		}
		finally
		{
			ready.SetResult();
		}

		await operation;
		Assert.Contains("start:web", _host.Calls);
		Assert.Equal("Installed", _store.Load("example").Status);
	}

	[Fact]
	public async Task FailedImageDependencyBlocksActivationAndRecoveryRechecksWithoutReapplyingAsync()
	{
		var checks = 0;
		_host.CheckingHealth = (service, _) => service.Id == "worker" && ++checks == 2 ?
			throw new ContainerizationException(6, service.Id) : Task.CompletedTask;
		var error = await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync("install", this.CreateImageDependencyBundle()));

		Assert.Equal(6, error.Code);
		Assert.DoesNotContain("start:web", _host.Calls);
		var failed = _store.Load("example");
		Assert.True(failed.IsInMaintenance);
		Assert.True(failed.Pending.Failed);
		Assert.Equal("StartApplications", failed.Pending.Phase);
		Assert.Single(failed.Pending.Events, item => item.Result == "Failed" && item.ExitCode == 6);

		_host.CheckingHealth = null;
		await this.RunAsync("recover", "--name", "example");
		Assert.Equal(failed.Pending.Id, _store.Load("example").Pending.Id);
		Assert.DoesNotContain("start:web", _host.Calls);
		await this.RunAsync("start", "--name", "example");
		Assert.Contains("start:web", _host.Calls);
		Assert.Equal(1, _host.MigrationApplyCount);
	}

	[Fact]
	public async Task ImageRestartChecksOnlyDirectDependenciesAndKeepsTheRunningApplicationOnFailureAsync()
	{
		await this.RunAsync("install", this.CreateImageDependencyBundle());
		_host.Calls.Clear();
		_host.CheckingHealth = (service, _) => throw new ContainerizationException(6, service.Id);
		var error = await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync("restart", "web", "--name", "example"));
		Assert.Equal(6, error.Code);
		Assert.Equal(["health:worker"], _host.Calls);
		Assert.Equal("Installed", _store.Load("example").Status);

		_host.Calls.Clear();
		_host.CheckingHealth = null;
		await this.RunAsync("restart", "--name", "example");
		Assert.Equal(["migration:check", "health:redis", "restart:worker", "health:worker", "restart:web"], _host.Calls);
	}

	[Theory]
	[InlineData("start")]
	[InlineData("restart")]
	public async Task MissingInitializationRecordBlocksImageApplicationsAsync(string command)
	{
		await this.RunAsync("install", this.CreateImageDependencyBundle());
		var installation = _store.Load("example");
		installation.Migrations.Clear();
		_store.Save(installation);
		_host.Calls.Clear();

		var error = await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync(command, "--name", "example"));
		Assert.Equal(7, error.Code);
		Assert.DoesNotContain(_host.Calls, call => call.StartsWith("start:", StringComparison.Ordinal) || call.StartsWith("restart:", StringComparison.Ordinal));
		Assert.Equal(1, _host.MigrationApplyCount);
	}

	[Theory]
	[InlineData("web")]
	[InlineData("web:initialized")]
	[InlineData("unknown")]
	[InlineData("redis:ready")]
	[InlineData("web", true)]
	[InlineData("web:initialized", true)]
	[InlineData("unknown", true)]
	[InlineData("redis:ready", true)]
	[InlineData("redis:initialized", true)]
	public async Task InvalidApplicationGraphFailsBeforeHostOperationsAsync(string dependency, bool package = false)
	{
		var path = this.CreateImageDependencyBundle();
		var plan = Files.Load(Path.Combine(path, ContainerBundlePlan.FileName), ProtocolJson.Default.ContainerBundlePlan);
		var worker = plan.Services.Single(service => service.Id == "worker");
		worker.Dependencies = [dependency];

		if(package)
			worker.Package = new() { Name = "worker", Format = "tar" };

		plan.Migrations[0].Provides.Clear();
		SavePlan(path, plan);

		var failure = await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync("install", path));
		Assert.Equal(4, failure.Code);
		Assert.Empty(_host.Calls);
		Assert.Null(_store.Load("example", false));
	}

	[Fact]
	public async Task InitializedDependenciesOrderMigrationsAndServicesAsync()
	{
		var directory = this.CreateInitializationBundle(second: true);
		await this.RunAsync("install", directory, "--no-start");

		Assert.Equal([
			"stop", "start:db", "start:store", "health:db", "migration:apply", "migration:check",
			"health:db", "start:client", "health:client", "start:monitor",
			"health:monitor", "health:db", "health:store", "migration:apply", "migration:check",
			"health:store", "start:reader",
			"health:db", "health:client", "health:monitor", "health:store", "health:reader",
		], _host.Calls);
		Assert.Equal("ReadyToStart", _store.Load("example").Status);
		Assert.DoesNotContain("start:web", _host.Calls);
		Assert.Equal(2, _host.MigrationApplyCount);

		_host.Calls.Clear();
		await this.RunAsync("start", "--name", "example");
		Assert.Equal(2, _host.MigrationApplyCount);
		Assert.Contains("start:web", _host.Calls);

		_host.Calls.Clear();
		await this.RunAsync("restart", "client", "--name", "example");
		Assert.Equal(["migration:check", "health:db", "restart:client"], _host.Calls);
	}

	[Fact]
	public async Task FailedInitializationBlocksDependentsUntilExplicitRetryAsync()
	{
		var directory = this.CreateInitializationBundle();
		_host.MigrationFails = true;
		await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync("install", directory));
		await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync("recover", "--name", "example"));
		Assert.DoesNotContain("start:client", _host.Calls);
		Assert.DoesNotContain("start:monitor", _host.Calls);
		Assert.Equal(1, _host.MigrationApplyCount);

		_host.MigrationFails = false;
		await this.RunAsync("recover", "--name", "example", "--retry-migration", "1.0");
		Assert.Contains("start:client", _host.Calls);
		Assert.Equal(2, _host.MigrationApplyCount);
		Assert.Equal("ReadyToStart", _store.Load("example").Status);
	}

	[Fact]
	public async Task InitializationSuccessIsCheckedAgainAfterDownstreamFailureAsync()
	{
		var directory = this.CreateInitializationBundle();
		_host.CheckingHealth = (service, _) => service.Id == "client" ? throw new ContainerizationException(6, service.Id) : Task.CompletedTask;
		await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync("install", directory));
		Assert.DoesNotContain("start:monitor", _host.Calls);

		_host.Calls.Clear();
		_host.CheckingHealth = null;
		await this.RunAsync("recover", "--name", "example");
		Assert.Equal(1, _host.MigrationApplyCount);
		Assert.Contains("migration:check", _host.Calls);
		Assert.Contains("start:monitor", _host.Calls);
		Assert.DoesNotContain("start:web", _host.Calls);
	}

	[Fact]
	public async Task InitializedServiceStillRequiresLiveHealthAsync()
	{
		var directory = this.CreateInitializationBundle();
		_host.CheckingHealth = (service, _) => service.Id == "db" && _host.MigrationApplyCount > 0 ?
			throw new ContainerizationException(6, service.Id) : Task.CompletedTask;
		await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync("install", directory));
		Assert.Contains("migration:check", _host.Calls);
		Assert.DoesNotContain("start:client", _host.Calls);
	}

	[Fact]
	public async Task UpgradeChecksExistingInitializedServicesWithoutRestartingThemAsync()
	{
		await this.RunAsync("install", this.CreateInitializationBundle());
		_host.Calls.Clear();
		await this.RunAsync("upgrade", this.CreateInitializationBundle("2.0"), "--name", "example", "--no-start");

		Assert.DoesNotContain(_host.Calls, call => call.StartsWith("start:", StringComparison.Ordinal));
		Assert.Contains("health:monitor", _host.Calls);
		Assert.Contains("migration:check", _host.Calls);
		Assert.Equal(1, _host.MigrationApplyCount);
	}

	[Fact]
	public async Task ReorderedMigrationsAreRejectedBeforeStartingInfrastructureAsync()
	{
		var directory = this.CreateInitializationBundle(second: true);
		var plan = Files.Load(Path.Combine(directory, ContainerBundlePlan.FileName), ProtocolJson.Default.ContainerBundlePlan);
		plan.Migrations[1].Version = "0.9";
		SavePlan(directory, plan);

		var error = await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync("install", directory));
		Assert.Equal(4, error.Code);
		Assert.Empty(_host.Calls);
	}

	[Theory]
	[InlineData("db:initialized", "client")]
	[InlineData("db:healthy", "db")]
	[InlineData("db:initialized", "db:initialized")]
	[InlineData("web:initialized", "db")]
	[InlineData("db:initialized", "missing")]
	[InlineData("store:initialized", "db")]
	public async Task InvalidBundleStateGraphFailsBeforeInstallationAsync(string provides, string dependency)
	{
		var directory = this.CreateInitializationBundle();
		var plan = Files.Load(Path.Combine(directory, ContainerBundlePlan.FileName), ProtocolJson.Default.ContainerBundlePlan);
		var migration = Assert.Single(plan.Migrations);
		migration.Provides = [provides];
		migration.Dependencies = [dependency];
		SavePlan(directory, plan);

		var error = await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync("install", directory));
		Assert.Equal(4, error.Code);
		Assert.Empty(_host.Calls);
		Assert.Null(_store.Load("example", false));
	}

	private string CreateImageDependencyBundle()
	{
		var directory = this.CreateBundle("1.0", true);
		var plan = Files.Load(Path.Combine(directory, ContainerBundlePlan.FileName), ProtocolJson.Default.ContainerBundlePlan);
		var web = plan.Services.Single(service => service.Id == "web");
		web.Dependencies.Add("worker");
		plan.Services.Add(new()
		{
			Id = "worker",
			Kind = "application",
			Dependencies = ["redis:initialized"],
			Image = new()
			{
				Id = web.Image.Id,
				Archive = web.Image.Archive,
				Platform = web.Image.Platform,
				Reference = $"containerizer/{plan.Project}/worker:locked",
			},
		});
		plan.Migrations[0].Provides.Add("redis:initialized");
		SavePlan(directory, plan);
		return directory;
	}

	private string CreateInitializationBundle(string version = "1.0", bool second = false)
	{
		(string Id, string[] Dependencies)[] services = [("monitor", ["client"]), ("client", ["db:initialized"]), ("db", []), ("store", [])];
		if(second)
			services = [.. services, ("reader", ["store:initialized"])];

		var directory = this.CreateInfrastructureBundle(version, services);
		var plan = Files.Load(Path.Combine(directory, ContainerBundlePlan.FileName), ProtocolJson.Default.ContainerBundlePlan);
		plan.Migrations[0].Provides.Add("db:initialized");

		if(second)
		{
			const string SCRIPT = "migration/second.sh";
			var script = Path.Combine(directory, SCRIPT);
			File.WriteAllText(script, "second migration script");
			plan.Files.Add(new() { Path = SCRIPT, Hash = Files.Hash(script), Length = new FileInfo(script).Length });
			var archive = plan.Migrations[0].Archive;
			plan.Migrations.Add(new()
			{
				Version = "2.0",
				Archive = archive,
				Script = SCRIPT,
				Identity = Files.HashText(Files.Hash(Path.Combine(directory, archive)) + Files.Hash(script)),
				Dependencies = ["monitor", "db:initialized"],
				Provides = ["store:initialized"],
			});
		}

		SavePlan(directory, plan);
		return directory;
	}
}
