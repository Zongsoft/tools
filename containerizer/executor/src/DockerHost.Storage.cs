/*
 *   _____                                ______
 *  /_   /  ____  ____  ____  _________  / __/ /_
 *    / /  / __ \/ __ \/ __ \/ ___/ __ \/ /_/ __/
 *   / /__/ /_/ / / / / /_/ /\_ \/ /_/ / __/ /_
 *  /____/\____/_/ /_/\__  /____/\____/_/  \__/
 *                   /____/
 *
 * Authors:
 *   钟峰(Popeye Zhong) <zongsoft@qq.com>
 *
 * Copyright (c) Zongsoft Studio. All rights reserved.
 * The above copyright notice and this permission notice shall be included in all
 * AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
 *
 *
 * Licensed under the MIT License (see LICENSE).
 */

using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Execution;

partial class DockerHost
{
	#region 静态字段
	private static readonly string[] _forbiddenDataPaths = ["/", "/bin", "/boot", "/dev", "/etc", "/home", "/lib", "/lib64", "/proc", "/root", "/run", "/sbin", "/sys", "/usr", "/var", "/var/lib", "/var/log", "/var/cache", "/srv", "/tmp"];
	private static readonly string[] _forbiddenDataPrefixes = ["/bin/", "/boot/", "/dev/", "/etc/", "/lib/", "/lib64/", "/proc/", "/root/", "/run/", "/sbin/", "/sys/", "/usr/"];
	#endregion

	#region 公共方法
	public async Task PrepareDirectoriesAsync(ContainerBundle bundle, Installation installation, CancellationToken cancellation)
	{
		using var ownershipLock = store.AcquireHostLock();

		var paths = bundle.Plan.Services
			.SelectMany(service => service.Mounts)
			.Where(mount => !mount.ReadOnly && mount.Owned && !mount.Temporary)
			.Select(mount => mount.Source)
			.Prepend(bundle.Plan.DataRoot)
			.Distinct(StringComparer.Ordinal)
			.OrderBy(path => path.Length);

		foreach(var path in paths)
		{
			this.ValidateDataPath(path, installation.Name);
			this.PrepareOwnedDirectory(installation, path);
			var owner = bundle.Plan.Services.SelectMany(service => service.Mounts).Where(mount => mount.Source == path && !mount.ReadOnly).Select(mount => mount.User).Distinct(StringComparer.Ordinal).ToArray();

			if(owner.Length > 1)
				throw new ContainerizationException(3, Properties.Resources.DockerHost_29_Message);

			if(owner.Length == 1 && owner[0] != null)
			{
				if(!GetOwnerRegex().IsMatch(owner[0]))
					throw new ContainerizationException(3, Properties.Resources.DockerHost_30_Message);

				await this.RunCommandAsync("chown", [owner[0], path], null, cancellation);
			}
		}

		var logs = store.GetLogPath(installation.Name);
		this.PrepareOwnedDirectory(installation, logs);
		Files.CreatePrivateDirectory(logs);
	}

	public async Task UninstallAsync(Installation installation, bool purge, CancellationToken cancellation)
	{
		foreach(var id in await this.GetContainerIdsAsync(installation.Name, null, cancellation))
			await this.RunCommandAsync(ENGINE, ["rm", "-f", "-v", id], null, cancellation);

		var networks = await this.RunCommandAsync(ENGINE, ["network", "ls", "--filter", $"label={OWNER_LABEL}={installation.Name}", "--format", "{{.ID}}"], null, cancellation);
		foreach(var id in SplitLines(networks))
			await this.RunCommandAsync(ENGINE, ["network", "rm", id], null, cancellation);

		if(!purge)
			return;

		foreach(var images in this.ReadReleasePlans(installation).SelectMany(plan => plan.Services).Select(service => service.Image).GroupBy(image => image.Reference, StringComparer.Ordinal))
		{
			var imageInspection = await runner.RunAsync(ENGINE, ["image", "inspect", images.Key], null, cancellation);

			if(imageInspection.ExitCode == 0)
			{
				using var json = JsonDocument.Parse(imageInspection.Output);
				if(!images.Any(image => image.Id == json.RootElement[0].GetProperty("Id").GetString()))
					throw new ContainerizationException(9, Properties.Resources.DockerHost_14_Message);

				await this.RunCommandAsync(ENGINE, ["image", "rm", images.Key], null, cancellation);
			}
		}

		foreach(var directory in installation.Directories.Where(item => item.Path != installation.DataRoot).OrderByDescending(item => item.Path.Length))
		{
			await this.DeleteOwnedDirectoryAsync(installation, directory, cancellation);
		}
	}

	public async Task FinalizePurgeAsync(Installation installation, CancellationToken cancellation)
	{
		var directory = installation.Directories.SingleOrDefault(item => item.Path == installation.DataRoot);
		if(directory == null)
		{
			Files.EnsureNoLinks(installation.DataRoot);
			if(!Path.Exists(installation.DataRoot))
				return;

			throw new ContainerizationException(9, Properties.Resources.DockerHost_22_Message);
		}

		await this.DeleteOwnedDirectoryAsync(installation, directory, cancellation);
	}
	#endregion

	#region 私有方法
	private void PrepareOwnedDirectory(Installation installation, string path)
	{
		Files.EnsureNoLinks(path);
		var record = installation.Directories.FirstOrDefault(item => item.Path == path);

		if(record == null)
		{
			foreach(var other in store.List().Where(item => item.Name != installation.Name))
			{
				if(other.Directories.Any(item => PathsOverlap(path, item.Path)))
					throw new ContainerizationException(3, Properties.Resources.DockerHost_15_Message);
			}

			if(Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any())
				throw new ContainerizationException(3, Properties.Resources.DockerHost_16_Message);

			record = new() { Path = path, Token = Guid.NewGuid().ToString("N"), Created = !Directory.Exists(path) };
			installation.Directories.Add(record);

			store.Save(installation);
		}

		Directory.CreateDirectory(path);
		var marker = Path.Combine(path, ".containerizer-owner");

		Files.EnsureNoLinks(marker);
		if(!File.Exists(marker) && Directory.EnumerateFileSystemEntries(path).Any())
			throw new ContainerizationException(3, Properties.Resources.DockerHost_16_Message);
		if(File.Exists(marker) && File.ReadAllText(marker).Trim() != $"{installation.Name}/{record.Token}")
			throw new ContainerizationException(3, Properties.Resources.DockerHost_17_Message);

		Files.Write(marker, $"{installation.Name}/{record.Token}");
	}

	private void ValidateDataPath(string path, string name)
	{
		ContainerBundle.ValidateLinuxPath(path);
		ContainerBundle.ValidateIdentity(name);
		path = $"/{string.Join('/', path.Split('/', StringSplitOptions.RemoveEmptyEntries))}";

		var root = Installation.Paths.GetDataPath(name);
		if(path == root || path.StartsWith($"{root}/", StringComparison.Ordinal))
			return;

		if(_forbiddenDataPaths.Contains(path, StringComparer.Ordinal) ||
			_forbiddenDataPrefixes.Any(prefix => path.StartsWith(prefix, StringComparison.Ordinal)) ||
			this.OverlapsManagedPaths(path))
			throw new ContainerizationException(3, Properties.Resources.DockerHost_28_Message);
	}

	private async Task DeleteOwnedDirectoryAsync(Installation installation, Installation.OwnedDirectory directory, CancellationToken cancellation)
	{
		var data = this.IsDataPath(installation, directory.Path);
		if(data)
			this.ValidateDataPath(directory.Path, installation.Name);

		if(data && OperatingSystem.IsLinux())
		{
			var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory.Path));
			await this.ValidateMountsAsync(path, cancellation);
			DataDirectory.Delete(path, installation.Name, directory);
			return;
		}

		Files.EnsureNoLinks(directory.Path);
		if(!Directory.Exists(directory.Path))
			return;

		if(!directory.Created)
			throw new ContainerizationException(9, Properties.Resources.DockerHost_22_Message);

		var marker = Path.Combine(directory.Path, ".containerizer-owner");
		Files.EnsureNoLinks(marker);
		var hasInvalidOwnership = File.Exists(marker) ?
			File.ReadAllText(marker).Trim() != $"{installation.Name}/{directory.Token}" :
			Directory.EnumerateFileSystemEntries(directory.Path).Any();

		if(hasInvalidOwnership)
			throw new ContainerizationException(9, Properties.Resources.DockerHost_23_Message);

		await this.ValidateMountsAsync(directory.Path, cancellation);
		Files.ValidateTree(directory.Path);

		foreach(var entry in Directory.EnumerateFileSystemEntries(directory.Path).Where(path => path != marker))
		{
			if(Directory.Exists(entry))
				Directory.Delete(entry, true);
			else
				File.Delete(entry);
		}

		File.Delete(marker);
		Directory.Delete(directory.Path);
	}

	private async Task ValidateMountsAsync(string path, CancellationToken cancellation)
	{
		var output = await this.RunCommandAsync("findmnt", ["--json", "--list", "--output", "TARGET"], null, cancellation);

		using var json = JsonDocument.Parse(output);
		var mounts = json.RootElement.GetProperty("filesystems");

		foreach(var mount in mounts.EnumerateArray())
		{
			var target = mount.GetProperty("target").GetString();

			if(target == path || target.StartsWith($"{path.TrimEnd('/')}/", StringComparison.Ordinal))
				throw new ContainerizationException(9, Properties.Resources.DockerHost_26_Message);
		}
	}

	private bool OverlapsManagedPaths(string path)
	{
		string[] roots =
		[
			Installation.Paths.StateDirectory, Installation.Paths.LogDirectory, Installation.Paths.CacheDirectory,
			store.StateRoot, store.LogRoot, store.CacheRoot, store.RuntimeRoot,
		];

		return roots.Any(root => PathsOverlap(path, root));
	}

	private static bool PathsOverlap(string left, string right) => left == right || left.StartsWith($"{right.TrimEnd('/')}/", StringComparison.Ordinal) || right.StartsWith($"{left.TrimEnd('/')}/", StringComparison.Ordinal);

	private bool IsDataPath(Installation installation, string path) => path != store.GetLogPath(installation.Name) && path != store.GetCachePath(installation.Name);

	[GeneratedRegex(@"^\d+:\d+$")]
	private static partial Regex GetOwnerRegex();
	#endregion
}
