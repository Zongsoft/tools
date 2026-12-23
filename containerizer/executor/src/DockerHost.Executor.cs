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
using System.Collections.Generic;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Execution;

partial class DockerHost
{
	#region 公共方法
	public async Task InstallExecutorAsync(ContainerBundle bundle, CancellationToken cancellation)
	{
		using var hostLock = store.AcquireHostLock();
		var target = store.ExecutorPath;
		var marker = Path.Combine(store.StateRoot, "executor.identity");
		var installed = GetExecutorHash(target, marker);
		var expected = bundle.Plan.Files.Single(file => file.Path == "containerizer").Hash;
		var current = installed == null ? null : await this.ReadExecutorAsync(target, cancellation);

		if(installed == expected)
		{
			if(!current.Supports(bundle.Plan.Schema))
				throw new ContainerizationException(3, Properties.Resources.DockerHost_8_Message);

			return;
		}

		// 在目标目录内暂存并核实实际要执行的文件，避免探测后再次从交付介质复制。
		var source = Files.ResolveRelativePath(bundle.Directory, "containerizer");
		var staging = $"{target}.{Guid.NewGuid():N}";
		Directory.CreateDirectory(Path.GetDirectoryName(target));

		try
		{
			File.Copy(source, staging);
			if(!OperatingSystem.IsWindows())
				File.SetUnixFileMode(staging, (UnixFileMode)493);

			VerifyExecutor(staging, expected);
			var candidate = await this.ReadExecutorAsync(staging, cancellation);
			if(!candidate.Supports(bundle.Plan.Schema))
				throw new ContainerizationException(3, Properties.Resources.DockerHost_8_Message);

			// 旧执行器没有版本。仅允许有明确版本的候选程序接替它。
			if(current != null && (candidate.Version == null || candidate.Version.CompareTo(current.Version) <= 0))
			{
				if(!current.Supports(bundle.Plan.Schema))
					throw new ContainerizationException(3, Properties.Resources.DockerHost_8_Message);

				return;
			}

			foreach(var installation in store.List())
			{
				if(!candidate.Supports(installation.Schema))
					throw new ContainerizationException(3, Properties.Resources.DockerHost_7_Message);
			}

			cancellation.ThrowIfCancellationRequested();
			VerifyExecutor(staging, expected);
			if(GetExecutorHash(target, marker) != installed)
				throw new ContainerizationException(3, Properties.Resources.DockerHost_6_Message);

			PublishExecutor(staging, target, marker, expected, installed != null);
		}
		finally
		{
			File.Delete(staging);
		}
	}
	#endregion

	#region 私有方法
	private static string GetExecutorHash(string target, string marker)
	{
		Files.EnsureNoLinks(target);
		Files.EnsureNoLinks(marker);

		if(Directory.Exists(target) || Directory.Exists(marker))
			throw new ContainerizationException(3, Properties.Resources.DockerHost_6_Message);
		if(!File.Exists(target))
			return null;

		var hash = Files.Hash(target);
		if(!File.Exists(marker) || File.ReadAllText(marker).Trim() != hash)
			throw new ContainerizationException(3, Properties.Resources.DockerHost_6_Message);

		return hash;
	}

	private static void VerifyExecutor(string path, string expected)
	{
		Files.EnsureNoLinks(path);
		if(Files.Hash(path) != expected)
			throw new ContainerizationException(4, string.Format(Properties.Resources.Bundle_5_Message, "containerizer"));
	}

	private async Task<ExecutorInfo> ReadExecutorAsync(string path, CancellationToken cancellation)
	{
		var output = await this.RunCommandAsync(path, ["--protocol"], null, cancellation);

		try
		{
			using var json = JsonDocument.Parse(output);
			var root = json.RootElement;
			var minimum = root.GetProperty("minimum").GetInt32();
			var maximum = root.GetProperty("maximum").GetInt32();

			if(root.GetProperty("tool").GetString() != "containerizer" || minimum < 1 || maximum < minimum)
				throw new ContainerizationException(3, Properties.Resources.DockerHost_8_Message);

			Version version = null;
			if(root.TryGetProperty("version", out var value))
			{
				if(!Version.TryParse(value.GetString(), out version) || version.Build < 0)
					throw new ContainerizationException(3, Properties.Resources.DockerHost_8_Message);

				if(version.Revision < 0)
					version = new Version(version.Major, version.Minor, version.Build, 0);
			}

			return new(minimum, maximum, version);
		}
		catch(Exception exception) when(exception is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
		{
			throw new ContainerizationException(3, Properties.Resources.DockerHost_8_Message, exception);
		}
	}

	private static void PublishExecutor(string staging, string target, string marker, string hash, bool replace)
	{
		var backup = $"{staging}.previous";
		var identity = $"{marker}.{Guid.NewGuid():N}";

		try
		{
			Files.Write(identity, hash);

			if(replace)
				File.Replace(staging, target, backup);
			else
				File.Move(staging, target);

			try
			{
				File.Move(identity, marker, true);
			}
			catch
			{
				// 两个目录可能位于不同文件系统。归属标记未能提交时恢复原命令。
				if(replace)
					File.Move(backup, target, true);
				else
					File.Delete(target);

				throw;
			}

			if(replace)
				File.Delete(backup);
		}
		finally
		{
			File.Delete(identity);
		}
	}
	#endregion

	#region 嵌套类型
	private sealed record ExecutorInfo(int Minimum, int Maximum, Version Version)
	{
		public bool Supports(int schema) => schema >= this.Minimum && schema <= this.Maximum;
	}
	#endregion
}
