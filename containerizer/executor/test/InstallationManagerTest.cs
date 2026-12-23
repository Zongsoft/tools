using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

using Zongsoft.Tools.Containerizer.Protocol;
using Zongsoft.Tools.Containerizer.Execution;

namespace Zongsoft.Tools.Containerizer.Executor.Tests;

public sealed partial class InstallationManagerTest : IDisposable
{
	private readonly string _root = Path.Combine(Path.GetTempPath(), "containerizer-lifecycle-" + Guid.NewGuid().ToString("N"));
	private readonly InstallationStore _store;
	private readonly FakeInstallationHost _host = new();
	private readonly InstallationManager _manager;
	public InstallationManagerTest()
	{
		Directory.CreateDirectory(_root);
		_store = new InstallationStore(Path.Combine(_root, "registry"), Path.Combine(_root, "logs"), Path.Combine(_root, "cache"), Path.Combine(_root, "run"), Path.Combine(_root, "bin", "containerizer"));
		_host.Stopping = installation => Assert.True(_store.Load(installation.Name).IsInMaintenance);
		_manager = new InstallationManager(_store, _host);
	}
	public void Dispose() => Directory.Delete(_root, true);

	[Theory]
	[InlineData("zh-CN", "PrepareBootstrap", "准备容器引擎及运行依赖")]
	[InlineData("zh-CN", "ApplyMigration", "执行数据升迁")]
	[InlineData("zh-CN", "CheckHealth", "检查服务健康状态")]
	[InlineData("en-US", "PrepareBootstrap", "Prepare container engine and runtime dependencies")]
	[InlineData("en-US", "ApplyMigration", "Apply data migrations")]
	[InlineData("en-US", "CheckHealth", "Check service health")]
	[InlineData("zh-CN", "UnknownPhase", "UnknownPhase")]
	public async Task RecoveryDisplaysTheRecordedPhaseInTheInterfaceLanguageAsync(string culture, string phase, string expected)
	{
		await this.RunAsync("prepare", this.CreateBundle("1.0", false), "--name", "example");
		var installation = _store.Load("example");
		installation.Pending.Failed = true;
		installation.Pending.Phase = phase;
		_store.Save(installation);
		_host.TargetVerificationFails = true;
		var original = CultureInfo.CurrentUICulture;
		var originalOutput = Console.Out;
		using var output = new StringWriter();

		try
		{
			CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
			Console.SetOut(output);
			await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync("recover", "--name", "example"));

			Assert.Contains(expected, output.ToString(), StringComparison.Ordinal);
		}
		finally
		{
			CultureInfo.CurrentUICulture = original;
			Console.SetOut(originalOutput);
		}
	}

	[Theory]
	[InlineData("upgrade", "--bundle", "input.tar.gz", "--name", "example")]
	[InlineData("install")]
	[InlineData("install", "one", "two")]
	[InlineData("recover", "--name", "example", "--retry-migration", "")]
	[InlineData("recover", "--name", "example", "--retry-migration", "1.0", "--retry-migration", "1.1")]
	[InlineData("start")]
	[InlineData("list", "--name", "example")]
	public void InvalidArgumentsFailBeforeAnyHostAction(params string[] arguments) => Assert.Equal(2, Assert.Throws<ContainerizationException>(() => ExecutorArguments.Parse(arguments)).Code);

	[Theory]
	[InlineData("missing")]
	[InlineData("no-health")]
	[InlineData("unhealthy")]
	public async Task HealthFailuresIdentifyTheServiceAndRetainTheHealthExitCodeAsync(string failure)
	{
		using var bundle = ContainerBundle.Open(this.CreateBundle("1.0", false));
		var service = bundle.Plan.Services[0];
		service.Health.StartSeconds = service.Health.Retries = service.Health.TimeoutSeconds = 0;
		var host = new DockerHost(_store, new HealthRunner(failure));

		var exception = await Assert.ThrowsAsync<ContainerizationException>(() => host.WaitForHealthAsync(bundle, service, TestContext.Current.CancellationToken));

		Assert.Equal(6, exception.Code);
		Assert.Contains(service.Id, exception.Message);
		if(failure == "unhealthy")
			Assert.Contains("redis-container-id", exception.Message);
	}

	[Theory]
	[InlineData("alinux@4", "alinux", "4", "0", "platform:alnx4", true)]
	[InlineData("alinux@4", "alinux", "4", "2404", "platform:alnx4", false)]
	[InlineData("alinux@4", "alinux", "4", "0", null, false)]
	[InlineData("alinux@4", "alinux", "3", "0", "platform:alnx4", false)]
	[InlineData("alinux@4", "rocky", "9.8", null, null, false)]
	[InlineData("rhel@9", "alinux", "4", "0", "platform:alnx4", false)]
	[InlineData("rocky@9", "rocky", "9.8", null, null, true)]
	[InlineData("debian@13", "debian", "13", null, null, true)]
	public void TargetMatchesTheSelectedDistributionAndEdition(string distribution, string id, string version, string minor, string platform, bool matches)
	{
		var plan = new ContainerBundlePlan { Distribution = distribution, Target = CreateTarget(distribution) };
		var release = new Dictionary<string, string> { ["ID"] = id, ["VERSION_ID"] = version, ["ALINUX_MINOR_ID"] = minor, ["PLATFORM_ID"] = platform };
		Assert.Equal(matches, plan.MatchesDistribution(release));
	}

	[Theory]
	[InlineData(true, true)]
	[InlineData(true, false)]
	[InlineData(false, false)]
	public async Task ExistingEngineOnlyProbesDockerAndComposeAsync(bool engine, bool compose)
	{
		using var bundle = ContainerBundle.Open(this.CreateBundle("1.0", false, distribution: "alinux@4"));
		var runner = new BootstrapRunner { Engine = engine, Compose = compose };
		var host = new DockerHost(_store, runner);
		var installation = new Installation { Name = bundle.Plan.Name, DataRoot = bundle.Plan.DataRoot };
		var failure = await Record.ExceptionAsync(() => host.PrepareBootstrapAsync(bundle, installation, TestContext.Current.CancellationToken));

		if(engine && compose)
		{
			Assert.Null(failure);
			Assert.Contains(runner.Calls, call => call.Arguments.SequenceEqual(["compose", "up", "--help"]));
		}
		else
			Assert.Equal(engine ? 4 : 5, Assert.IsType<ContainerizationException>(failure).Code);

		Assert.All(runner.Calls, call => Assert.True(call.Executable is "sh" or "docker"));
		Assert.False(Directory.Exists(_store.GetCachePath(installation.Name)));
	}

	[Fact]
	public async Task BootstrapCacheOwnershipSurvivesLaterTransactionSavesAsync()
	{
		using var bundle = ContainerBundle.Open(this.CreateBundle("1.0", false, bootstrapRequirements: ["docker-ce"], distribution: "debian@13"));
		var installation = new Installation { Name = bundle.Plan.Name, DataRoot = bundle.Plan.DataRoot };
		_store.Save(installation);
		await new DockerHost(_store, new BootstrapRunner()).PrepareBootstrapAsync(bundle, installation, CancellationToken.None);
		installation.Status = "Preparing";
		_store.Save(installation);

		var cache = _store.GetCachePath(installation.Name);
		Assert.True(Assert.Single(_store.Load(installation.Name).Directories, item => item.Path == cache).Created);
		Assert.True(File.Exists(Path.Combine(cache, bundle.Id, "bootstrap", "apt", "docker-ce.deb")));
		Assert.True(File.Exists(Path.Combine(cache, ".containerizer-owner")));
	}

	[Fact]
	public async Task BootstrapRecreatesDeletedCacheWithoutLosingOwnershipAsync()
	{
		using var bundle = ContainerBundle.Open(this.CreateBundle("1.0", false, bootstrapRequirements: ["docker-ce"], distribution: "debian@13"));
		var installation = new Installation { Name = bundle.Plan.Name, DataRoot = bundle.Plan.DataRoot };
		var host = new DockerHost(_store, new BootstrapRunner());
		await host.PrepareBootstrapAsync(bundle, installation, CancellationToken.None);
		var cache = _store.GetCachePath(installation.Name);
		var token = Assert.Single(installation.Directories, item => item.Path == cache).Token;
		Directory.Delete(cache, true);

		await host.PrepareBootstrapAsync(bundle, installation, CancellationToken.None);

		Assert.Equal($"{installation.Name}/{token}", File.ReadAllText(Path.Combine(cache, ".containerizer-owner")));
		Assert.Equal(token, Assert.Single(_store.Load(installation.Name).Directories, item => item.Path == cache).Token);
	}

	[Fact]
	public async Task BootstrapAptCachePreservesBytesAndRejectsDuplicatePackageNamesAsync()
	{
		using var bundle = ContainerBundle.Open(this.CreateBundle("1.0", false, bootstrapRequirements: ["docker-ce"], distribution: "debian@13"));
		var package = Path.Combine(bundle.Directory, "packages", "docker-ce.deb");
		var original = File.ReadAllBytes(package);
		var installation = new Installation { Name = bundle.Plan.Name, DataRoot = bundle.Plan.DataRoot };
		var host = new DockerHost(_store, new BootstrapRunner());
		await host.PrepareBootstrapAsync(bundle, installation, CancellationToken.None);
		var cache = Path.Combine(_store.GetCachePath(installation.Name), bundle.Id, "bootstrap", "apt", "docker-ce.deb");

		Assert.Equal(original, File.ReadAllBytes(cache));

		var collision = Path.Combine(bundle.Directory, "other", "docker-ce.deb");
		Directory.CreateDirectory(Path.GetDirectoryName(collision));
		File.WriteAllText(collision, "conflicting content");
		bundle.Plan.Bootstrap.Packages.Add(new() { Path = "other/docker-ce.deb", Hash = Files.Hash(collision), Length = new FileInfo(collision).Length });

		Assert.Equal(4, (await Assert.ThrowsAsync<ContainerizationException>(() => host.PrepareBootstrapAsync(bundle, installation, CancellationToken.None))).Code);
		Assert.Equal(original, File.ReadAllBytes(cache));
		Assert.Equal(original, File.ReadAllBytes(package));
	}

	[Theory]
	[InlineData("rocky@9")]
	[InlineData("alinux@4")]
	public async Task BootstrapRpmInstallsOnlyRootCapabilitiesFromVerifiedLocalRepositoryAsync(string distribution)
	{
		using var bundle = ContainerBundle.Open(this.CreateBundle("1.0", false, bootstrapRequirements: ["docker-ce", "docker-compose-plugin", "coreutils"], distribution: distribution));
		var installation = new Installation { Name = bundle.Plan.Name, DataRoot = bundle.Plan.DataRoot };
		var runner = new BootstrapRunner();
		await new DockerHost(_store, runner).PrepareBootstrapAsync(bundle, installation, TestContext.Current.CancellationToken);

		var repository = Path.Combine(_store.GetCachePath(installation.Name), bundle.Id, "bootstrap", "rpm");
		var transaction = Assert.Single(runner.Calls, call => call.Executable == "dnf");
		Assert.Equal(new[]
		{
			"-y", "--disablerepo=*",
			$"--repofrompath=containerizer,{new Uri(repository + Path.DirectorySeparatorChar).AbsoluteUri}",
			"--enablerepo=containerizer", "--setopt=containerizer.gpgcheck=0", "--setopt=containerizer.repo_gpgcheck=0",
			"--setopt=install_weak_deps=False", "install", "docker-ce >= 0", "docker-compose-plugin >= 0", "coreutils >= 0",
		}, transaction.Arguments);
		Assert.Contains(bundle.Plan.Bootstrap.Packages, package => package.Name == "coreutils-single");
		Assert.Contains(bundle.Plan.Bootstrap.Packages, package => package.Name == "curl");
		Assert.Contains(bundle.Plan.Bootstrap.Packages, package => package.Name == "curl-minimal");
		Assert.All(bundle.Plan.Bootstrap.Packages, package =>
		{
			var source = Path.Combine(bundle.Directory, package.Path);
			var cached = Path.Combine(repository, Path.GetFileName(package.Path));
			Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(cached));
			Assert.Equal(package.Hash, Files.Hash(source));
			Assert.Equal(package.Hash, Files.Hash(cached));
		});

		foreach(var relative in new[] { "repomd.xml", "nested/primary.xml.gz" })
			Assert.Equal(File.ReadAllBytes(Path.Combine(bundle.Directory, bundle.Plan.Bootstrap.Repository, relative)), File.ReadAllBytes(Path.Combine(repository, "repodata", relative)));

		Assert.Equal(["sh", "dnf", "systemctl", "docker"], runner.Calls.Select(call => call.Executable));
		Assert.Equal(["enable", "--now", "docker"], runner.Calls[2].Arguments);
		Assert.Equal(["compose", "version"], runner.Calls[3].Arguments);
		Assert.True(File.Exists(Path.Combine(_store.GetCachePath(installation.Name), ".containerizer-owner")));
	}

	[Theory]
	[InlineData("null-requirements")]
	[InlineData("empty-requirements")]
	[InlineData("option-name")]
	[InlineData("unknown-name")]
	[InlineData("duplicate-name")]
	[InlineData("null-repository")]
	[InlineData("escaping-repository")]
	[InlineData("missing-repository")]
	[InlineData("missing-repomd")]
	public async Task BootstrapRpmRejectsInvalidRepositoryBeforeDnfAsync(string failure)
	{
		using var bundle = ContainerBundle.Open(this.CreateBundle("1.0", false, bootstrapRequirements: ["docker-ce", "coreutils"]));
		var plan = bundle.Plan.Bootstrap;

		switch(failure)
		{
			case "null-requirements":
				plan.Requirements = null;
				break;
			case "empty-requirements":
				plan.Requirements.Clear();
				break;
			case "option-name":
				plan.Requirements = ["--allowerasing"];
				break;
			case "unknown-name":
				plan.Requirements = ["missing-package"];
				break;
			case "duplicate-name":
				plan.Requirements.Add(plan.Requirements[0]);
				break;
			case "null-repository":
				plan.Repository = null;
				break;
			case "escaping-repository":
				plan.Repository = "../repodata";
				break;
			case "missing-repository":
				plan.Repository = "packages/missing";
				break;
			case "missing-repomd":
				File.Delete(Path.Combine(bundle.Directory, plan.Repository, "repomd.xml"));
				break;
		}

		if(failure == "option-name")
			plan.Packages[0].Name = plan.Requirements[0];

		var runner = new BootstrapRunner();
		var installation = new Installation { Name = bundle.Plan.Name, DataRoot = bundle.Plan.DataRoot };
		var exception = await Assert.ThrowsAsync<ContainerizationException>(() => new DockerHost(_store, runner).PrepareBootstrapAsync(bundle, installation, TestContext.Current.CancellationToken));

		Assert.Equal(4, exception.Code);
		Assert.Equal("sh", Assert.Single(runner.Calls).Executable);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task BootstrapRpmRejectsCorruptPackagesBeforeDnfAsync(bool length)
	{
		using var bundle = ContainerBundle.Open(this.CreateBundle("1.0", false, bootstrapRequirements: ["docker-ce", "coreutils"]));
		var package = bundle.Plan.Bootstrap.Packages[0];

		if(length)
			package.Length++;
		else
			package.Hash = new string('0', 64);

		var runner = new BootstrapRunner();
		var installation = new Installation { Name = bundle.Plan.Name, DataRoot = bundle.Plan.DataRoot };
		var exception = await Assert.ThrowsAsync<ContainerizationException>(() => new DockerHost(_store, runner).PrepareBootstrapAsync(bundle, installation, TestContext.Current.CancellationToken));

		Assert.Equal(4, exception.Code);
		Assert.Equal("sh", Assert.Single(runner.Calls).Executable);
		Assert.False(Directory.Exists(Path.Combine(_store.GetCachePath(installation.Name), bundle.Id, "bootstrap", "rpm")));
	}

	[Fact]
	public async Task BootstrapRpmRejectsDuplicateBasenamesBeforeReplacingCacheAsync()
	{
		using var bundle = ContainerBundle.Open(this.CreateBundle("1.0", false, bootstrapRequirements: ["docker-ce", "coreutils"]));
		var installation = new Installation { Name = bundle.Plan.Name, DataRoot = bundle.Plan.DataRoot };
		var runner = new BootstrapRunner();
		var host = new DockerHost(_store, runner);
		await host.PrepareBootstrapAsync(bundle, installation, TestContext.Current.CancellationToken);
		var original = bundle.Plan.Bootstrap.Packages[0];
		var cached = Path.Combine(_store.GetCachePath(installation.Name), bundle.Id, "bootstrap", "rpm", Path.GetFileName(original.Path));
		var bytes = File.ReadAllBytes(cached);
		var relative = "other/" + Path.GetFileName(original.Path);
		var collision = Path.Combine(bundle.Directory, relative);
		Directory.CreateDirectory(Path.GetDirectoryName(collision));
		File.WriteAllText(collision, "different valid package bytes");
		bundle.Plan.Bootstrap.Packages.Add(new() { Name = "collision", Path = relative, Hash = Files.Hash(collision), Length = new FileInfo(collision).Length });
		runner.Calls.Clear();

		var exception = await Assert.ThrowsAsync<ContainerizationException>(() => host.PrepareBootstrapAsync(bundle, installation, TestContext.Current.CancellationToken));

		Assert.Equal(4, exception.Code);
		Assert.Equal("sh", Assert.Single(runner.Calls).Executable);
		Assert.Equal(bytes, File.ReadAllBytes(cached));
		Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(bundle.Directory, original.Path)));
	}

	[Fact]
	public async Task BootstrapDebianRetainsOfflineFileTransactionAsync()
	{
		using var bundle = ContainerBundle.Open(this.CreateBundle("1.0", false, bootstrapRequirements: ["docker-ce"], distribution: "debian@13"));
		var path = Path.Combine(bundle.Directory, "packages", "docker-ce.deb");
		var runner = new BootstrapRunner();
		var installation = new Installation { Name = bundle.Plan.Name, DataRoot = bundle.Plan.DataRoot };
		await new DockerHost(_store, runner).PrepareBootstrapAsync(bundle, installation, TestContext.Current.CancellationToken);

		var cache = Path.Combine(_store.GetCachePath(installation.Name), bundle.Id, "bootstrap", "apt");
		var transaction = Assert.Single(runner.Calls, call => call.Executable == "apt-get");
		Assert.Equal(new[]
		{
			"-y", "--no-download", "--no-remove", "--no-install-recommends",
			"-o", "Dir::Etc::sourcelist=/dev/null", "-o", "Dir::Etc::sourceparts=-",
			"-o", $"Dir::Cache::archives={cache}", "install", path,
		}, transaction.Arguments);
		Assert.Equal(File.ReadAllBytes(path), File.ReadAllBytes(Path.Combine(cache, "docker-ce.deb")));
		Assert.DoesNotContain(runner.Calls, call => call.Executable == "dnf");
	}

	[Fact]
	public async Task UpgradeRejectsAChangedReleaseConstraintUnderTheSameNameAsync()
	{
		await this.RunAsync("install", this.CreateBundle("1.0", false, distribution: "local@42"));
		_host.Calls.Clear();
		var next = this.CreateBundle("2.0", false, distribution: "local@42", variant: "server");
		var exception = await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync("upgrade", next, "--name", "example"));

		Assert.Equal(3, exception.Code);
		Assert.DoesNotContain("stop", _host.Calls);
		Assert.Equal("1.0", _store.Load("example").CurrentVersion);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task UpgradeRejectsChangedBootstrapRequirementsButAcceptsReorderingAsync(bool changed)
	{
		await this.RunAsync("install", this.CreateBundle("1.0", false, bootstrapRequirements: ["docker-ce", "docker-compose-plugin", "coreutils"]));
		_host.Calls.Clear();
		var next = this.CreateBundle("2.0", false, bootstrapRequirements: changed ? ["docker-ce", "docker-compose-plugin"] : ["coreutils", "docker-compose-plugin", "docker-ce"]);

		if(changed)
		{
			var exception = await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync("upgrade", next, "--name", "example"));

			Assert.Equal(3, exception.Code);
			Assert.DoesNotContain("stop", _host.Calls);
			Assert.Equal("1.0", _store.Load("example").CurrentVersion);
		}
		else
		{
			await this.RunAsync("upgrade", next, "--name", "example");

			Assert.Contains("stop", _host.Calls);
			Assert.Equal("2.0", _store.Load("example").CurrentVersion);
		}
	}

	[Theory]
	[InlineData("/var")]
	[InlineData("/var/lib")]
	[InlineData("/var/lib/containerizer")]
	[InlineData("/var/lib/containerizer/apps/example")]
	[InlineData("//var/lib/containerizer/apps/example")]
	[InlineData("/var/lib/containerizer//data/other")]
	[InlineData("/var/lib/containerizer/data/")]
	[InlineData("/var/lib/containerizer/data")]
	[InlineData("/var/lib/containerizer/data/other")]
	[InlineData("/var/lib/containerizer/data/example-other")]
	[InlineData("/var/lib/containerizer/data/example/../other")]
	[InlineData("/var/log")]
	[InlineData("/var/log/containerizer/example")]
	[InlineData("/var/cache/containerizer/example")]
	[InlineData("/run/containerizer")]
	[InlineData("/etc/application")]
	public async Task DirectoryPreparationRejectsSystemAndOtherApplicationPathsAsync(string path)
	{
		using var bundle = ContainerBundle.Open(this.CreateBundle("1.0", false));
		bundle.Plan.DataRoot = path;
		var installation = new Installation { Name = bundle.Plan.Name, DataRoot = path };
		var host = new DockerHost(_store, new BootstrapRunner());

		await Assert.ThrowsAsync<ContainerizationException>(() => host.PrepareDirectoriesAsync(bundle, installation, CancellationToken.None));

		Assert.Empty(installation.Directories);
		Assert.Null(_store.Load(installation.Name, false));
	}

	[Fact]
	public async Task PrepareDoesNotStopMigrateOrCommitAsync()
	{
		var path = this.CreateBundle("1.0", true);
		await this.RunAsync("prepare", path, "--name", "example");

		var state = _store.Load("example");
		Assert.Equal("Prepared", state.Status);
		Assert.Null(state.Current);
		Assert.DoesNotContain("stop", _host.Calls);
		Assert.Equal(0, _host.MigrationApplyCount);
		Assert.Equal(7, (await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync("start", "--name", "example"))).Code);
		Assert.Equal(7, (await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync("recover", "--name", "example"))).Code);
	}

	[Theory]
	[InlineData("zh-CN")]
	[InlineData("en-US")]
	public async Task NoStartCommitsOnlyAfterExplicitStartAndReusesMigrationSuccessAsync(string culture)
	{
		var original = CultureInfo.CurrentUICulture;

		try
		{
			CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
			var path = this.CreateBundle("1.0", true);
			await this.RunAsync("install", path, "--no-start");

			var state = _store.Load("example");
			Assert.Equal("ReadyToStart", state.Status);
			Assert.Equal("ReadyToStart", state.Pending.Phase);
			Assert.Contains("PrepareBootstrap", state.Pending.Completed);
			Assert.Contains(state.Pending.Events, item => item.Phase == "ApplyMigration" && item.Result == "Succeeded");
			Assert.True(state.IsInMaintenance);
			Assert.Null(state.Current);
			Assert.Equal(1, _host.MigrationApplyCount);
			Assert.DoesNotContain("start:web", _host.Calls);

			Directory.Delete(path, true);
			await this.RunAsync("start", "--name", "example");

			state = _store.Load("example");
			Assert.Equal("Installed", state.Status);
			Assert.False(state.IsInMaintenance);
			Assert.Equal("1.0", state.CurrentVersion);
			Assert.Equal(1, _host.MigrationApplyCount);
			Assert.Contains("start:web", _host.Calls);
		}
		finally
		{
			CultureInfo.CurrentUICulture = original;
		}
	}

	[Fact]
	public async Task FailedMigrationRequiresExplicitRetryAndRetainsAttemptsAsync()
	{
		_host.MigrationFails = true;
		var path = this.CreateBundle("1.0", true);
		await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync("install", path));
		Assert.Equal(1, _host.MigrationApplyCount);
		await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync("install", path));
		await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync("recover", "--name", "example"));
		Assert.Equal(1, _host.MigrationApplyCount);
		_host.MigrationFails = false;
		await this.RunAsync("recover", "--name", "example", "--retry-migration", "1.0");
		var state = _store.Load("example");
		Assert.Equal("ReadyToStart", state.Status);
		Assert.True(state.IsInMaintenance);
		Assert.Equal(2, Assert.Single(state.Migrations.Values).Attempts.Count);
		Assert.DoesNotContain("start:web", _host.Calls);
		Assert.Equal(2, _host.MigrationApplyCount);
		Assert.All(_host.MigrationPaths, path => Assert.Equal(Path.Combine(_store.GetApplicationPath("example"), "migrations", "1.0"), path));
		var attempts = Assert.Single(state.Migrations.Values).Attempts;
		Assert.All(attempts, attempt => Assert.Equal(_store.GetLogPath("example"), Path.GetDirectoryName(attempt.Log)));
		Assert.Equal(2, attempts.Select(attempt => attempt.Log).Distinct().Count());
	}

	[Fact]
	public async Task InterruptedStartedMigrationCannotAutomaticallyRunAgainAsync()
	{
		var path = this.CreateBundle("1.0", true);
		await this.RunAsync("install", path, "--no-start");
		var state = _store.Load("example");
		state.Pending.Failed = true;
		Assert.Single(state.Migrations.Values).Status = "Started";
		_store.Save(state);
		await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync("recover", "--name", "example"));
		Assert.Equal(1, _host.MigrationApplyCount);
	}

	[Fact]
	public async Task RestartDefaultsToApplicationButAllowsExplicitInfrastructureAsync()
	{
		await this.RunAsync("install", this.CreateBundle("1.0", false));
		_host.Calls.Clear();
		await this.RunAsync("restart", "--name", "example");
		Assert.Equal(["restart:web"], _host.Calls);
		await this.RunAsync("restart", "redis", "--name", "example");
		Assert.Contains("restart:redis", _host.Calls);
		await this.RunAsync("stop", "--name", "example");
		_host.Calls.Clear();
		await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync("restart", "redis", "--name", "example"));
		Assert.Empty(_host.Calls);
	}

	[Fact]
	public async Task UpgradeConflictDoesNotStopOldDeploymentAsync()
	{
		await this.RunAsync("install", this.CreateBundle("1.0", false));
		_host.Calls.Clear();
		var next = this.CreateBundle("2.0", false, true);
		await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync("upgrade", next, "--name", "example"));
		Assert.DoesNotContain("stop", _host.Calls);
		Assert.Equal("1.0", _store.Load("example").CurrentVersion);
	}

	[Fact]
	public async Task OrdinaryUninstallRetainsHistoryAndPurgeRemovesRegistrationAsync()
	{
		await this.RunAsync("install", this.CreateBundle("1.0", true));
		var installed = _store.Load("example");
		var history = Path.Combine(_store.GetApplicationPath("example"), "releases", installed.Current, "history.json");
		Assert.Null(installed.Pending);
		Assert.Equal("CommitRelease", Files.Load(history, ProtocolJson.Default.Installation).Pending.Phase);

		await this.RunAsync("uninstall", "--name", "example");
		Assert.Equal("Uninstalled", _store.Load("example").Status);
		Assert.Single(_store.Load("example").Migrations);
		Assert.True(File.Exists(history));
		await this.RunAsync("uninstall", "--name", "example", "--purge");
		Assert.Empty(_store.List());
		Assert.True(File.Exists(Path.Combine(_store.RuntimeRoot, "example.lock")));
	}

	[Fact]
	public async Task ImagePreparationFailureKeepsCurrentServicesRunningAsync()
	{
		await this.RunAsync("install", this.CreateBundle("1.0", false));
		_host.Calls.Clear();
		_host.ImagePreparationFails = true;
		await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync("upgrade", this.CreateBundle("2.0", false), "--name", "example"));
		var state = _store.Load("example");
		Assert.Equal("1.0", state.CurrentVersion);
		Assert.False(state.IsInMaintenance);
		Assert.True(state.Pending.Failed);
		Assert.DoesNotContain("stop", _host.Calls);
		_host.TargetVerificationFails = true;
		await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync("recover", "--name", "example"));
		Assert.True(_store.Load("example").Pending.Failed);
	}

	[Fact]
	public async Task MaintenanceSaveFailureDoesNotStopTheCurrentDeploymentAsync()
	{
		await this.RunAsync("install", this.CreateBundle("1.0", false));
		_host.Calls.Clear();
		_host.PreparingDirectories = installation =>
		{
			var state = Path.Combine(_store.GetApplicationPath(installation.Name), "installation.json");
			File.Delete(state);
			Directory.CreateDirectory(state);
		};

		await Assert.ThrowsAnyAsync<IOException>(() => this.RunAsync("upgrade", this.CreateBundle("2.0", false), "--name", "example"));
		Assert.Empty(_host.Calls);
	}

	[Fact]
	public async Task StopFailurePersistsMaintenanceAndRecoveryRetainsTheUpgradeTransactionAsync()
	{
		await this.RunAsync("install", this.CreateBundle("1.0", false));
		_host.StopFails = true;
		await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync("upgrade", this.CreateBundle("2.0", false), "--name", "example"));

		var failed = _store.Load("example");
		Assert.True(failed.IsInMaintenance);
		Assert.True(failed.Pending.Failed);
		Assert.Equal("Failed", failed.Status);
		Assert.Equal("1.0", failed.CurrentVersion);
		Assert.NotEmpty(failed.Residuals);

		_host.StopFails = false;
		await this.RunAsync("recover", "--name", "example");
		var recovered = _store.Load("example");
		Assert.Equal(failed.Pending.Id, recovered.Pending.Id);
		Assert.Equal(failed.Current, recovered.Current);
		Assert.Equal("ReadyToStart", recovered.Status);
		Assert.True(recovered.IsInMaintenance);
		Assert.False(recovered.Pending.Failed);
	}

	[Theory]
	[InlineData("debian@13")]
	[InlineData("alinux@4")]
	public async Task FailedImageUpgradeRecoversTheSameApplicationAndConfigurationAsync(string distribution)
	{
		await this.RunAsync("install", this.CreateBundle("1.0", false, imageSetting: "original", distribution: distribution));
		var previous = _store.Load("example").Current;
		_host.Calls.Clear();
		_host.CheckingHealth = (service, _) => service.Kind == "application" ? throw new ContainerizationException(6, "Application unhealthy") : Task.CompletedTask;
		var input = this.CreateBundle("2.0", false, imageSetting: "updated", distribution: distribution);
		var failure = await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync("upgrade", input, "--name", "example"));
		Assert.Equal(6, failure.Code);

		var failed = _store.Load("example");
		Assert.Equal(previous, failed.Current);
		Assert.True(failed.IsInMaintenance);
		Assert.True(failed.Pending.Failed);
		Assert.DoesNotContain("start:redis", _host.Calls);
		Directory.Delete(input, true);

		_host.CheckingHealth = null;
		await this.RunAsync("recover", "--name", "example");
		var recovered = _store.Load("example");
		Assert.Equal(failed.Pending.Id, recovered.Pending.Id);
		Assert.Equal("ReadyToStart", recovered.Status);
		await this.RunAsync("start", "--name", "example");
		var installed = _store.Load("example");
		Assert.Equal(failed.Pending.Id, installed.Current);
		Assert.Null(installed.Pending);
		Assert.False(installed.IsInMaintenance);
		using var bundle = ContainerBundle.Open(failed.Pending.Assets);
		var app = Assert.Single(bundle.Plan.Services, service => service.Kind == "application");
		Assert.Equal("sha256:" + Files.HashText("updated"), app.Image.Id);
		Assert.Null(app.Package);
		Assert.Equal("updated", File.ReadAllText(Path.Combine(bundle.Directory, Assert.Single(app.Mounts).Source)));
	}

	[Theory]
	[InlineData("install")]
	[InlineData("prepare")]
	[InlineData("upgrade")]
	public async Task SameCompletedBundleDoesNotStopOrRecreateServicesAsync(string command)
	{
		var input = this.CreateBundle("1.0", true);
		await this.RunAsync("install", input);
		_host.Calls.Clear();
		await this.RunAsync(command, input, "--name", "example");
		Assert.Equal(2, _host.ExecutorChecks);
		Assert.Equal(["health:redis", "health:web"], _host.Calls);
		Assert.Equal(1, _host.MigrationApplyCount);
	}

	[Fact]
	public async Task PurgeCanResumeAfterReleaseAssetsHaveBeenRemovedAsync()
	{
		await this.RunAsync("install", this.CreateBundle("1.0", true));
		_host.FinalPurgeFails = true;
		await Assert.ThrowsAsync<ContainerizationException>(() => this.RunAsync("uninstall", "--name", "example", "--purge"));
		Assert.True(_store.Load("example").PurgeResourcesCompleted);
		Assert.Equal("CleanupFailed", _store.Load("example").Status);
		Assert.False(Directory.Exists(Path.Combine(_store.GetApplicationPath("example"), "releases")));
		Assert.Equal(1, _host.UninstallCount);
		_host.FinalPurgeFails = false;
		await this.RunAsync("uninstall", "--name", "example", "--purge");
		Assert.Equal(1, _host.UninstallCount);
		Assert.Empty(_store.List());
	}

	[Fact]
	public async Task ConfigurationAssetsStayInTheVerifiedReleaseAndUpgradeWithoutRuntimeCopiesAsync()
	{
		await this.RunAsync("install", this.CreateBundle("1.0", false, configuration: "original"));
		var state = _store.Load("example");
		var current = Path.Combine(_store.GetApplicationPath("example"), "releases", state.Current, "assets");
		await this.RunAsync("upgrade", this.CreateBundle("2.0", false, configuration: "incoming"), "--name", "example");
		state = _store.Load("example");
		var next = Path.Combine(_store.GetApplicationPath("example"), "releases", state.Current, "assets");
		Assert.Equal("2.0", state.CurrentVersion);
		Assert.Equal("original", File.ReadAllText(Path.Combine(current, "config/nginx/site.conf")));
		Assert.Equal("incoming", File.ReadAllText(Path.Combine(next, "config/nginx/site.conf")));
		Assert.False(Directory.Exists(Path.Combine(Path.GetDirectoryName(next), "runtime")));
		Assert.False(File.Exists(Path.Combine(next, "compose.env")));

		if(!OperatingSystem.IsWindows())
			Assert.Equal((UnixFileMode)292, File.GetUnixFileMode(Path.Combine(next, "config/nginx/site.conf")));

		using var verified = ContainerBundle.Open(next);
		if(!OperatingSystem.IsWindows())
			File.SetUnixFileMode(Path.Combine(next, "config/nginx/site.conf"), (UnixFileMode)420);

		File.AppendAllText(Path.Combine(next, "config/nginx/site.conf"), "tampered");
		Assert.Equal(4, Assert.Throws<ContainerizationException>(() => ContainerBundle.Open(next)).Code);
	}

	[Fact]
	public void ApplicationLockSurvivesRegistryRemoval()
	{
		using var held = _store.AcquireApplicationLock("example");
		Directory.CreateDirectory(_store.GetApplicationPath("example"));
		Directory.Delete(_store.GetApplicationPath("example"));
		Assert.Equal(8, Assert.Throws<ContainerizationException>(() => _store.AcquireApplicationLock("example")).Code);
	}

	[Fact]
	public void TamperedBundleIsRejectedBeforeStaging()
	{
		var path = this.CreateBundle("1.0", false);
		File.AppendAllText(Path.Combine(path, "compose.yaml"), "changed");
		Assert.Equal(4, Assert.Throws<ContainerizationException>(() => ContainerBundle.Open(path)).Code);
		Assert.Empty(_store.List());
	}

	private Task RunAsync(params string[] arguments) => _manager.ExecuteAsync(ExecutorArguments.Parse(arguments), CancellationToken.None);

	[Theory]
	[InlineData(false, false)]
	[InlineData(true, false)]
	[InlineData(false, true)]
	[InlineData(true, true)]
	public async Task OfflineImportValidatesImageIdentityBeforePublishingDeliveryTagsAsync(bool wrongArchitecture, bool cached)
	{
		using var bundle = ContainerBundle.Open(this.CreateBundle("1.0", false));
		var runner = new ImportedImageRunner(wrongArchitecture, cached);
		var host = new DockerHost(_store, runner);

		if(wrongArchitecture)
		{
			Assert.Equal(4, (await Assert.ThrowsAsync<ContainerizationException>(() => host.PrepareImagesAsync(bundle, CancellationToken.None))).Code);
			Assert.Empty(runner.PublishedTags);
		}
		else
		{
			await host.PrepareImagesAsync(bundle, CancellationToken.None);
			Assert.Equal(bundle.Plan.Services.Select(service => service.Image.Reference), runner.PublishedTags);
		}

		Assert.Equal(cached ? 0 : 1, runner.ImageLoadCount);
	}

	[Fact]
	public async Task RestartPoliciesArePersistedBeforeUpdatesAndSurviveAnInterruptedStopAsync()
	{
		await this.RunAsync("install", this.CreateBundle("1.0", false, configuration: "original"));
		var runner = new MaintenanceRunner(_store) { StopFails = true };
		var manager = new InstallationManager(_store, new DockerHost(_store, runner));
		var arguments = ExecutorArguments.Parse(["stop", "--name", "example"]);

		await Assert.ThrowsAsync<ContainerizationException>(() => manager.ExecuteAsync(arguments, CancellationToken.None));
		var interrupted = _store.Load("example");
		Assert.True(interrupted.IsInMaintenance);
		Assert.Equal("on-failure:3", interrupted.RestartPolicies["web"]);
		Assert.Equal("always", interrupted.RestartPolicies["nginx"]);

		runner.StopFails = false;
		await manager.ExecuteAsync(arguments, CancellationToken.None);
		var stopped = _store.Load("example");
		Assert.Equal("Maintenance", stopped.Status);
		Assert.Equal(interrupted.RestartPolicies, stopped.RestartPolicies);
		Assert.DoesNotContain(runner.Calls, call => call[0] is "update" or "stop" && call[^1] == "redis");
	}

	[Theory]
	[InlineData(0)]
	[InlineData(7)]
	public async Task LogsUseTheStreamingRunnerAndPreserveArgumentsAndExitHandlingAsync(int exitCode)
	{
		await this.RunAsync("install", this.CreateBundle("1.0", false));
		var runner = new LogRunner(exitCode);
		var manager = new InstallationManager(_store, new DockerHost(_store, runner));
		var arguments = ExecutorArguments.Parse(["logs", "web", "--name", "example", "--tail", "12", "--follow"]);
		using var cancellation = new CancellationTokenSource();

		if(exitCode == 0)
			await manager.ExecuteAsync(arguments, cancellation.Token);
		else
			Assert.Equal(4, (await Assert.ThrowsAsync<ContainerizationException>(() => manager.ExecuteAsync(arguments, cancellation.Token))).Code);

		var state = _store.Load("example");
		var assets = Path.Combine(_store.GetApplicationPath("example"), "releases", state.Current, "assets");
		Assert.Equal(BootstrapPlan.ENGINE, runner.Executable);
		Assert.Equal(assets, runner.Directory);
		Assert.Equal(cancellation.Token, runner.Cancellation);
		Assert.Equal(["logs", "--no-color", "--tail", "12", "--follow", "web"], runner.Arguments.Skip(7));
	}

	[Fact]
	public async Task LogsForwardCancellationToTheStreamingRunnerAsync()
	{
		await this.RunAsync("install", this.CreateBundle("1.0", false));
		var runner = new LogRunner(0);
		var manager = new InstallationManager(_store, new DockerHost(_store, runner));
		using var cancellation = new CancellationTokenSource();
		cancellation.Cancel();

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.ExecuteAsync(
			ExecutorArguments.Parse(["logs", "--name", "example", "--follow"]), cancellation.Token));
		Assert.Equal(cancellation.Token, runner.Cancellation);
	}

	[Fact]
	public async Task InfrastructureRestartPreservesContainerAndUninstallRemovesAnonymousVolumesAsync()
	{
		using var bundle = ContainerBundle.Open(this.CreateBundle("1.0", false));
		var runner = new StorageRunner();
		var host = new DockerHost(_store, runner);
		await host.StartServiceAsync(bundle, bundle.Plan.Services.Single(service => service.Id == "redis"), CancellationToken.None);
		Assert.Contains("--no-recreate", Assert.Single(runner.Calls, arguments => arguments[0] == "compose"));
		Assert.DoesNotContain("--env-file", Assert.Single(runner.Calls, arguments => arguments[0] == "compose"));
		var installation = new Installation { Name = "example", DataRoot = Path.Combine(_root, "data") };
		Directory.CreateDirectory(installation.DataRoot);
		File.WriteAllText(Path.Combine(installation.DataRoot, "keep"), "persistent");
		await host.UninstallAsync(installation, false, CancellationToken.None);
		Assert.Equal(new[] { "rm", "-f", "-v", "owned-container" }, Assert.Single(runner.Calls, arguments => arguments[0] == "rm"));
		Assert.Equal("persistent", File.ReadAllText(Path.Combine(installation.DataRoot, "keep")));
		Assert.All(runner.Calls.Where(arguments => arguments[0] == "ps"), arguments => Assert.Contains("label=org.zongsoft.containerizer.name=example", arguments));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task IngressCleansTemporaryVolumesOnlyWhenRecreatedAsync(bool recreated)
	{
		using var bundle = ContainerBundle.Open(this.CreateBundle("1.0", false));
		var service = bundle.Plan.Services.Single(item => item.Id == "web");
		service.Kind = "ingress";
		service.Mounts.Add(new() { Temporary = true, Target = "/data" });
		var runner = new StorageRunner { RecreatesContainer = recreated };
		await new DockerHost(_store, runner).StartServiceAsync(bundle, service, CancellationToken.None);
		var arguments = Assert.Single(runner.Calls, arguments => arguments[0] == "compose");
		Assert.Contains("--renew-anon-volumes", arguments);
		Assert.DoesNotContain("--no-recreate", arguments);

		if(recreated)
			Assert.Equal(new[] { "volume", "rm", new string('a', 64) }, Assert.Single(runner.Calls, call => call[0] == "volume" && call[1] == "rm"));
		else
			Assert.DoesNotContain(runner.Calls, call => call[0] == "volume");
	}

	[Fact]
	public void DistributionRequiresTargetConditions()
	{
		var path = this.CreateBundle("1.0", false, distribution: "debian@13");
		var plan = Files.Load(Path.Combine(path, ContainerBundlePlan.FileName), ProtocolJson.Default.ContainerBundlePlan);
		Assert.Equal(1, plan.Schema);
		plan.Target = null;
		SavePlan(path, plan);

		Assert.Equal(4, Assert.Throws<ContainerizationException>(() => ContainerBundle.Open(path)).Code);
	}

	[Theory]
	[InlineData(0)]
	[InlineData(2)]
	[InlineData(3)]
	[InlineData(4)]
	public void OtherDeliveryProtocolsAreRejected(int schema)
	{
		var path = this.CreateBundle("1.0", false);
		var plan = Files.Load(Path.Combine(path, ContainerBundlePlan.FileName), ProtocolJson.Default.ContainerBundlePlan);
		plan.Schema = schema;
		SavePlan(path, plan);

		Assert.Equal(3, Assert.Throws<ContainerizationException>(() => ContainerBundle.Open(path)).Code);

		_store.Save(new Installation { Name = plan.Name, Schema = schema });
		Assert.Equal(3, Assert.Throws<ContainerizationException>(() => _store.Load(plan.Name)).Code);
	}

	private sealed class StorageRunner : IProcessRunner
	{
		private bool _started;
		public bool RecreatesContainer { get; set; }
		public List<string[]> Calls { get; } = [];
		public Task<int> StreamAsync(string executable, IReadOnlyList<string> arguments, string directory, CancellationToken cancellation) => throw new NotSupportedException();

		public Task<ProcessResult> RunAsync(string executable, IReadOnlyList<string> arguments, string directory, CancellationToken cancellation, int timeoutSeconds = 900)
		{
			this.Calls.Add(arguments.ToArray());
			if(arguments[0] == "compose")
				_started = true;
			var output = arguments[0] switch
			{
				"ps" => _started && this.RecreatesContainer ? "replacement-container\n" : "owned-container\n",
				"inspect" => "[{\"Config\":{\"Labels\":{\"org.zongsoft.containerizer.service\":\"redis\"}},\"Mounts\":[{\"Type\":\"volume\",\"Destination\":\"/data\",\"Name\":\"" + new string('a', 64) + "\"}]}]",
				_ => "",
			};
			return Task.FromResult(new ProcessResult(0, output, ""));
		}
	}

	private sealed class MaintenanceRunner(InstallationStore store) : IProcessRunner
	{
		private readonly Dictionary<string, string> _policies = new() { ["web"] = "on-failure", ["nginx"] = "always", ["redis"] = "unless-stopped" };
		public bool StopFails { get; set; }
		public List<string[]> Calls { get; } = [];
		public Task<int> StreamAsync(string executable, IReadOnlyList<string> arguments, string directory, CancellationToken cancellation) => throw new NotSupportedException();

		public Task<ProcessResult> RunAsync(string executable, IReadOnlyList<string> arguments, string directory, CancellationToken cancellation, int timeoutSeconds = 900)
		{
			this.Calls.Add(arguments.ToArray());
			var service = arguments[^1];
			if(arguments[0] == "ps")
				return Task.FromResult(new ProcessResult(0, "web\nnginx\nredis\n", ""));
			if(arguments[0] == "inspect")
				return Task.FromResult(new ProcessResult(0, System.Text.Json.JsonSerializer.Serialize(new[]
				{
					new
					{
						Config = new { Labels = new Dictionary<string, string> { ["org.zongsoft.containerizer.service"] = service } },
						HostConfig = new { RestartPolicy = new { Name = _policies[service], MaximumRetryCount = service == "web" ? 3 : 0 } },
					},
				}), ""));

			var state = store.Load("example");
			Assert.True(state.IsInMaintenance);
			Assert.Equal(service == "web" ? "on-failure:3" : "always", state.RestartPolicies[service]);

			if(arguments[0] == "update")
				_policies[service] = "no";

			return Task.FromResult(new ProcessResult(this.StopFails && arguments[0] == "stop" && service == "nginx" ? 1 : 0, "", ""));
		}
	}

	private sealed class LogRunner(int exitCode) : IProcessRunner
	{
		public string Executable { get; private set; }
		public IReadOnlyList<string> Arguments { get; private set; }
		public string Directory { get; private set; }
		public CancellationToken Cancellation { get; private set; }

		public Task<int> StreamAsync(string executable, IReadOnlyList<string> arguments, string directory, CancellationToken cancellation)
		{
			this.Executable = executable;
			this.Arguments = arguments;
			this.Directory = directory;
			this.Cancellation = cancellation;
			cancellation.ThrowIfCancellationRequested();
			return Task.FromResult(exitCode);
		}

		public Task<ProcessResult> RunAsync(string executable, IReadOnlyList<string> arguments, string directory, CancellationToken cancellation, int timeoutSeconds = 900) => throw new NotSupportedException();
	}

	private static ContainerBundlePlan.TargetSystem CreateTarget(string distribution)
	{
		var parts = distribution.Split('@');
		var target = new ContainerBundlePlan.TargetSystem
		{
			Manager = parts[0] == "debian" ? "apt" : "dnf",
			Image = $"example.com/{parts[0]}:{parts[1]}",
			Release = { ["ID"] = parts[0], ["VERSION_ID"] = parts[1] == "9" ? "9.*" : parts[1] },
		};

		if(distribution == "alinux@4")
		{
			target.Release["ALINUX_MINOR_ID"] = "0";
			target.Release["PLATFORM_ID"] = "platform:alnx4";
		}

		return target;
	}

	private string CreateBundle(string version, bool migration, bool changedInfrastructure = false, string configuration = null, string[] bootstrapRequirements = null, string imageSetting = null, string distribution = null, string variant = null)
	{
		var directory = Path.Combine(_root, "bundle-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(directory);
		var plan = new ContainerBundlePlan { Name = "example", Version = version, Architecture = "x64", Project = "containerizer-example-" + Files.HashText("example")[..8], DataRoot = "/var/lib/containerizer/data/example" };

		if(configuration != null)
		{
			Directory.CreateDirectory(Path.Combine(directory, "config/nginx"));
			File.WriteAllText(Path.Combine(directory, "config/nginx/site.conf"), configuration);
		}

		foreach(var file in new[] { "containerizer", "compose.yaml", "install.sh", "uninstall.sh", "images/redis.tar", "images/web.tar" })
		{
			var path = Path.Combine(directory, file);
			Directory.CreateDirectory(Path.GetDirectoryName(path));
			File.WriteAllText(path, file);
		}

		foreach(var id in new[] { "redis", "web" })
			plan.Services.Add(new() { Id = id, Kind = id == "redis" ? "infrastructure" : "application", ConfigurationHash = id == "redis" && changedInfrastructure ? "changed" : "same", Image = new() { Id = "sha256:" + new string('a', 64), Digest = "sha256:" + new string('b', 64), Reference = "containerizer/" + plan.Project + "/" + id + ":locked", Platform = "linux/amd64", Archive = "images/" + id + ".tar" } });

		if(imageSetting != null)
		{
			var app = plan.Services[1];
			app.Image.Id = "sha256:" + Files.HashText(imageSetting);
			app.Image.Digest = null;
			app.Image.SourceReference = "team/web:release";
			app.ConfigurationHash = Files.HashText(imageSetting);
			app.Mounts.Add(new() { Source = "config/web/settings.txt", Target = "/app/settings.txt", ReadOnly = true });
			Files.Write(Path.Combine(directory, "config/web/settings.txt"), imageSetting);
		}

		if(configuration != null)
			plan.Services.Add(new() { Id = "nginx", Kind = "ingress", Image = new() { Id = plan.Services[1].Image.Id, Reference = "containerizer/" + plan.Project + "/nginx:locked", Platform = "linux/amd64", Archive = "images/web.tar" }, Mounts = [new() { Source = "config/nginx/site.conf", Target = "/etc/nginx/conf.d/site.conf", ReadOnly = true }] });

		if(migration)
		{
			Directory.CreateDirectory(Path.Combine(directory, "migration"));
			File.WriteAllText(Path.Combine(directory, "migration/migration.tar.gz"), "opaque migration archive");
			File.WriteAllText(Path.Combine(directory, "migration/migration.sh"), "opaque migration script");
			plan.Migrations.Add(new() { Version = "1.0", Archive = "migration/migration.tar.gz", Script = "migration/migration.sh", Identity = Files.HashText(Files.Hash(Path.Combine(directory, "migration/migration.tar.gz")) + Files.Hash(Path.Combine(directory, "migration/migration.sh"))) });
		}

		if(bootstrapRequirements != null)
			distribution ??= "rocky@9";

		if(distribution != null)
		{
			plan.Distribution = distribution;
			plan.Target = CreateTarget(distribution);
			plan.Bootstrap.Profile = $"{distribution}_x64";

			if(variant != null)
				plan.Target.Release["VARIANT_ID"] = variant;
		}

		if(bootstrapRequirements == null)
			plan.Bootstrap.Mode = "existing";
		else if(plan.Target.Manager == "apt")
		{
			const string FILE = "packages/docker-ce.deb";
			var path = Path.Combine(directory, FILE);
			Files.Write(path, "opaque DEB fixture");
			plan.Bootstrap.Packages.Add(new() { Name = "docker-ce", Path = FILE, Hash = Files.Hash(path), Length = new FileInfo(path).Length });
		}
		else
		{
			plan.Bootstrap.Requirements = [.. bootstrapRequirements];
			plan.Bootstrap.Repository = "packages/repodata";
			Directory.CreateDirectory(Path.Combine(directory, "packages", "repodata", "nested"));
			File.WriteAllText(Path.Combine(directory, plan.Bootstrap.Repository, "repomd.xml"), "<repomd>fixture</repomd>");
			File.WriteAllBytes(Path.Combine(directory, plan.Bootstrap.Repository, "nested", "primary.xml.gz"), [0, 1, 254, 255]);

			foreach(var name in new[] { "docker-ce", "docker-compose-plugin", "coreutils", "coreutils-single", "curl", "curl-minimal" })
			{
				var relative = $"packages/{name}.rpm";
				var path = Path.Combine(directory, relative);
				File.WriteAllText(path, $"opaque {name} RPM fixture");
				plan.Bootstrap.Packages.Add(new() { Name = name, Version = "1.0", Architecture = "x86_64", Path = relative, Hash = Files.Hash(path), Length = new FileInfo(path).Length });
			}
		}

		plan.Files = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Select(path => new ContainerBundlePlan.FileEntry { Path = Path.GetRelativePath(directory, path).Replace('\\', '/'), Hash = Files.Hash(path), Length = new FileInfo(path).Length }).ToList();
		SavePlan(directory, plan);
		return directory;
	}

	private static void SavePlan(string directory, ContainerBundlePlan plan)
	{
		var path = Path.Combine(directory, ContainerBundlePlan.FileName);
		Files.Save(path, plan, ProtocolJson.Default.ContainerBundlePlan);
		var files = plan.Files.Append(new() { Path = ContainerBundlePlan.FileName, Hash = Files.Hash(path) });
		Files.Write(Path.Combine(directory, "checksums.sha256"), string.Join('\n', files.Select(file => file.Hash + "  " + file.Path)) + "\n", true);
	}

	[Theory]
	[InlineData(false, false)]
	[InlineData(true, false)]
	[InlineData(false, true)]
	public async Task OnlineMirrorsKeepPinnedIdentityAndReuseCachedImagesAsync(bool wrongMirror, bool cached)
	{
		using var bundle = ContainerBundle.Open(this.CreateBundle("1.0", false));
		bundle.Plan.Services.RemoveAt(1);
		var image = bundle.Plan.Services[0].Image;
		image.Mode = "online";
		image.Repository = "docker.io/library/redis";
		var runner = new OnlineImageRunner(image, wrongMirror, cached);
		var sources = new RegistryMirrors { Registries = new() { ["docker.io"] = ["mirror.example.com/docker.io"] } };
		await new DockerHost(_store, runner, sources).PrepareImagesAsync(bundle, TestContext.Current.CancellationToken);
		Assert.Equal(cached ? 0 : wrongMirror ? 2 : 1, runner.Calls.Count(arguments => arguments[0] == "pull"));
		Assert.All(runner.Calls.Where(arguments => arguments[0] == "pull"), arguments => Assert.EndsWith($"@{image.Digest}", arguments[^1], StringComparison.Ordinal));
		Assert.Equal(["tag", image.Id, image.Reference], Assert.Single(runner.Calls, arguments => arguments[0] == "tag"));
		Assert.Equal("docker.io/library/redis", image.Repository);
	}

	private sealed class OnlineImageRunner(ImagePlan image, bool wrongMirror, bool cached) : IProcessRunner
	{
		public List<string[]> Calls { get; } = [];
		private bool _pulled;
		public Task<int> StreamAsync(string executable, IReadOnlyList<string> arguments, string directory, CancellationToken cancellation) => throw new NotSupportedException();

		public Task<ProcessResult> RunAsync(string executable, IReadOnlyList<string> arguments, string directory, CancellationToken cancellation, int timeoutSeconds = 900)
		{
			this.Calls.Add(arguments.ToArray());
			if(arguments[0] == "pull")
				_pulled = true;

			if(arguments[0] == "image")
			{
				if(!cached && !_pulled)
					return Task.FromResult(new ProcessResult(1, "", "image missing"));
				var reference = arguments[^1];
				var id = wrongMirror && reference.StartsWith("mirror.example.com", StringComparison.Ordinal) ? $"sha256:{new string('f', 64)}" : image.Id;
				return Task.FromResult(new ProcessResult(0, System.Text.Json.JsonSerializer.Serialize(new[] { new { Id = id, Os = "linux", Architecture = "amd64", RepoDigests = new[] { reference } } }), ""));
			}

			return Task.FromResult(new ProcessResult(0, "", ""));
		}
	}

	private sealed class ImportedImageRunner(bool wrongArchitecture, bool cached) : IProcessRunner
	{
		public List<string> PublishedTags { get; } = [];
		public int ImageLoadCount { get; private set; }
		public Task<int> StreamAsync(string executable, IReadOnlyList<string> arguments, string directory, CancellationToken cancellation) => throw new NotSupportedException();

		public Task<ProcessResult> RunAsync(string executable, IReadOnlyList<string> arguments, string directory, CancellationToken cancellation, int timeoutSeconds = 900)
		{
			var id = "sha256:" + new string('a', 64);

			if(arguments[0] == "image" && arguments[1] == "load")
				this.ImageLoadCount++;

			if(arguments[0] == "tag")
			{
				Assert.Equal(id, arguments[1]);
				this.PublishedTags.Add(arguments[2]);
			}

			if(arguments[0] == "image" && arguments[1] == "inspect")
			{
				if(arguments[2] != id || !cached && this.ImageLoadCount == 0)
					return Task.FromResult(new ProcessResult(1, "", "Only the imported image ID and upstream localhost tag exist."));

				return Task.FromResult(new ProcessResult(0, "[{\"Id\":\"" + id + "\",\"Os\":\"linux\",\"Architecture\":\"" + (wrongArchitecture ? "arm64" : "amd64") + "\"}]", ""));
			}

			return Task.FromResult(new ProcessResult(0, "", ""));
		}
	}

	private sealed class BootstrapRunner : IProcessRunner
	{
		public bool Engine { get; init; }
		public bool Compose { get; init; } = true;
		public List<(string Executable, string[] Arguments)> Calls { get; } = [];
		public Task<int> StreamAsync(string executable, IReadOnlyList<string> arguments, string directory, CancellationToken cancellation) => throw new NotSupportedException();

		public Task<ProcessResult> RunAsync(string executable, IReadOnlyList<string> arguments, string directory, CancellationToken cancellation, int timeoutSeconds = 900)
		{
			this.Calls.Add((executable, arguments.ToArray()));
			var missing = executable == "sh" && !this.Engine || executable == "docker" && arguments[0] == "compose" && !this.Compose;
			return Task.FromResult(new ProcessResult(missing ? 1 : 0, "", ""));
		}
	}

	private sealed class HealthRunner(string failure) : IProcessRunner
	{
		public Task<int> StreamAsync(string executable, IReadOnlyList<string> arguments, string directory, CancellationToken cancellation) => throw new NotSupportedException();

		public Task<ProcessResult> RunAsync(string executable, IReadOnlyList<string> arguments, string directory, CancellationToken cancellation, int timeoutSeconds = 900)
		{
			var output = arguments[0] == "ps" ? failure == "missing" ? "" : "redis-container-id" :
				failure == "no-health" ? "[{\"State\":{\"Running\":true}}]" : "[{\"State\":{\"Running\":false,\"Health\":{\"Status\":\"unhealthy\"}}}]";
			return Task.FromResult(new ProcessResult(0, output, ""));
		}
	}

	private sealed class FakeInstallationHost : IInstallationHost
	{
		public List<string> Calls { get; } = [];
		public int MigrationApplyCount { get; private set; }
		public List<string> MigrationPaths { get; } = [];
		public bool MigrationFails { get; set; }
		public bool ImagePreparationFails { get; set; }
		public bool TargetVerificationFails { get; set; }
		public bool StopFails { get; set; }
		public Func<ServicePlan, CancellationToken, Task> CheckingHealth { get; set; }
		public bool FinalPurgeFails { get; set; }
		public Action<Installation> Stopping { get; set; }
		public Action<Installation> PreparingDirectories { get; set; }
		public int ExecutorChecks { get; private set; }
		public int UninstallCount { get; private set; }
		public Task VerifyTargetAsync(ContainerBundle bundle, Installation installation, CancellationToken cancellation) => this.TargetVerificationFails ? throw new ContainerizationException(3, "Simulated target failure") : Task.CompletedTask;

		public Task InstallExecutorAsync(ContainerBundle bundle, CancellationToken cancellation)
		{
			this.ExecutorChecks++;
			return Task.CompletedTask;
		}

		public Task PrepareBootstrapAsync(ContainerBundle bundle, Installation installation, CancellationToken cancellation) => Task.CompletedTask;
		public Task PrepareImagesAsync(ContainerBundle bundle, CancellationToken cancellation) => this.ImagePreparationFails ? throw new ContainerizationException(5, "Simulated image failure") : Task.CompletedTask;
		public Task PrepareDirectoriesAsync(ContainerBundle bundle, Installation installation, CancellationToken cancellation)
		{
			this.PreparingDirectories?.Invoke(installation);
			return Task.CompletedTask;
		}
		public Task StartServiceAsync(ContainerBundle bundle, ServicePlan service, CancellationToken cancellation) { this.Calls.Add("start:" + service.Id); return Task.CompletedTask; }
		public Task WaitForHealthAsync(ContainerBundle bundle, ServicePlan service, CancellationToken cancellation)
		{
			this.Calls.Add("health:" + service.Id);
			return this.CheckingHealth?.Invoke(service, cancellation) ?? Task.CompletedTask;
		}
		public Task StopApplicationsAsync(Installation installation, CancellationToken cancellation)
		{
			this.Stopping?.Invoke(installation);
			this.Calls.Add("stop");
			if(this.StopFails)
				throw new ContainerizationException(4, "Simulated stop failure");
			return Task.CompletedTask;
		}
		public Task RestoreRestartPoliciesAsync(ContainerBundle bundle, CancellationToken cancellation) => Task.CompletedTask;
		public Task RestartServiceAsync(ContainerBundle bundle, ServicePlan service, CancellationToken cancellation) { this.Calls.Add("restart:" + service.Id); return Task.CompletedTask; }
		public Task<int> RunMigrationAsync(ContainerBundle bundle, ContainerBundlePlan.Migration migration, string stateDirectory, string operation, string logPath, CancellationToken cancellation)
		{
			this.Calls.Add("migration:" + operation);
			this.MigrationPaths.Add(stateDirectory);

			if(operation == "apply")
			{
				this.MigrationApplyCount++;
				return Task.FromResult(this.MigrationFails ? 1 : 0);
			}

			return Task.FromResult(0);
		}
		public Task UninstallAsync(Installation installation, bool purge, CancellationToken cancellation) { this.UninstallCount++; return Task.CompletedTask; }
		public Task FinalizePurgeAsync(Installation installation, CancellationToken cancellation) => this.FinalPurgeFails ? throw new ContainerizationException(9, "Simulated cleanup failure") : Task.CompletedTask;
		public Task StreamLogsAsync(Installation installation, ExecutorArguments arguments, CancellationToken cancellation) => Task.CompletedTask;
	}
}
