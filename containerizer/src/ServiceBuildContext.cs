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
using System.Collections.Generic;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

internal sealed class ServiceBuildContext(ContainerManifest.Component component)
{
	#region 公共属性
	public ContainerManifest.Component Component { get; } = component ?? throw new ArgumentNullException(nameof(component));
	public ServicePlan Plan { get; init; } = new();
	public Dictionary<string, string> Environment { get; } = new(StringComparer.Ordinal);
	public Dictionary<string, string> Settings { get; } = new(StringComparer.OrdinalIgnoreCase);
	public Dictionary<string, (string Source, string RelativePath)> Configuration { get; } = new(StringComparer.Ordinal);
	public PackageReader.Descriptor Package => this.Component.Package;
	public HashSet<string> ManagedEnvironment { get; } = new(StringComparer.Ordinal);
	public List<string> MissingSettings { get; } = [];
	public string ImageRepository { get; init; }
	#endregion

	#region 公共方法
	public void ApplyFiles(ContainerManifest manifest)
	{
		var component = this.Component;

		foreach(var pair in component.Values.Where(pair => pair.Key.StartsWith("file!", StringComparison.OrdinalIgnoreCase)))
		{
			var target = NormalizeTarget(pair.Key[5..], component.Name);
			var input = manifest.ResolvePath(pair.Value ?? "");
			Files.EnsureNoLinks(input);

			if(!File.Exists(input))
				throw new ContainerizationException(2, string.Format(Properties.Resources.ServiceSource_6_Message, input));

			this.AddFile(target, input);
		}
	}

	public static string NormalizeTarget(string path, string source)
	{
		if(!Files.IsLinuxPath(path) || path.Contains("//", StringComparison.Ordinal) || path.EndsWith('/') || path.Any(character => char.IsControl(character) || character is '$' or '"' or '*' or '?' or '[' or ']'))
			throw new ContainerizationException(2, string.Format(Properties.Resources.ServiceSource_5_Message, source, $"file!{path}"));

		return path;
	}

	public void AddFile(string target, string file, string relativePath = null)
	{
		if(this.Configuration.Keys.Concat(this.Plan.Mounts.Select(mount => mount.Target)).Any(existing => existing == target || existing.StartsWith(target + "/", StringComparison.Ordinal) || target.StartsWith(existing + "/", StringComparison.Ordinal)))
			throw new ContainerizationException(2, string.Format(Properties.Resources.ServiceSource_5_Message, this.Plan.Id, $"file!{target}"));

		this.Configuration.Add(target, (file, relativePath));
	}
	#endregion
}
