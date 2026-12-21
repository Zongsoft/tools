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
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

using Zongsoft.Components;
using Zongsoft.Terminals;
using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

/// <summary>Shares verified public runtime files, never application build layers or inputs.</summary>
internal sealed partial class RuntimeEnvironmentCache(ContainerEngine engine, string cacheRoot = null, bool refresh = false,
	Action<CommandOutletContent> output = null, Action<CommandOutletContent> error = null)
{
	#region 成员字段
	private readonly Action<CommandOutletContent> _output = output ?? Terminal.WriteLine;
	private readonly HashSet<string> _refreshedProfiles = [];
	private readonly Dictionary<string, ImagePlan> _baseImages = [];
	#endregion

	#region 公共方法
	public async Task<ImagePlan> PrepareAsync(Distribution distribution, string architecture, RuntimePlan runtime, string directory, CancellationToken cancellation, LibraryPlan libraries = null)
	{
		var recipe = RuntimePlan.GetRecipe(distribution, runtime, libraries);
		var profile = $"{distribution.Id}-{architecture}-{runtime?.Profile ?? "native"}";
		if(!string.IsNullOrEmpty(libraries?.Identity))
			profile += $"-{Files.HashText(libraries.Identity)[..16]}";

		var root = Path.Combine(cacheRoot ?? BuildStorage.CacheRoot, "runtime", engine.Executable, profile);

		Files.EnsureNoLinks(root);
		Files.CreatePrivateDirectory(root);

		using var cacheLock = await BuildStorage.AcquireLockAsync(root, cacheRoot, cancellation);
		using var timing = Utility.MeasureOutput(_output, Properties.Resources.Run_Elapsed, profile);
		var baselineKey = $"{distribution.Image}/{architecture}";

		if(!_baseImages.TryGetValue(baselineKey, out var baseline))
		{
			baseline = await engine.ResolveAsync(distribution.Image, null, null, architecture, cancellation, refresh);
			_baseImages.Add(baselineKey, baseline);
		}

		var signature = GetSignature(recipe);
		var metadata = Path.Combine(root, "environment.json");

		Files.EnsureNoLinks(metadata);

		var rebuild = refresh && !_refreshedProfiles.Contains(profile);
		var cached = rebuild ? null : ReadRecord(metadata, root, signature, runtime);

		// 已有缓存通过实际版本核验时直接复用。否则尝试从软件源还原锁定的补丁。
		if(cached == null && runtime?.HasLockedFrameworks == true)
		{
			recipe = RuntimePlan.GetRecipe(distribution, runtime, libraries, true);
			signature = GetSignature(recipe);
			cached = rebuild ? null : ReadRecord(metadata, root, signature, runtime);
		}

		if(cached != null)
			_output(Utility.FormatOutput(Properties.Resources.RuntimeCache_Hit, profile));
		else
		{
			_output(Utility.FormatOutput(rebuild ? Properties.Resources.RuntimeCache_Refresh : Properties.Resources.RuntimeCache_Prepare, profile));
			cached = await this.CreateEnvironmentAsync(root, baseline, recipe, signature, runtime, cancellation);
			_refreshedProfiles.Add(profile);
		}

		// Copy while holding the lock: another build may replace this generation afterwards.
		Files.CreatePrivateDirectory(directory);
		File.Copy(Files.ResolveRelativePath(root, cached.Archive), Path.Combine(directory, "runtime.tar"));
		Files.Write(Path.Combine(directory, "runtime.env"), string.Join('\n', cached.Environment.Select(value => value.Split('=', 2)).Select(pair => $"ENV {pair[0]}={JsonSerializer.Serialize(pair[1])}")), true);
		CleanUnusedArchives(root, cached.Archive);

		return baseline;

		string GetSignature(string command) => Files.HashText($"{baseline.Repository}@{baseline.Digest}\n{baseline.Platform}\n{command}\n{runtime?.Environment}\n{libraries?.Identity}");
	}

	#endregion

	#region 私有方法
	private async Task<Record> CreateEnvironmentAsync(string root, ImagePlan baseline, string recipe, string signature, RuntimePlan runtime, CancellationToken cancellation)
	{
		var workspace = Path.Combine(Path.GetTempPath(), $"containerizer-runtime-{Guid.NewGuid():N}");
		var archive = $"runtime-{Guid.NewGuid():N}.tar";
		var path = Files.ResolveRelativePath(root, archive);
		var published = false;

		try
		{
			Files.CreatePrivateDirectory(workspace);
			await using var resources = new BuildResources(engine, error);

			var image = resources.RegisterImage();
			Files.Write(Path.Combine(workspace, "Dockerfile"), $"FROM {engine.GetBuildReference(baseline)}\nRUN {recipe}\n{runtime?.Environment}\n", true);
			await engine.BuildAsync(workspace, baseline.Platform, image, cancellation);
			var probe = runtime == null ? default : await runtime.ProbeAsync(engine, resources, image, workspace, cancellation);
			runtime?.Verify(probe.Output, probe.Metadata);

			using var inspected = JsonDocument.Parse(await engine.InspectAsync(image, cancellation));
			if(!ContainerEngine.MatchesPlatform(inspected.RootElement[0], baseline.Platform))
				throw new ContainerizationException(4, Properties.Resources.Engine_4_Message);

			var config = inspected.RootElement[0].GetProperty("Config");
			if(config.TryGetProperty("Volumes", out var volumes) && volumes.ValueKind == JsonValueKind.Object && volumes.EnumerateObject().Any())
				throw new ContainerizationException(4, Properties.Resources.RuntimeCache_Volumes);

			var container = resources.RegisterContainer();
			await engine.RunAsync(["create", "--name", container, "--entrypoint", "/bin/true", image], workspace, cancellation);
			await engine.RunAsync(["export", "--output", path, container], workspace, cancellation);

			var record = new Record
			{
				Signature = signature,
				Archive = archive,
				Hash = Files.Hash(path),
				Length = new FileInfo(path).Length,
				Runtimes = probe.Output ?? string.Empty,
				Framework = probe.Metadata,
				Environment = config.TryGetProperty("Env", out var variables) && variables.ValueKind == JsonValueKind.Array ? variables.EnumerateArray().Select(value => value.GetString()).ToArray() : [],
			};

			cancellation.ThrowIfCancellationRequested();

			// Only the small pointer is atomically replaced. A failed refresh leaves the previous generation intact.
			Files.Save(Path.Combine(root, "environment.json"), record, CacheJson.Default.Record);
			published = true;

			return record;
		}
		finally
		{
			if(!published && File.Exists(path))
				File.Delete(path);
			if(Directory.Exists(workspace))
				Directory.Delete(workspace, true);
		}
	}

	private static Record ReadRecord(string metadata, string root, string signature, RuntimePlan runtime)
	{
		if(!File.Exists(metadata))
			return null;

		try
		{
			var record = JsonSerializer.Deserialize(File.ReadAllText(metadata), CacheJson.Default.Record);
			if(record == null || record.Signature != signature || !IsCacheArchiveName(record.Archive) || record.Environment == null || record.Runtimes == null)
				return null;
			if(record.Environment.Any(value => string.IsNullOrEmpty(value) || value.IndexOf('=') < 1))
				return null;

			var path = Files.ResolveRelativePath(root, record.Archive);
			if(!File.Exists(path) || new FileInfo(path).Length != record.Length || Files.Hash(path) != record.Hash)
				return null;
			runtime?.Verify(record.Runtimes, record.Framework);

			return record;
		}
		catch(JsonException) { return null; }
		catch(ContainerizationException exception) when(exception.Code == 2) { return null; }
	}

	private static bool IsCacheArchiveName(string name) => name?.Length == 44 && name.StartsWith("runtime-", StringComparison.Ordinal) && name.EndsWith(".tar", StringComparison.Ordinal) && Guid.TryParseExact(name[8..^4], "N", out _);
	private static void CleanUnusedArchives(string root, string current)
	{
		foreach(var path in Directory.EnumerateFiles(root, "runtime-*.tar").Where(path => IsCacheArchiveName(Path.GetFileName(path)) && Path.GetFileName(path) != current))
		{
			Files.EnsureNoLinks(path);
			File.Delete(path);
		}
	}

	#endregion

	#region 嵌套类型
	private sealed class Record
	{
		public string Signature { get; set; }
		public string Archive { get; set; }
		public string Hash { get; set; }
		public long Length { get; set; }
		public string Runtimes { get; set; }
		public RuntimePlan.FrameworkMetadata Framework { get; set; }
		public string[] Environment { get; set; }
	}

	[JsonSerializable(typeof(Record))]
	private partial class CacheJson : JsonSerializerContext;

	#endregion
}
