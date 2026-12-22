using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

using Zongsoft.Tools.Containerizer.Protocol;
using Zongsoft.Tools.Containerizer.Execution;

namespace Zongsoft.Tools.Containerizer.Executor.Tests;

public sealed class StoragePathsTest : IDisposable
{
	private readonly string _root = Path.Combine(Path.GetTempPath(), "containerizer-storage-" + Guid.NewGuid().ToString("N"));
	private readonly InstallationStore _store;
	private readonly StorageProcessRunner _runner = new();
	private readonly DockerHost _host;

	public static bool IsLinux => OperatingSystem.IsLinux();

	public StoragePathsTest()
	{
		_store = new(Path.Combine(_root, "lib"), Path.Combine(_root, "log"), Path.Combine(_root, "cache"), Path.Combine(_root, "run"));
		_host = new(_store, _runner);
	}

	public void Dispose()
	{
		if(Directory.Exists(_root))
			Directory.Delete(_root, true);
	}

	[Fact]
	public async Task OrdinaryUninstallPreservesOwnedLogsAndCacheAndPurgeRemovesOnlyItsOwnAssetsAsync()
	{
		var installation = this.Register("example");
		var other = this.Register("other");
		var log = Path.Combine(_store.GetLogPath(installation.Name), "migration.log");
		var cache = Path.Combine(_store.GetCachePath(installation.Name), "package");
		File.WriteAllText(log, "attempt");
		File.WriteAllText(cache, "package");
		var manager = new InstallationManager(_store, _host);

		await manager.ExecuteAsync(ExecutorArguments.Parse(["uninstall", "--name", installation.Name]), CancellationToken.None);
		Assert.True(File.Exists(log));
		Assert.True(File.Exists(cache));
		Assert.Equal("Uninstalled", _store.Load(installation.Name).Status);

		await manager.ExecuteAsync(ExecutorArguments.Parse(["uninstall", "--name", installation.Name, "--purge"]), CancellationToken.None);
		Assert.False(Directory.Exists(_store.GetLogPath(installation.Name)));
		Assert.False(Directory.Exists(_store.GetCachePath(installation.Name)));
		Assert.False(Directory.Exists(_store.GetApplicationPath(installation.Name)));
		Assert.True(Directory.Exists(_store.GetLogPath(other.Name)));
		Assert.NotNull(_store.Load(other.Name));
		Assert.True(File.Exists(Path.Combine(_store.RuntimeRoot, installation.Name + ".lock")));
	}

	[Fact(Skip = "Requires Linux symbolic links.", SkipUnless = nameof(IsLinux))]
	public async Task PurgeUnlinksOwnedDataEntriesWithoutFollowingTargetsAsync()
	{
		var installation = this.Register("example");
		var data = Path.Combine(installation.DataRoot, "storage");
		RegisterDirectory(installation, installation.DataRoot);
		RegisterDirectory(installation, data);
		_store.Save(installation);

		var outside = Directory.CreateDirectory(Path.Combine(_root, "outside")).FullName;
		var file = Path.Combine(outside, "keep");
		File.WriteAllText(file, "untouched");
		var nested = Directory.CreateDirectory(Path.Combine(data, "nested")).FullName;
		var socket = Path.Combine(nested, "service.sock");
		var missing = Path.Combine(outside, "missing");
		File.CreateSymbolicLink(socket, missing);
		File.CreateSymbolicLink(Path.Combine(nested, "external"), file);
		Directory.CreateSymbolicLink(Path.Combine(data, "directory"), outside);
		Directory.CreateSymbolicLink(Path.Combine(installation.DataRoot, "cycle"), ".");
		var manager = new InstallationManager(_store, _host);

		await manager.ExecuteAsync(ExecutorArguments.Parse(["uninstall", "--name", installation.Name]), CancellationToken.None);
		Assert.Equal(missing, new FileInfo(socket).LinkTarget);

		await manager.ExecuteAsync(ExecutorArguments.Parse(["uninstall", "--name", installation.Name, "--purge"]), CancellationToken.None);
		Assert.False(Directory.Exists(installation.DataRoot));
		Assert.Null(_store.Load(installation.Name, false));
		Assert.Equal("untouched", File.ReadAllText(file));
		Assert.Equal([file], Directory.GetFileSystemEntries(outside));
	}

	[Theory(Skip = "Requires Linux symbolic links.", SkipUnless = nameof(IsLinux))]
	[InlineData("root")]
	[InlineData("ancestor")]
	[InlineData("marker")]
	[InlineData("dangling")]
	public async Task PurgeRejectsReplacedOwnershipPathsAndCanRetryAsync(string replacement)
	{
		var installation = new Installation { Name = "example", DataRoot = Path.Combine(_root, "parent", "data") };
		var data = installation.DataRoot;
		RegisterDirectory(installation, data);
		_store.Save(installation);

		var file = Path.Combine(data, "keep");
		File.WriteAllText(file, "data");
		var path = replacement switch
		{
			"ancestor" => Path.GetDirectoryName(data),
			"marker" => Path.Combine(data, ".containerizer-owner"),
			_ => data,
		};
		var moved = Path.Combine(_root, "moved");
		var manager = new InstallationManager(_store, _host);
		var purge = ExecutorArguments.Parse(["uninstall", "--name", installation.Name, "--purge"]);

		_runner.OnFindMounts = () =>
		{
			if(replacement == "marker")
			{
				File.Move(path, moved);
				File.CreateSymbolicLink(path, moved);
			}
			else
			{
				Directory.Move(path, moved);
				Directory.CreateSymbolicLink(path, replacement == "dangling" ? Path.Combine(_root, "missing") : moved);
			}
		};

		var failure = await Assert.ThrowsAsync<ContainerizationException>(() => manager.ExecuteAsync(purge, CancellationToken.None));
		Assert.Equal(9, failure.Code);
		var state = _store.Load(installation.Name);
		Assert.Equal("CleanupFailed", state.Status);
		Assert.True(state.PurgeResourcesCompleted);
		Assert.NotEmpty(state.Residuals);
		_runner.OnFindMounts = null;
		File.Delete(path);

		if(replacement == "marker")
			File.Move(moved, path);
		else
			Directory.Move(moved, path);

		Assert.Equal("data", File.ReadAllText(file));
		await manager.ExecuteAsync(purge, CancellationToken.None);
		Assert.False(Directory.Exists(data));
		Assert.Null(_store.Load(installation.Name, false));
	}

	[Theory(Skip = "Requires Linux symbolic links.", SkipUnless = nameof(IsLinux))]
	[InlineData("preexisting")]
	[InlineData("missing")]
	[InlineData("wrong")]
	[InlineData("mount")]
	public async Task PurgeKeepsDataAndLinksWhenOwnershipOrMountChecksFailAsync(string reason)
	{
		var installation = this.Register("example");
		var data = installation.DataRoot;
		RegisterDirectory(installation, data);
		var marker = Path.Combine(data, ".containerizer-owner");
		var link = Path.Combine(data, "link");
		var target = Path.Combine(_root, "outside");
		File.CreateSymbolicLink(link, target);

		switch(reason)
		{
			case "preexisting":
				installation.Directories.Single(item => item.Path == data).Created = false;
				break;
			case "missing":
				File.Delete(marker);
				break;
			case "wrong":
				File.WriteAllText(marker, "other");
				break;
			case "mount":
				_runner.MountPath = Directory.CreateDirectory(Path.Combine(data, "mounted")).FullName;
				break;
		}

		_store.Save(installation);
		var manager = new InstallationManager(_store, _host);
		var purge = ExecutorArguments.Parse(["uninstall", "--name", installation.Name, "--purge"]);
		var failure = await Assert.ThrowsAsync<ContainerizationException>(() => manager.ExecuteAsync(purge, CancellationToken.None));
		Assert.Equal(9, failure.Code);
		Assert.Equal("CleanupFailed", _store.Load(installation.Name).Status);
		Assert.Equal(target, new FileInfo(link).LinkTarget);
		Assert.Equal(reason != "missing", File.Exists(marker));
	}

	[Fact]
	public async Task InvalidOwnershipRetainsRegistrationAndPurgeCanBeRetriedAsync()
	{
		var installation = this.Register("example");
		var cache = _store.GetCachePath(installation.Name);
		var marker = Path.Combine(cache, ".containerizer-owner");
		var identity = File.ReadAllText(marker);
		File.WriteAllText(marker, "someone-else");
		var manager = new InstallationManager(_store, _host);

		await Assert.ThrowsAsync<ContainerizationException>(() => manager.ExecuteAsync(ExecutorArguments.Parse(["uninstall", "--name", installation.Name, "--purge"]), CancellationToken.None));
		Assert.Equal("CleanupFailed", _store.Load(installation.Name).Status);
		Assert.True(Directory.Exists(cache));

		File.WriteAllText(marker, identity);
		await manager.ExecuteAsync(ExecutorArguments.Parse(["uninstall", "--name", installation.Name, "--purge"]), CancellationToken.None);
		Assert.False(Directory.Exists(cache));
		Assert.Null(_store.Load(installation.Name, false));
	}

	[Fact]
	public async Task PurgeRejectsMountedCacheAndRetainsOwnershipMarkerAsync()
	{
		var installation = this.Register("example");
		var cache = _store.GetCachePath(installation.Name);
		_runner.MountPath = cache;
		await Assert.ThrowsAsync<ContainerizationException>(() => _host.UninstallAsync(installation, true, CancellationToken.None));
		Assert.True(File.Exists(Path.Combine(cache, ".containerizer-owner")));
		Assert.NotNull(_store.Load(installation.Name));
	}

	[Fact]
	public async Task PurgeRejectsLinksInsideCacheAsync()
	{
		if(OperatingSystem.IsWindows())
			return;

		var installation = this.Register("example");
		var cache = _store.GetCachePath(installation.Name);
		var target = Path.Combine(_root, "outside");
		Directory.CreateDirectory(target);
		var link = Path.Combine(cache, "linked");
		Directory.CreateSymbolicLink(link, target);

		try
		{
			await Assert.ThrowsAsync<ContainerizationException>(() => _host.UninstallAsync(installation, true, CancellationToken.None));
			Assert.True(Directory.Exists(target));
			Assert.True(File.Exists(Path.Combine(cache, ".containerizer-owner")));
		}
		finally
		{
			Directory.Delete(link);
		}
	}

	private Installation Register(string name)
	{
		var installation = new Installation { Name = name, DataRoot = Path.Combine(_root, "absent-data", name) };

		RegisterDirectory(installation, _store.GetLogPath(name));
		RegisterDirectory(installation, _store.GetCachePath(name));

		_store.Save(installation);
		return installation;
	}

	private static void RegisterDirectory(Installation installation, string path)
	{
		var token = Guid.NewGuid().ToString("N");
		Directory.CreateDirectory(path);
		File.WriteAllText(Path.Combine(path, ".containerizer-owner"), $"{installation.Name}/{token}");
		installation.Directories.Add(new() { Path = path, Token = token, Created = true });
	}

	private sealed class StorageProcessRunner : IProcessRunner
	{
		public string MountPath { get; set; }
		public Action OnFindMounts { get; set; }
		public Task<int> StreamAsync(string executable, IReadOnlyList<string> arguments, string directory, CancellationToken cancellation) => throw new NotSupportedException();

		public Task<ProcessResult> RunAsync(string executable, IReadOnlyList<string> arguments, string directory, CancellationToken cancellation, int timeoutSeconds = 900)
		{
			if(executable == "findmnt")
				this.OnFindMounts?.Invoke();

			var output = executable == "findmnt" ? JsonSerializer.Serialize(new { filesystems = this.MountPath == null ? Array.Empty<object>() : [new { target = this.MountPath }] }) : "";
			return Task.FromResult(new ProcessResult(0, output, ""));
		}
	}
}
