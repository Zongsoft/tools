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

internal sealed partial class DockerHost(InstallationStore store, IProcessRunner runner, RegistryMirrors mirrors = null) : IInstallationHost
{
	#region 常量定义
	private const string ENGINE = BootstrapPlan.ENGINE;
	private const string OWNER_LABEL = "org.zongsoft.containerizer.name";
	private const string SERVICE_LABEL = "org.zongsoft.containerizer.service";
	#endregion

	#region 公共方法
	public async Task VerifyTargetAsync(ContainerBundle bundle, Installation installation, CancellationToken cancellation)
	{
		if(!OperatingSystem.IsLinux())
			throw new ContainerizationException(3, Properties.Resources.DockerHost_1_Message);

		var uid = await this.RunCommandAsync("id", ["-u"], null, cancellation);
		if(uid.Trim() != "0")
			throw new ContainerizationException(3, Properties.Resources.DockerHost_2_Message);

		var target = RuntimeInformation.ProcessArchitecture switch { Architecture.X64 => "x64", Architecture.Arm64 => "arm64", _ => "unsupported" };
		if(bundle.Plan.Architecture != target)
			throw new ContainerizationException(3, Properties.Resources.DockerHost_3_Message);

		if(bundle.Plan.Distribution != null)
		{
			var path = File.Exists("/etc/os-release") ? "/etc/os-release" : "/usr/lib/os-release";
			if(!File.Exists(path))
				throw new ContainerizationException(3, Properties.Resources.DockerHost_4_Message);

			if(!bundle.Plan.MatchesDistribution(ContainerBundlePlan.TargetSystem.ReadRelease(File.ReadLines(path))))
				throw new ContainerizationException(3, Properties.Resources.DockerHost_4_Message);
		}

		var required = bundle.Plan.Files.Sum(file => file.Length) * 3;
		if(new DriveInfo(Path.GetPathRoot(store.StateRoot)).AvailableFreeSpace < required)
			throw new ContainerizationException(3, Properties.Resources.DockerHost_5_Message);

		Files.EnsureNoLinks(store.StateRoot);
		await this.CheckPortAvailabilityAsync(bundle, installation, cancellation);

		foreach(var mount in bundle.Plan.Services.SelectMany(service => service.Mounts).Where(mount => !mount.ReadOnly && !mount.Temporary))
		{
			this.ValidateDataPath(mount.Source, bundle.Plan.Name);
			Files.EnsureNoLinks(mount.Source);
		}
	}

	public async Task<int> RunMigrationAsync(ContainerBundle bundle, ContainerBundlePlan.Migration migration, string stateDirectory, string operation, string logPath, CancellationToken cancellation)
	{
		Files.CreatePrivateDirectory(stateDirectory);
		var result = await runner.RunAsync("sh", [Files.ResolveRelativePath(bundle.Directory, migration.Script), operation, stateDirectory], bundle.Directory, cancellation, 3600);

		// Do not persist arbitrary script output, which can contain credentials or SQL.
		if(logPath != null)
			Files.Write(logPath, $"migration={migration.Version}\noperation={operation}\nexit={result.ExitCode}\n");

		return result.ExitCode;
	}

	#endregion

	#region 私有方法
	private IEnumerable<ContainerBundlePlan> ReadReleasePlans(Installation installation)
	{
		foreach(var release in installation.Releases)
		{
			using var bundle = ContainerBundle.Open(Path.Combine(store.GetApplicationPath(installation.Name), "releases", release, "assets"));
			yield return bundle.Plan;
		}
	}

	private async Task<string> RunCommandAsync(string executable, IReadOnlyList<string> arguments, string directory, CancellationToken cancellation)
	{
		var result = await runner.RunAsync(executable, arguments, directory, cancellation);

		if(result.ExitCode != 0)
			throw new ContainerizationException(4, $"{string.Format(Properties.Resources.DockerHost_27_Message, executable, arguments[0], result.ExitCode)}{(string.IsNullOrWhiteSpace(result.Error) ? "" : $"{Environment.NewLine}{result.Error.Trim()}")}");

		return result.Output;
	}

	private static string[] SplitLines(string output) => output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
	#endregion
}
