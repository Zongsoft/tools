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
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Globalization;
using System.Collections.Generic;

using Zongsoft.Terminals;
using Zongsoft.Components;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

internal sealed partial class ContainerBundleBuilder(IProcessRunner runner, string cacheRoot = null, string executorPath = null, bool refresh = false, Action<CommandOutletContent> output = null, Action<CommandOutletContent> error = null)
{
	#region 成员字段
	private readonly Action<CommandOutletContent> _output = output ?? Terminal.WriteLine;
	private readonly Action<CommandOutletContent> _error = error ?? Utility.WriteError;
	#endregion

	#region 公共方法
	public string Plan(ContainerManifest manifest)
	{
		var sources = ServicePlanner.Prepare(manifest, _output);

		foreach(var source in sources)
		{
			foreach(var site in source.Plan.Web)
			{
				var ports = source.Plan.Ports.Where(port => site.Bindings.Any(binding => binding.Publication == port.Name));
				_output(Utility.FormatOutput(Properties.Resources.Web_Plan, source.Plan.Id, $"{site.Application}/{site.Name}",
					string.Join(", ", site.Bindings.Select(WebPackage.GetAddress)), string.Join(", ", site.Hosts),
					string.Join(", ", ports.Select(port => $"{port.Container}:{port.Host}"))));
			}
		}

		if(manifest.IsComplete)
		{
			foreach(var component in manifest.Components)
			{
				if(component["settings"] != null)
					component["settings"] = ServiceSettings.Format(component.Settings.Select(pair => new KeyValuePair<string, string>(pair.Key, ContainerManifest.EscapeVariables(pair.Value))));

				foreach(var key in component.Values.Keys.Where(key => key.StartsWith("environment!", StringComparison.OrdinalIgnoreCase)).ToArray())
					component[key] = ContainerManifest.EscapeVariables(component[key]);
			}
		}

		using var publishLock = BuildStorage.AcquireLock(manifest["output"], cacheRoot);
		var filename = Path.GetFileName(manifest.ManifestPath);
		using var publisher = new ArtifactPublisher(manifest["output"], false, filename);
		manifest.Prepare(Path.GetDirectoryName(publisher.StagePath(filename)), true);
		publisher.Commit();

		return manifest.ManifestPath;
	}

	public async Task<string> BuildAsync(ContainerManifest manifest, CancellationToken cancellation)
	{
		using var timing = Utility.MeasureOutput(_output, Properties.Resources.Run_Elapsed, Properties.Resources.Build_Total);
		var workspace = Path.Combine(Path.GetTempPath(), $"containerizer-build-{Guid.NewGuid().ToString("N")}");

		try
		{
			Files.CreatePrivateDirectory(workspace);
			return await this.BuildAsync(manifest, workspace, cancellation);
		}
		finally
		{
			try
			{
				if(Directory.Exists(workspace))
					Directory.Delete(workspace, true);
			}
			catch(Exception exception)
			{
				_error(Utility.FormatOutput(Properties.Resources.NodeBuilder_FailedBuild_Message, CommandOutletColor.DarkRed, workspace, exception.Message));
			}
		}
	}
	#endregion

	#region 私有方法
	private async Task<string> BuildAsync(ContainerManifest manifest, string workspace, CancellationToken cancellation)
	{
		var applications = Path.Combine(workspace, "applications");
		var sources = ServicePlanner.Prepare(manifest, _output, new(applications, cancellation));
		var executor = FindExecutor(manifest["architecture"], executorPath);
		var delivery = Path.Combine(workspace, "node");

		var engine = await ContainerEngine.ConnectAsync(manifest["engine"], runner, cancellation, error: _error);
		engine.Mirrors = RegistryMirrorSettings.Read(manifest["output"]);

		await using var buildResources = new BuildResources(engine, _error);
		var environments = new RuntimeEnvironmentCache(engine, cacheRoot, refresh, _output, _error);

		var distribution = manifest["distribution"] == null ? null : manifest.GetDistribution(manifest["distribution"]);
		var node = new ContainerBundlePlan
		{
			Name = manifest["name"],
			Tag = manifest["tag"],
			Version = manifest["version"],
			Distribution = distribution?.Id,
			Target = distribution?.Target,
			Architecture = manifest["architecture"],
			Project = ContainerBundle.GetProjectName(manifest["name"]),
			DataRoot = Installation.Paths.GetDataPath(manifest["name"]),
			ToolVersion = typeof(ContainerBundleBuilder).Assembly.GetName().Version?.ToString(),
			Services = sources.Select(source => source.Plan).ToList(),
		};

		Files.CreatePrivateDirectory(delivery);
		WebIngress.Render(sources, workspace);

		await ResolveImagesAsync();
		await PrepareImagesAsync();

		ServicePlanner.Validate(sources, manifest.Migrations);

		PrepareConfiguration();

		_output(Utility.FormatOutput(Properties.Resources.NodeBuilder_ResolveBootstrap));

		using(Utility.MeasureOutput(_output, Properties.Resources.Run_Elapsed, Properties.Resources.NodeBuilder_ResolveBootstrap))
			node.Bootstrap = await new BootstrapPackageBuilder(engine, cacheRoot, _error).BuildAsync(manifest, workspace, delivery, cancellation);

		CollectMigrations();
		File.Copy(executor, Path.Combine(delivery, "containerizer"));

		Files.Write(Path.Combine(delivery, "install.sh"), CreateLauncher("install"), true);
		Files.Write(Path.Combine(delivery, "uninstall.sh"), CreateLauncher("uninstall"), true);
		Files.Write(Path.Combine(delivery, "README.md"), CreateInstructions(node, manifest.ReleaseName));
		Files.Write(Path.Combine(delivery, "README.zh-Hans.md"), CreateInstructionsZhHans(node, manifest.ReleaseName));
		ComposeWriter.Write(node, sources, delivery);
		var prepared = manifest.Prepare(workspace);
		node.SourceHash = Files.Hash(prepared);
		File.Copy(prepared, Path.Combine(delivery, Path.GetFileName(prepared)));

		SavePlan();

		var archivePath = Path.Combine(workspace, $"{manifest.ReleaseName}.tar.gz");

		using(Utility.MeasureOutput(_output, Properties.Resources.Run_Elapsed, Properties.Resources.Build_Compression))
			Files.Archive(delivery, archivePath);

		cancellation.ThrowIfCancellationRequested();
		using var publishLock = BuildStorage.AcquireLock(manifest["output"], cacheRoot);
		var defaults = ServiceDefaults.Prepare(manifest, workspace);

		using(Utility.MeasureOutput(_output, Properties.Resources.Run_Elapsed, Properties.Resources.Build_Publish))
			BuildStorage.Publish(manifest, prepared, archivePath, defaults);
		return Path.Combine(manifest["output"], Path.GetFileName(archivePath));

		async Task ResolveImagesAsync()
		{
			foreach(var source in sources)
			{
				var component = source.Component;

				if(component.IsPackage)
					continue;

				_output(Utility.FormatOutput(Properties.Resources.NodeBuilder_ResolveImage, component.Name));
				using var resolveTiming = Utility.MeasureOutput(_output, Properties.Resources.Run_Elapsed, string.Format(Properties.Resources.NodeBuilder_ResolveImage, component.Name));
				var reference = CreateImageReference(node, source.Plan.Id);

				if(component.IsImage)
				{
					var image = await engine.ResolveApplicationAsync(source.Plan.Image, node.Architecture, cancellation);
					image.Reference = reference;
					source.Plan.Image = image;
					component["image"] = image.Digest == null ? image.Id : $"{image.Repository}@{image.Digest}";
					continue;
				}

				var pinned = component["digest"] != null;
				source.Plan.Image = await engine.ResolveAsync(source.Plan.Image.Repository, component["digest"], source.Plan.Image.SourceTag, node.Architecture, cancellation);
				source.Plan.Image.Reference = reference;
				source.Plan.Image.Mode = component["imaging"] ?? manifest["imaging"];

				if(source.Plan.Image.Mode is not ("offline" or "online"))
					throw new ContainerizationException(2, Properties.Resources.NodeBuilder_2_Message);

				component["digest"] = source.Plan.Image.Digest;
				component["tag"] = source.Plan.Image.SourceTag;
				component["repository"] = source.Plan.Image.Repository;

				if(!pinned)
				{
					if(source.Plan.Image.Timestamp != null)
						component["timestamp"] = source.Plan.Image.Timestamp;
					else
						component.Values.Remove("timestamp");

					if(source.Plan.Image.Size.HasValue)
						component["size"] = source.Plan.Image.Size.Value.ToString(CultureInfo.InvariantCulture);
					else
						component.Values.Remove("size");
				}
			}
		}

		async Task PrepareImagesAsync()
		{
			var builder = new ApplicationImageBuilder(engine, buildResources, environments, _output, _error);
			var preparer = new ServiceImagePreparer(engine, _error);

			foreach(var source in sources)
			{
				_output(Utility.FormatOutput(Properties.Resources.NodeBuilder_PrepareImage, source.Plan.Id));

				if(source.Component.IsPackage)
					await builder.BuildAsync(source, manifest, applications, delivery, CreateImageReference(node, source.Plan.Id), cancellation);

				await preparer.PrepareAsync(source, workspace, cancellation);

				if(!source.Component.IsPackage && source.Plan.Image.Mode == "offline")
				{
					using var exportTiming = Utility.MeasureOutput(_output, Properties.Resources.Run_Elapsed, string.Format(Properties.Resources.NodeBuilder_PrepareImage, source.Plan.Id));
					source.Plan.Image.Archive = $"images/{source.Plan.Id}.tar";
					await engine.ExportAsync(source.Plan.Image.Id, Path.Combine(delivery, source.Plan.Image.Archive), cancellation);
				}
			}
		}

		void PrepareConfiguration()
		{
			foreach(var source in sources)
			{
				// 未发布的容器端口仅用于解析服务引用，交付清单只记录实际的宿主映射。
				source.Plan.Ports.RemoveAll(port => port.Host == 0);
				CollectConfiguration(source, delivery);

				// 共享目录的写入方与只读挂载方使用同一个 SELinux 共享标签。
				if(distribution?.Relabel != false)
				{
					foreach(var mount in source.Plan.Mounts.Where(mount => (mount.Owned || mount.Shared) && !mount.Temporary))
						mount.Selinux = mount.Shared ? "z" : "Z";
				}

				UpdateConfigurationHash(source, delivery);
			}
		}

		void CollectMigrations()
		{
			foreach(var migration in manifest.Migrations)
			{
				var path = migration.Archive;
				var input = MigrationInput.Parse(path);
				var archive = $"migration/{Path.GetFileName(path)}";
				var script = $"migration/{Path.GetFileName(input.Script)}";

				Directory.CreateDirectory(Path.Combine(delivery, "migration"));
				File.Copy(path, Path.Combine(delivery, archive));
				File.Copy(input.Script, Path.Combine(delivery, script));
				node.Migrations.Add(new()
				{
					Version = input.VersionText,
					Archive = archive,
					Script = script,
					Identity = Files.HashText($"{Files.Hash(path)}{Files.Hash(input.Script)}"),
					Dependencies = migration.Dependencies,
					Provides = migration.Provides,
				});
			}
		}

		void SavePlan()
		{
			foreach(var service in node.Services)
			{
				// Runtime arguments belong to the protected Compose asset; the lock records hashes only.
				service.Command = null;
				service.Entrypoint = null;
				service.Health.Test = null;
			}

			using(Utility.MeasureOutput(_output, Properties.Resources.Run_Elapsed, Properties.Resources.Build_Checksums))
				node.Files = Directory.EnumerateFiles(delivery, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(path => new ContainerBundlePlan.FileEntry { Path = Path.GetRelativePath(delivery, path).Replace('\\', '/'), Hash = Files.Hash(path), Length = new FileInfo(path).Length }).ToList();

			Files.Save(Path.Combine(delivery, ContainerBundlePlan.FileName), node, ProtocolJson.Default.ContainerBundlePlan);
			Files.Write(Path.Combine(delivery, "checksums.sha256"), $"{string.Join('\n', node.Files.Append(new() { Path = ContainerBundlePlan.FileName, Hash = Files.Hash(Path.Combine(delivery, ContainerBundlePlan.FileName)) }).Select(file => $"{file.Hash}  {file.Path}"))}\n", true);
		}
	}
	#endregion

}
