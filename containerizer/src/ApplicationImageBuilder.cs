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

using Zongsoft.Components;
using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

internal sealed partial class ApplicationImageBuilder(ContainerEngine engine, BuildResources buildResources, RuntimeEnvironmentCache environments, Action<CommandOutletContent> output, Action<CommandOutletContent> error)
{
	#region 公共方法
	public async Task BuildAsync(ServiceBuildContext source, ContainerManifest manifest, string workspace, string delivery, string imageReference, CancellationToken cancellation)
	{
		var component = source.Component;
		var package = source.Package;

		var runtime = source.Runtime;
		var upstream = component.ResolveUpstream(manifest);
		var directory = Path.Combine(workspace, source.Plan.Id);
		var baseline = await environments.PrepareAsync(upstream, manifest["architecture"], runtime, directory, cancellation, source.Libraries);

		using var timing = Utility.MeasureOutput(output, Properties.Resources.Run_Elapsed, string.Format(Properties.Resources.NodeBuilder_PrepareImage, source.Plan.Id));
		var dockerfile = PrepareImage(source, directory);
		string home = null;

		// 安装脚本可能创建账号。仅在需要查名时保留本次安装结果，避免重复执行安装。
		if(source.Plan.User != null && !ApplicationUser.IsNumeric(source.Plan.User))
		{
			Files.Write(Path.Combine(directory, "Dockerfile"), dockerfile.ToString(), true);
			home = await this.ResolveUserAsync(source, directory, baseline.Platform, cancellation);
			dockerfile.Clear().AppendLine("FROM scratch AS installed").AppendLine("ADD installed.tar /");
		}

		PrepareFinalImage(dockerfile, source, directory, home);

		var reference = buildResources.RegisterImage();
		await this.BuildStageAsync(source, directory, baseline.Platform, reference, "final", cancellation);

		await using var resources = new BuildResources(engine, error);
		if(runtime != null)
		{
			var actual = await runtime.ProbeAsync(engine, resources, reference, directory, cancellation);
			component["runtime-id"] = runtime.Verify(actual.Output, actual.Metadata);

			if(runtime.Python != null)
				await runtime.Python.VerifyAsync(engine, resources, reference, directory, source, cancellation);

			if(runtime.Release != null)
				component["runtime-sha256"] = runtime.Release.Hash;
		}

		if(source.Libraries?.RequiresVerification == true)
		{
			// 只导出已创建但未启动的容器。检查的是最终镜像，而非制作机或缓存底图。
			var container = resources.RegisterContainer();
			var archive = Path.Combine(directory, "filesystem.tar");
			await engine.RunAsync(["create", "--name", container, "--entrypoint", "/bin/true", reference], directory, cancellation);
			await engine.RunAsync(["export", "--output", archive, container], directory, cancellation);
			source.Libraries.Verify(archive, cancellation);
			File.Delete(archive);
		}

		using var inspected = JsonDocument.Parse(await engine.InspectAsync(reference, cancellation));
		var image = inspected.RootElement[0];
		if(source.Plan.User != null && (!image.TryGetProperty("Config", out var config) ||
			!config.TryGetProperty("User", out var user) || user.GetString() != source.Plan.User))
			throw new ContainerizationException(4, string.Format(Properties.Resources.ApplicationUser_Build_Message, source.Plan.Id, source.Plan.User));

		var id = image.GetProperty("Id").GetString();

		if(!id.StartsWith("sha256:", StringComparison.Ordinal))
			id = $"sha256:{id}";

		source.Plan.Image = new()
		{
			Id = id,
			Reference = imageReference,
			Platform = baseline.Platform,
			Mode = "offline",
			Archive = $"images/{source.Plan.Id}.tar"
		};

		source.Plan.Package = new()
		{
			Name = package.Name,
			Version = package.Version,
			Architecture = package.Architecture,
			Format = package.Format,
			Hash = package.Hash,
			Runtime = component["runtime-id"],
			BaseImageReference = $"{baseline.Repository}@{baseline.Digest}"
		};

		await engine.ExportAsync(source.Plan.Image.Id, Path.Combine(delivery, source.Plan.Image.Archive), cancellation);
	}
	#endregion

	#region 私有方法
	private async Task BuildStageAsync(ServiceBuildContext source, string directory, string platform, string reference, string target, CancellationToken cancellation)
	{
		try
		{
			await engine.BuildAsync(directory, platform, reference, cancellation, target);
		}
		catch(ContainerizationException exception) when(source.Plan.User != null && exception.Message.Contains("containerizer-user:", StringComparison.Ordinal))
		{
			var message = string.Format(Properties.Resources.ApplicationUser_Build_Message, source.Plan.Id, source.Plan.User);
			throw new ContainerizationException(exception.Code, $"{message}{Environment.NewLine}{exception.Message}", exception);
		}
	}

	private async Task<string> ResolveUserAsync(ServiceBuildContext source, string directory, string platform, CancellationToken cancellation)
	{
		await using var resources = new BuildResources(engine, error);
		var installed = resources.RegisterImage();
		await this.BuildStageAsync(source, directory, platform, installed, "installed", cancellation);
		var container = resources.RegisterContainer();
		await engine.RunAsync(["create", "--name", container, "--entrypoint", "/bin/true", installed], null, cancellation);

		var accounts = Path.Combine(directory, "accounts");
		Files.CreatePrivateDirectory(accounts);
		var home = await ApplicationUser.ResolveAsync(engine, source, container, accounts, cancellation);
		await engine.RunAsync(["export", "--output", Path.Combine(directory, "installed.tar"), container], directory, cancellation);
		return home;
	}
	#endregion
}
