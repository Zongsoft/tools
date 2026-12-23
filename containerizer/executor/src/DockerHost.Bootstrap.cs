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
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Execution;

partial class DockerHost
{
	#region 公共方法
	public async Task PrepareBootstrapAsync(ContainerBundle bundle, Installation installation, CancellationToken cancellation)
	{
		var engineProbe = await runner.RunAsync("sh", ["-c", "command -v docker"], null, cancellation, 30);
		if(engineProbe.ExitCode == 0)
		{
			await this.RunCommandAsync(ENGINE, ["version", "--format", "{{.Server.Version}}"], null, cancellation);
			await this.RunCommandAsync(ENGINE, ["compose", "version"], null, cancellation);
			await this.RunCommandAsync(ENGINE, ["compose", "up", "--help"], null, cancellation);

			return;
		}

		var plan = bundle.Plan.Bootstrap;
		if(plan.Mode == "existing")
			throw new ContainerizationException(5, Properties.Resources.DockerHost_ExistingEngine_Message);
		if(plan.Packages.Count == 0)
			throw new ContainerizationException(5, Properties.Resources.DockerHost_9_Message);

		var cacheRoot = store.GetCachePath(bundle.Plan.Name);

		using(var ownershipLock = store.AcquireHostLock())
			this.PrepareOwnedDirectory(installation, cacheRoot);

		Files.CreatePrivateDirectory(cacheRoot);
		var cache = Path.Combine(cacheRoot, bundle.Id, "bootstrap");
		Files.CreatePrivateDirectory(cache);

		var paths = new List<string>();
		using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };

		foreach(var package in plan.Packages)
			paths.Add(await PreparePackageAsync(package));

		var usesDebianPackages = bundle.Plan.Target.Manager == "apt";
		var arguments = usesDebianPackages ? new List<string>
		{
			"-y",
			"--no-download",
			"--no-remove",
			"--no-install-recommends",
			"-o",
			"Dir::Etc::sourcelist=/dev/null",
			"-o",
			"Dir::Etc::sourceparts=-",
			"-o",
			$"Dir::Cache::archives={PreparePackageCache(paths, Path.Combine(cache, "apt"))}",
			"install"
		} : PrepareRpmArguments();

		if(usesDebianPackages)
			arguments.AddRange(paths);
		var result = await runner.RunAsync(usesDebianPackages ? "apt-get" : "dnf", arguments, null, cancellation, 1800);

		if(result.ExitCode != 0)
			throw new ContainerizationException(5, string.Format(Properties.Resources.DockerHost_13_Message, result.ExitCode));

		await this.RunCommandAsync("systemctl", ["enable", "--now", ENGINE], null, cancellation);
		await this.RunCommandAsync(ENGINE, ["compose", "version"], null, cancellation);

		async Task<string> PreparePackageAsync(BootstrapPlan.Package package)
		{
			var path = plan.Mode == "offline" ? Files.ResolveRelativePath(bundle.Directory, package.Path) : Path.Combine(cache, Path.GetFileName(package.Path));

			if(!File.Exists(path))
			{
				if(plan.Mode != "online" || !Uri.TryCreate(package.Url, UriKind.Absolute, out var uri) || uri.Scheme != "https")
					throw new ContainerizationException(5, Properties.Resources.DockerHost_10_Message);

				using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellation);
				response.EnsureSuccessStatusCode();
				var temporary = $"{path}.partial";

				try
				{
					await using(var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
						await response.Content.CopyToAsync(output, cancellation);

					if(new FileInfo(temporary).Length != package.Length || Files.Hash(temporary) != package.Hash)
						throw new ContainerizationException(4, Properties.Resources.DockerHost_11_Message);

					File.Move(temporary, path);
				}
				finally
				{
					if(File.Exists(temporary))
						File.Delete(temporary);
				}
			}

			if(new FileInfo(path).Length != package.Length || Files.Hash(path) != package.Hash)
				throw new ContainerizationException(4, Properties.Resources.DockerHost_12_Message);

			return path;
		}

		List<string> PrepareRpmArguments()
		{
			var metadata = plan.ValidateRepository(bundle.Directory);
			var repository = PreparePackageCache(paths, Path.Combine(cache, "rpm"));
			var target = Path.Combine(repository, "repodata");

			foreach(var file in Files.EnumerateFiles(metadata))
			{
				var destination = Files.ResolveRelativePath(target, Path.GetRelativePath(metadata, file).Replace('\\', '/'));
				Directory.CreateDirectory(Path.GetDirectoryName(destination));
				File.Copy(file, destination, true);
			}

			List<string> arguments =
			[
				"-y",
				"--disablerepo=*",
				$"--repofrompath=containerizer,{new Uri(repository + Path.DirectorySeparatorChar).AbsoluteUri}",
				"--enablerepo=containerizer",
				"--setopt=containerizer.gpgcheck=0",
				"--setopt=containerizer.repo_gpgcheck=0",
				"--setopt=install_weak_deps=False",
				"install"
			];

			// Resolve capabilities so installed providers such as coreutils-single remain eligible.
			arguments.AddRange(plan.Requirements.Select(name => $"{name} >= 0"));
			return arguments;
		}
	}
	#endregion

	#region 私有方法
	private static string PreparePackageCache(IReadOnlyList<string> packages, string directory)
	{
		var names = new HashSet<string>(StringComparer.Ordinal);
		foreach(var package in packages)
		{
			if(!names.Add(Path.GetFileName(package)))
				throw new ContainerizationException(4, Properties.Resources.DockerHost_12_Message);
		}

		Files.CreatePrivateDirectory(directory);
		foreach(var package in packages)
		{
			var target = Files.ResolveRelativePath(directory, Path.GetFileName(package));
			Files.EnsureNoLinks(target);
			File.Copy(package, target, true);
		}

		return directory;
	}
	#endregion
}
