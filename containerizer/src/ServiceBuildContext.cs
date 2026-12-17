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
	public List<Reference> References { get; } = [];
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

			// 清单可以按相同的容器路径替换模板自带的配置文件。
			if(this.Configuration.ContainsKey(target))
				this.Configuration[target] = (input, null);
			else
				this.AddFile(target, input);
		}
	}

	public void ApplyData(string root, string user)
	{
		foreach(var pair in this.Component.Values.Where(pair => pair.Key.StartsWith("data!", StringComparison.OrdinalIgnoreCase)))
		{
			var target = NormalizeTarget(pair.Key[5..], this.Plan.Id, "data");
			this.ValidateTarget(target, "data");

			var parts = pair.Value?.Split(':', 2);
			if(parts == null || !parts.All(ContainerBundle.IsValidIdentity))
				throw new ContainerizationException(2, string.Format(Properties.Resources.ServiceSource_5_Message, this.Plan.Id, pair.Key));

			var reader = parts.Length == 2;
			var owner = reader ? parts[0].ToLowerInvariant() : this.Plan.Id;
			var path = ServicePlan.Mount.GetSharedPath(root, owner, parts[^1].ToLowerInvariant());

			if((reader && owner == this.Plan.Id) || this.Plan.Mounts.Exists(mount => mount.Source == path))
				throw new ContainerizationException(2, string.Format(Properties.Resources.ServiceSource_5_Message, this.Plan.Id, pair.Key));

			this.Plan.Mounts.Add(new()
			{
				Source = path,
				Target = target,
				Shared = true,
				Owned = !reader,
				ReadOnly = reader,
				User = reader ? null : user,
			});
		}
	}

	public static string NormalizeTarget(string path, string source, string option = "file")
	{
		if(!Files.IsLinuxPath(path) || path.Contains("//", StringComparison.Ordinal) || path.EndsWith('/') || path.Any(character => char.IsControl(character) || character is '$' or '"' or '*' or '?' or '[' or ']'))
			throw new ContainerizationException(2, string.Format(Properties.Resources.ServiceSource_5_Message, source, $"{option}!{path}"));

		return path;
	}

	public void AddFile(string target, string file, string relativePath = null)
	{
		this.ValidateTarget(target, "file");
		this.Configuration.Add(target, (file, relativePath));
	}
	#endregion

	#region 私有方法
	private void ValidateTarget(string target, string option)
	{
		if(this.Configuration.Keys.Concat(this.Plan.Mounts.Select(mount => mount.Target)).Any(existing => existing == target || existing.StartsWith(target + "/", StringComparison.Ordinal) || target.StartsWith(existing + "/", StringComparison.Ordinal)))
			throw new ContainerizationException(2, string.Format(Properties.Resources.ServiceSource_5_Message, this.Plan.Id, $"{option}!{target}"));
	}
	#endregion

	#region 嵌套类型
	/// <summary>记录模板参数引用的目标模板、端口、状态、格式以及待填充的环境变量和命令参数位置。</summary>
	internal readonly record struct Reference(string Parameter, string Template, string Port, string State, string Format, string Environment, int? ArgumentIndex);
	#endregion
}
