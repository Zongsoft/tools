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
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

using Zongsoft.Components;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

internal sealed class BootstrapPackageBuilder(ContainerEngine engine, string cacheRoot = null, Action<CommandOutletContent> error = null)
{
	#region 常量定义
	private const string REQUIREMENTS = "docker-ce docker-ce-cli containerd.io docker-compose-plugin ca-certificates tar gzip coreutils util-linux";
	#endregion

	#region 公共方法
	public async Task<BootstrapPlan> BuildAsync(ContainerManifest manifest, string workspace, string delivery, CancellationToken cancellation)
	{
		var mode = manifest["bootstrap"];
		if(manifest["distribution"] == null && mode == "existing")
			return new() { Mode = mode };

		var distribution = manifest.GetDistribution(manifest["distribution"]);
		var profile = $"{distribution.Id}_{manifest["architecture"]}";

		if(mode == "existing")
			return new() { Profile = profile, Mode = mode };

		var imported = Path.Combine(manifest["source"], ".containerizer", "bootstrap", profile);

		if(File.Exists(Path.Combine(imported, "bootstrap.lock.json")))
			return Import(imported, delivery, profile, mode, distribution);
		if(!distribution.IsAutomatic)
			throw new ContainerizationException(3, string.Format(Properties.Resources.BootstrapBuilder_Import_Message, imported, distribution.Id));

		var usesDebianPackages = distribution.Format == "deb";
		var script = TemplateCatalog.Find($"bootstrap-{distribution.Format}.sh");
		var command = $"sh /collect.sh {distribution.Repository} {REQUIREMENTS}";
		var release = string.Join('\n', distribution.Target.Release.Select(pair => $"{pair.Key}={pair.Value}"));
		var key = Files.HashText($"{Files.Hash(script)}\n{distribution.Image}\n{command}\n{release}");
		var cache = Path.Combine(BuildStorage.GetBootstrapCache(manifest["source"], profile, cacheRoot), key);

		Files.CreatePrivateDirectory(Path.GetDirectoryName(cache));
		using var cacheLock = new FileStream($"{cache}.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

		if(File.Exists(Path.Combine(cache, "bootstrap.lock.json")))
			return Import(cache, delivery, profile, mode, distribution);

		var baseline = await engine.ResolveAsync(distribution.Image, null, null, manifest["architecture"], cancellation);
		var directory = Path.Combine(workspace, "bootstrap");
		Files.CreatePrivateDirectory(directory);

		await using var resources = new BuildResources(engine, error);
		var releaseInfo = await engine.RunAsync(["run", "--name", resources.RegisterContainer(), "--rm", "--network", "none", "--platform", baseline.Platform, "--entrypoint", "cat", engine.GetBuildReference(baseline), "/etc/os-release"], directory, cancellation);
		if(!distribution.Target.Matches(ContainerBundlePlan.TargetSystem.ReadRelease(releaseInfo.Split('\n'))))
			throw new ContainerizationException(3, string.Format(Properties.Resources.Distribution_Invalid_Message, distribution.Id, "release"));

		File.Copy(script, Path.Combine(directory, "collect.sh"));
		Files.Write(Path.Combine(directory, "Dockerfile"), $"FROM {engine.GetBuildReference(baseline)}\nCOPY collect.sh /collect.sh\nRUN {command}\n", true);

		var name = resources.RegisterImage();
		await engine.BuildAsync(directory, baseline.Platform, name, cancellation);

		var container = resources.RegisterContainer();
		await engine.RunAsync(["create", "--name", container, name], directory, cancellation);
		var packages = Path.Combine(delivery, "packages");
		Directory.CreateDirectory(packages);

		await engine.RunAsync(["cp", $"{container}:/delivery/.", packages], directory, cancellation);

		var plan = new BootstrapPlan
		{
			Mode = mode,
			Profile = profile,
			BaseImageReference = $"{baseline.Repository}@{baseline.Digest}",
			Metadata = "packages/metadata.tsv",
			Repository = usesDebianPackages ? null : "packages/repodata",
			Requirements = usesDebianPackages ? [] : [.. File.ReadAllLines(Path.Combine(packages, "requirements.txt"))]
		};

		ReadPackages(plan, packages, distribution);

		if(!usesDebianPackages)
			plan.ValidateRepository(delivery);

		var staging = $"{cache}.{Guid.NewGuid().ToString("N")}";

		try
		{
			Files.CreatePrivateDirectory(staging);
			Files.CopyTree(packages, Path.Combine(staging, "packages"));
			Files.Save(Path.Combine(staging, "bootstrap.lock.json"), plan, ProtocolJson.Default.BootstrapPlan);
			Directory.Move(staging, cache);
		}
		finally
		{
			if(Directory.Exists(staging))
				Directory.Delete(staging, true);
		}

		if(plan.Mode == "online")
		{
			foreach(var package in plan.Packages)
				File.Delete(Files.ResolveRelativePath(delivery, package.Path));
		}

		return plan;
	}
	#endregion

	#region 私有方法
	private static void ReadPackages(BootstrapPlan plan, string packages, Distribution distribution)
	{
		foreach(var line in File.ReadLines(Path.Combine(packages, "metadata.tsv")))
		{
			var fields = line.Split('\t');

			if(fields.Length != 6)
				throw new ContainerizationException(4, Properties.Resources.BootstrapBuilder_3_Message);

			var file = Files.ResolveRelativePath(packages, fields[0]);

			plan.Packages.Add(new()
			{
				Path = $"packages/{fields[0]}",
				Name = fields[1],
				Version = fields[2],
				Architecture = fields[3],
				Url = fields[4],
				Dependencies = fields[5],
				Hash = Files.Hash(file),
				Length = new FileInfo(file).Length
			});
		}

		var (engine, compose) = GetEnginePackages(plan, distribution);
		plan.EngineVersion = engine.Version;
		plan.ComposeVersion = compose.Version;
	}

	private static (BootstrapPlan.Package Engine, BootstrapPlan.Package Compose) GetEnginePackages(BootstrapPlan plan, Distribution distribution)
	{
		var engines = plan.Packages.Where(package => distribution.Engines.Contains(package.Name)).Take(2).ToArray();
		var plugins = plan.Packages.Where(package => package.Name == distribution.Compose).Take(2).ToArray();

		if(engines.Length != 1 || plugins.Length != 1 || string.IsNullOrWhiteSpace(engines[0].Version) || string.IsNullOrWhiteSpace(plugins[0].Version))
			throw new ContainerizationException(4, Properties.Resources.BootstrapBuilder_4_Message);

		return (engines[0], plugins[0]);
	}

	private static BootstrapPlan Import(string directory, string delivery, string profile, string mode, Distribution distribution)
	{
		Files.ValidateTree(directory);
		var plan = Files.Load(Path.Combine(directory, "bootstrap.lock.json"), ProtocolJson.Default.BootstrapPlan);

		if(plan.Profile != profile || plan.Packages == null || plan.Packages.Count == 0 || plan.Packages.Contains(null) || string.IsNullOrEmpty(plan.EngineVersion) || string.IsNullOrEmpty(plan.ComposeVersion))
			throw new ContainerizationException(4, Properties.Resources.BootstrapBuilder_5_Message);

		var (engine, compose) = GetEnginePackages(plan, distribution);
		if(engine.Version != plan.EngineVersion || compose.Version != plan.ComposeVersion)
			throw new ContainerizationException(4, Properties.Resources.BootstrapBuilder_4_Message);

		if(distribution.Format == "rpm")
		{
			var repository = plan.ValidateRepository(directory);
			if(!plan.Requirements.Contains(distribution.Compose) || !plan.Requirements.Contains(engine.Name))
				throw new ContainerizationException(4, Properties.Resources.BootstrapBuilder_4_Message);

			Files.CopyTree(repository, Files.ResolveRelativePath(delivery, plan.Repository));
		}

		var paths = new HashSet<string>(StringComparer.Ordinal);
		var arm64 = profile.EndsWith("_arm64", StringComparison.Ordinal);

		foreach(var package in plan.Packages)
		{
			if(string.IsNullOrEmpty(package.Path) || !paths.Add(package.Path) || !package.Path.EndsWith($".{distribution.Format}", StringComparison.Ordinal) ||
			   !package.Path.StartsWith("packages/", StringComparison.Ordinal) ||
			   string.IsNullOrWhiteSpace(package.Name) ||
			   string.IsNullOrWhiteSpace(package.Version) ||
			   !Uri.TryCreate(package.Url, UriKind.Absolute, out var uri) || uri.Scheme != "https")
				throw new ContainerizationException(4, Properties.Resources.BootstrapBuilder_6_Message);

			var path = Files.ResolveRelativePath(directory, package.Path);
			if(!File.Exists(path) || new FileInfo(path).Length != package.Length || Files.Hash(path) != package.Hash)
				throw new ContainerizationException(4, Properties.Resources.BootstrapBuilder_7_Message);

			if(package.Architecture is not ("all" or "noarch") &&
			   package.Architecture != (arm64 ? "arm64" : "amd64") &&
			   package.Architecture != (arm64 ? "aarch64" : "x86_64"))
				throw new ContainerizationException(4, Properties.Resources.BootstrapBuilder_8_Message);

			if(mode == "offline")
			{
				var target = Files.ResolveRelativePath(delivery, package.Path);
				Directory.CreateDirectory(Path.GetDirectoryName(target));
				File.Copy(path, target);
			}
		}

		var metadata = Files.ResolveRelativePath(directory, plan.Metadata);
		var destination = Files.ResolveRelativePath(delivery, plan.Metadata);

		Directory.CreateDirectory(Path.GetDirectoryName(destination));
		File.Copy(metadata, destination);
		plan.Mode = mode;

		return plan;
	}
	#endregion
}
