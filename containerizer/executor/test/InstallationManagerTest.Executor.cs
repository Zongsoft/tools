using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

using Zongsoft.Tools.Containerizer.Protocol;
using Zongsoft.Tools.Containerizer.Execution;

namespace Zongsoft.Tools.Containerizer.Executor.Tests;

partial class InstallationManagerTest
{
	public static bool IsWindows => OperatingSystem.IsWindows();

	[Theory]
	[InlineData(null, "3.1.2", true)]
	[InlineData("3.1.9", "3.1.10", true)]
	[InlineData("3.1.10", "3.1.9", false)]
	[InlineData("3.1.2", "3.1.2", false)]
	[InlineData("3.1.2.0", "3.1.2", false)]
	[InlineData("3.1.2", null, false)]
	[InlineData(null, null, false)]
	public async Task ExecutorUpdateRequiresNewerVersionEvenWithSameProtocolAsync(string current, string candidate, bool update)
	{
		using var bundle = ContainerBundle.Open(this.CreateBundle("9.0", false));
		var runner = new ExecutorRunner(_store.ExecutorPath, Protocol(current), Protocol(candidate));
		var host = new DockerHost(_store, runner);
		this.SeedExecutor();
		var marker = Path.Combine(_store.StateRoot, "executor.identity");
		var expected = update ? "containerizer" : "previous";

		await host.InstallExecutorAsync(bundle, TestContext.Current.CancellationToken);
		Assert.Equal(expected, File.ReadAllText(_store.ExecutorPath));
		Assert.Equal(Files.Hash(_store.ExecutorPath), File.ReadAllText(marker).Trim());
	}

	[Theory]
	[InlineData("{\"tool\":\"other\",\"minimum\":1,\"maximum\":1}")]
	[InlineData("{\"tool\":\"containerizer\",\"minimum\":2,\"maximum\":2,\"version\":\"4.0.0\"}")]
	[InlineData("{\"tool\":\"containerizer\",\"minimum\":1,\"maximum\":1,\"version\":null}")]
	[InlineData("{\"tool\":\"containerizer\",\"minimum\":1,\"maximum\":1,\"version\":\"unknown\"}")]
	[InlineData("invalid")]
	public async Task ExecutorUpdateRejectsInvalidCandidateAsync(string response)
	{
		using var bundle = ContainerBundle.Open(this.CreateBundle("1.0", false));
		this.SeedExecutor();
		var host = new DockerHost(_store, new ExecutorRunner(_store.ExecutorPath, Protocol(null), response));

		var failure = await Assert.ThrowsAsync<ContainerizationException>(() => host.InstallExecutorAsync(bundle, TestContext.Current.CancellationToken));
		Assert.Equal(3, failure.Code);
		this.AssertPreviousExecutor();
	}

	[Fact]
	public async Task ExecutorUpdateInstallsOnceAndKeepsIdenticalExecutableAsync()
	{
		using var bundle = ContainerBundle.Open(this.CreateBundle("1.0", false));
		var host = new DockerHost(_store, new ExecutorRunner(_store.ExecutorPath, Protocol(null), Protocol(null)));
		await host.InstallExecutorAsync(bundle, TestContext.Current.CancellationToken);
		var marker = Path.Combine(_store.StateRoot, "executor.identity");
		Assert.Equal("containerizer", File.ReadAllText(_store.ExecutorPath));
		Assert.Equal(Files.Hash(_store.ExecutorPath), File.ReadAllText(marker));

		var stamp = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		File.SetLastWriteTimeUtc(_store.ExecutorPath, stamp);
		File.SetLastWriteTimeUtc(marker, stamp);
		await host.InstallExecutorAsync(bundle, TestContext.Current.CancellationToken);
		Assert.Equal(stamp, File.GetLastWriteTimeUtc(_store.ExecutorPath));
		Assert.Equal(stamp, File.GetLastWriteTimeUtc(marker));
	}

	[Theory]
	[InlineData("missing")]
	[InlineData("mismatch")]
	public async Task ExecutorUpdateRejectsUnknownTargetBeforeRunningItAsync(string reason)
	{
		using var bundle = ContainerBundle.Open(this.CreateBundle("1.0", false));
		this.SeedExecutor();
		var marker = Path.Combine(_store.StateRoot, "executor.identity");

		if(reason == "missing")
			File.Delete(marker);
		else
			File.WriteAllText(marker, "unknown");

		var host = new DockerHost(_store, new ExecutorRunner(_store.ExecutorPath, Protocol(null), Protocol("3.2.0"))
		{
			Probing = _ => Assert.Fail("An unowned executor was probed."),
		});

		var failure = await Assert.ThrowsAsync<ContainerizationException>(() => host.InstallExecutorAsync(bundle, TestContext.Current.CancellationToken));
		Assert.Equal(3, failure.Code);
		Assert.Equal("previous", File.ReadAllText(_store.ExecutorPath));
		Assert.Equal(reason == "missing" ? null : "unknown", File.Exists(marker) ? File.ReadAllText(marker) : null);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ExecutorUpdateChecksCandidateHashBeforeProbeAndBeforePublicationAsync(bool duringProbe)
	{
		using var bundle = ContainerBundle.Open(this.CreateBundle("1.0", false));
		this.SeedExecutor();
		var candidate = Path.Combine(bundle.Directory, "containerizer");

		if(!duringProbe)
			File.WriteAllText(candidate, "tampered");

		var host = new DockerHost(_store, new ExecutorRunner(_store.ExecutorPath, Protocol(null), Protocol("3.2.0"))
		{
			Probing = path =>
			{
				if(path != _store.ExecutorPath)
				{
					Assert.True(duringProbe);
					File.WriteAllText(path, "tampered");
				}
			},
		});

		var failure = await Assert.ThrowsAsync<ContainerizationException>(() => host.InstallExecutorAsync(bundle, TestContext.Current.CancellationToken));
		Assert.Equal(4, failure.Code);
		this.AssertPreviousExecutor();
	}

	[Fact]
	public async Task ExecutorUpdateKeepsOtherRegistrationsAndRejectsUnsupportedSchemasAsync()
	{
		using var bundle = ContainerBundle.Open(this.CreateBundle("1.0", false));
		this.SeedExecutor();
		var other = new Installation { Name = "other", Schema = 2 };
		_store.Save(other);
		var host = new DockerHost(_store, new ExecutorRunner(_store.ExecutorPath, Protocol(null), Protocol("3.2.0")));
		await Assert.ThrowsAsync<ContainerizationException>(() => host.InstallExecutorAsync(bundle, TestContext.Current.CancellationToken));
		this.AssertPreviousExecutor();

		other.Schema = 1;
		_store.Save(other);
		var path = Path.Combine(_store.GetApplicationPath("other"), "installation.json");
		var hash = Files.Hash(path);
		await host.InstallExecutorAsync(bundle, TestContext.Current.CancellationToken);
		Assert.Equal(hash, Files.Hash(path));
		Assert.Equal("containerizer", File.ReadAllText(_store.ExecutorPath));
	}

	[Theory(Skip = "Requires Unix symbolic links.", SkipWhen = nameof(IsWindows))]
	[InlineData("target")]
	[InlineData("marker")]
	public async Task ExecutorUpdateRejectsLinksAsync(string entry)
	{
		using var bundle = ContainerBundle.Open(this.CreateBundle("1.0", false));
		this.SeedExecutor();
		var path = entry == "target" ? _store.ExecutorPath : Path.Combine(_store.StateRoot, "executor.identity");
		var external = Path.Combine(_root, "external");
		File.Move(path, external);
		File.CreateSymbolicLink(path, external);
		var host = new DockerHost(_store, new ExecutorRunner(_store.ExecutorPath, Protocol(null), Protocol("3.2.0")));

		await Assert.ThrowsAsync<ContainerizationException>(() => host.InstallExecutorAsync(bundle, TestContext.Current.CancellationToken));
		Assert.Equal(external, new FileInfo(path).LinkTarget);
		this.AssertPreviousExecutor();
	}

	[Fact]
	public async Task ExecutorUpdateHonorsHostLockAndCancellationAsync()
	{
		using var bundle = ContainerBundle.Open(this.CreateBundle("1.0", false));
		this.SeedExecutor();
		using var cancellation = new CancellationTokenSource();
		var host = new DockerHost(_store, new ExecutorRunner(_store.ExecutorPath, Protocol(null), Protocol("3.2.0"))
		{
			Probing = _ => cancellation.Cancel(),
		});

		using(_store.AcquireHostLock())
		{
			var failure = await Assert.ThrowsAsync<ContainerizationException>(() => host.InstallExecutorAsync(bundle, cancellation.Token));
			Assert.Equal(8, failure.Code);
		}

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.InstallExecutorAsync(bundle, cancellation.Token));
		this.AssertPreviousExecutor();
	}

	[Theory(Skip = "Requires Windows file sharing modes.", SkipUnless = nameof(IsWindows))]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ExecutorUpdateRollsBackIfIdentityCannotBeReplacedAsync(bool existing)
	{
		// Windows 的共享模式可以单独禁止替换标记，仍允许校验原摘要。
		using var bundle = ContainerBundle.Open(this.CreateBundle("1.0", false));
		this.SeedExecutor();
		if(!existing)
			File.Delete(_store.ExecutorPath);

		var marker = Path.Combine(_store.StateRoot, "executor.identity");
		var previous = File.ReadAllText(marker);
		var host = new DockerHost(_store, new ExecutorRunner(_store.ExecutorPath, Protocol(null), Protocol("3.2.0")));

		using(File.Open(marker, FileMode.Open, FileAccess.Read, FileShare.Read))
			await Assert.ThrowsAsync<UnauthorizedAccessException>(() => host.InstallExecutorAsync(bundle, TestContext.Current.CancellationToken));

		Assert.Equal(previous, File.ReadAllText(marker));
		Assert.Equal(existing, File.Exists(_store.ExecutorPath));
		if(existing)
			this.AssertPreviousExecutor();

		Assert.Equal(existing ? [_store.ExecutorPath] : Array.Empty<string>(), Directory.GetFiles(Path.GetDirectoryName(_store.ExecutorPath)));
		Assert.Equal([marker], Directory.GetFiles(_store.StateRoot));
		await host.InstallExecutorAsync(bundle, TestContext.Current.CancellationToken);
		Assert.Equal("containerizer", File.ReadAllText(_store.ExecutorPath));
		Assert.Equal(Files.Hash(_store.ExecutorPath), File.ReadAllText(marker));
	}

	[Theory]
	[InlineData("3.2.0", "3.1.0")]
	[InlineData("3.2.0", null)]
	[InlineData(null, null)]
	public async Task ExecutorUpdateCannotDowngradeToResolveProtocolConflictAsync(string current, string candidate)
	{
		using var bundle = ContainerBundle.Open(this.CreateBundle("1.0", false));
		this.SeedExecutor();
		var unsupported = Protocol(current).Replace("\"minimum\":1,\"maximum\":1", "\"minimum\":2,\"maximum\":2");
		var host = new DockerHost(_store, new ExecutorRunner(_store.ExecutorPath, unsupported, Protocol(candidate)));
		var failure = await Assert.ThrowsAsync<ContainerizationException>(() => host.InstallExecutorAsync(bundle, TestContext.Current.CancellationToken));
		Assert.Equal(3, failure.Code);
		this.AssertPreviousExecutor();
	}

	[Fact]
	public async Task ExecutorUpdateRechecksOwnershipAfterProbingCandidateAsync()
	{
		using var bundle = ContainerBundle.Open(this.CreateBundle("1.0", false));
		this.SeedExecutor();
		var marker = Path.Combine(_store.StateRoot, "executor.identity");
		var host = new DockerHost(_store, new ExecutorRunner(_store.ExecutorPath, Protocol(null), Protocol("3.2.0"))
		{
			Probing = path =>
			{
				if(path != _store.ExecutorPath)
					File.WriteAllText(marker, "changed");
			},
		});

		var failure = await Assert.ThrowsAsync<ContainerizationException>(() => host.InstallExecutorAsync(bundle, TestContext.Current.CancellationToken));
		Assert.Equal(3, failure.Code);
		Assert.Equal("changed", File.ReadAllText(marker));
		Assert.Equal("previous", File.ReadAllText(_store.ExecutorPath));
	}

	private void SeedExecutor()
	{
		Files.Write(_store.ExecutorPath, "previous");
		Files.Write(Path.Combine(_store.StateRoot, "executor.identity"), Files.Hash(_store.ExecutorPath));
	}

	private void AssertPreviousExecutor()
	{
		Assert.Equal("previous", File.ReadAllText(_store.ExecutorPath));
		Assert.Equal(Files.Hash(_store.ExecutorPath), File.ReadAllText(Path.Combine(_store.StateRoot, "executor.identity")).Trim());
	}

	private static string Protocol(string version) => version == null ?
		"{\"tool\":\"containerizer\",\"minimum\":1,\"maximum\":1}" :
		$"{{\"tool\":\"containerizer\",\"minimum\":1,\"maximum\":1,\"version\":\"{version}\"}}";

	private sealed class ExecutorRunner(string target, string current, string candidate) : IProcessRunner
	{
		public Action<string> Probing { get; init; }

		public Task<ProcessResult> RunAsync(string executable, IReadOnlyList<string> arguments, string directory, CancellationToken cancellation, int timeoutSeconds = 900)
		{
			Assert.Equal(["--protocol"], arguments);
			this.Probing?.Invoke(executable);
			return Task.FromResult(new ProcessResult(0, executable == target ? current : candidate, ""));
		}

		public Task<int> StreamAsync(string executable, IReadOnlyList<string> arguments, string directory, CancellationToken cancellation) => throw new NotSupportedException();
	}
}
