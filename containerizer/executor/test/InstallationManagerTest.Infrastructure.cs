using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using Zongsoft.Tools.Containerizer.Execution;
using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Executor.Tests;

partial class InstallationManagerTest
{
	[Fact]
	public async Task InfrastructureWaitsForDirectDependenciesAndChecksAllBeforeMigrationAsync()
	{
		var path = this.CreateInfrastructureBundle("1.0", ("client", ["broker", "auth"]), ("broker", ["registry"]), ("registry", []), ("auth", []), ("cache", []));
		await this.RunAsync("install", path, "--no-start");

		Assert.Equal([
			"stop", "start:registry", "health:registry", "start:broker", "start:auth",
			"health:broker", "health:auth", "start:client", "start:cache",
			"health:registry", "health:broker", "health:auth", "health:client", "health:cache",
			"migration:apply", "migration:check",
		], _host.Calls);
		Assert.Equal("ReadyToStart", _store.Load("example").Status);
	}

	[Fact]
	public async Task InfrastructureFailureBlocksDependentsAndRecoveryRechecksTheSameTransactionAsync()
	{
		var path = this.CreateInfrastructureBundle("1.0", ("broker", ["registry"]), ("registry", []));
		_host.CheckingHealth = (service, _) => throw new ContainerizationException(6, service.Id);

		var failure = await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync("install", path));
		Assert.Equal(6, failure.Code);
		Assert.Equal(["stop", "start:registry", "health:registry", "stop"], _host.Calls);

		var failed = _store.Load("example");
		Assert.True(failed.IsInMaintenance);
		Assert.True(failed.Pending.Failed);
		Assert.Equal("StartInfrastructure", failed.Pending.Phase);
		Assert.DoesNotContain("StartInfrastructure", failed.Pending.Completed);
		Assert.Contains(failed.Pending.Events, item => item.Phase == "StartInfrastructure" && item.Result == "Failed" && item.ExitCode == 6);
		Assert.Empty(failed.Migrations);

		Directory.Delete(path, true);
		_host.CheckingHealth = null;
		_host.Calls.Clear();
		await this.RunAsync("recover", "--name", "example");

		var recovered = _store.Load("example");
		Assert.Equal(failed.Pending.Id, recovered.Pending.Id);
		Assert.Equal("ReadyToStart", recovered.Status);
		Assert.Equal(["stop", "stop", "start:registry", "health:registry", "start:broker", "health:registry", "health:broker", "migration:apply", "migration:check"], _host.Calls);
		Assert.Equal(1, _host.MigrationApplyCount);
	}

	[Theory]
	[InlineData(2, "StartInfrastructure")]
	[InlineData(3, "CheckLocalInfrastructure")]
	public async Task SharedInfrastructureMustRemainHealthyForEachDependentAndForMigrationAsync(int failure, string phase)
	{
		var path = this.CreateInfrastructureBundle("1.0", ("registry", []), ("first", ["registry"]), ("second", ["registry"]));
		var checks = 0;
		_host.CheckingHealth = (service, _) => service.Id == "registry" && ++checks == failure ?
			throw new ContainerizationException(6, service.Id) : Task.CompletedTask;

		var exception = await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync("install", path));
		Assert.Equal(6, exception.Code);
		Assert.Equal(phase, _store.Load("example").Pending.Phase);
		Assert.Contains("start:first", _host.Calls);
		Assert.Equal(failure == 3, _host.Calls.Contains("start:second"));
		Assert.DoesNotContain("start:web", _host.Calls);
		Assert.Equal(0, _host.MigrationApplyCount);
	}

	[Fact]
	public async Task InfrastructureWaitHonorsCancellationBeforeStartingTheDependentAsync()
	{
		var path = this.CreateInfrastructureBundle("1.0", ("registry", []), ("broker", ["registry"]));
		using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
		var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		_host.CheckingHealth = (_, token) =>
		{
			entered.TrySetResult();
			return Task.Delay(Timeout.Infinite, token);
		};

		var operation = _manager.ExecuteAsync(ExecutorArguments.Parse(["install", path]), cancellation.Token);
		await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
		cancellation.Cancel();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));

		Assert.DoesNotContain("start:broker", _host.Calls);
		Assert.Empty(_store.Load("example").Migrations);
		Assert.True(_store.Load("example").IsInMaintenance);
	}

	[Fact]
	public async Task InfrastructureUpgradeOnlyChecksExistingServicesAndReinstallWaitsAgainAsync()
	{
		var first = this.CreateInfrastructureBundle("1.0", ("registry", []), ("broker", ["registry"]));
		await this.RunAsync("install", first);
		var next = this.CreateInfrastructureBundle("2.0", ("registry", []), ("broker", ["registry"]));
		_host.Calls.Clear();
		await this.RunAsync("upgrade", next, "--name", "example", "--no-start");
		Assert.Equal(["stop", "health:registry", "health:broker", "migration:check"], _host.Calls);

		await this.RunAsync("start", "--name", "example");
		await this.RunAsync("uninstall", "--name", "example");
		_host.Calls.Clear();
		await this.RunAsync("install", next, "--no-start");
		Assert.Equal(["stop", "start:registry", "health:registry", "start:broker", "health:registry", "health:broker", "migration:check"], _host.Calls);
		Assert.Equal(1, _host.MigrationApplyCount);
	}

	[Fact]
	public async Task ExplicitInfrastructureRestartWaitsOnlyForDirectDependenciesAsync()
	{
		var path = this.CreateInfrastructureBundle("1.0", ("client", ["broker"]), ("broker", ["registry"]), ("registry", []));
		await this.RunAsync("install", path);
		_host.Calls.Clear();
		_host.CheckingHealth = (service, _) => throw new ContainerizationException(6, service.Id);

		var failure = await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync("restart", "client", "--name", "example"));
		Assert.Equal(6, failure.Code);
		Assert.Equal(["health:broker"], _host.Calls);
		Assert.Equal("Installed", _store.Load("example").Status);

		_host.CheckingHealth = null;
		_host.Calls.Clear();
		await this.RunAsync("restart", "client", "--name", "example");
		Assert.Equal(["health:broker", "restart:client"], _host.Calls);
	}

	[Theory]
	[InlineData("missing")]
	[InlineData("web")]
	[InlineData("registry")]
	public async Task InvalidInfrastructureDependencyFailsBeforeStartingContainersAsync(string dependency)
	{
		var path = this.CreateInfrastructureBundle("1.0", ("registry", [dependency]));
		var failure = await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync("install", path));
		Assert.Equal(4, failure.Code);
		Assert.DoesNotContain(_host.Calls, call => call.StartsWith("start:", StringComparison.Ordinal));
		Assert.Null(_store.Load("example", false));
	}

	private string CreateInfrastructureBundle(string version, params (string Id, string[] Dependencies)[] services)
	{
		var directory = this.CreateBundle(version, true);
		var plan = Files.Load(Path.Combine(directory, ContainerBundlePlan.FileName), ProtocolJson.Default.ContainerBundlePlan);
		var image = plan.Services[0].Image;
		plan.Services.RemoveAt(0);

		foreach(var (id, dependencies) in services)
		{
			plan.Services.Add(new()
			{
				Id = id,
				Kind = "infrastructure",
				Dependencies = [.. dependencies],
				ConfigurationHash = Files.HashText(id),
				Image = new()
				{
					Id = image.Id,
					Digest = image.Digest,
					Platform = image.Platform,
					Archive = image.Archive,
					Reference = $"containerizer/{plan.Project}/{id}:locked",
				},
			});
		}

		SavePlan(directory, plan);
		return directory;
	}
}
