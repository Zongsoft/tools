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
using System.Linq;
using System.Collections.Generic;

using Zongsoft.Configuration.Profiles;
using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

/// <summary>从工具自带的配置中解析共享库与发行版软件包的映射。</summary>
internal sealed class LibraryCatalog
{
	#region 静态字段
	private static readonly Lazy<Dictionary<string, Profile>> _profiles = new(() => TemplateCatalog.LoadProfiles("libraries", ApplicationDocument.LibraryNames, Invalid));
	#endregion

	#region 成员字段
	private readonly Dictionary<string, Definition> _names = new(StringComparer.Ordinal);
	private readonly Dictionary<string, Definition> _files = new(StringComparer.Ordinal);
	private readonly Dictionary<string, Definition> _prefixes = new(StringComparer.Ordinal);
	#endregion

	#region 构造函数
	public LibraryCatalog(Distribution distribution)
	{
		var id = distribution.Id.Split('@');
		foreach(var (name, profile) in _profiles.Value)
		{
			var common = profile.Sections[distribution.Format];
			var system = profile.Sections[id[0]];
			var version = system?.Sections[id[1]];
			var abi = Get("abi");
			var provided = Expand(Get("provides"))?.Split(',', StringSplitOptions.TrimEntries);
			var packageNames = Get("packages");
			var packages = abi == null && packageNames?.Contains("${abi}", StringComparison.Ordinal) == true ? [] : Expand(packageNames)?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
			var baseline = Get("base") == "true";

			if(provided == null || provided.Any(string.IsNullOrWhiteSpace) ||
				packages.Any(item => !char.IsAsciiLetterOrDigit(item[0]) || item.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('+' or '-' or '.'))))
				throw Invalid(name);

			var definition = new Definition(name, abi, baseline, packages, provided);
			_names.Add(name, definition);

			foreach(var file in provided)
			{
				if(file.EndsWith('*') ? !_prefixes.TryAdd(file[..^1], definition) : !_files.TryAdd(file, definition))
					throw Invalid(file);
			}

			string Get(string key) => version?.Entries[key]?.Value ?? system?.Entries[key]?.Value ?? common?.Entries[key]?.Value ?? profile.Entries[key]?.Value;
			string Expand(string value) => value?.Replace("${abi}", abi ?? "*", StringComparison.Ordinal);
		}
	}
	#endregion

	#region 公共方法
	public Definition Find(string file)
	{
		if(_files.TryGetValue(file, out var definition))
			return definition;

		foreach(var (prefix, match) in _prefixes)
		{
			if(file.StartsWith(prefix, StringComparison.Ordinal) && file.Length > prefix.Length && file[prefix.Length..].All(char.IsAsciiDigit))
				return match;
		}

		return null;
	}

	public Definition Resolve(string value, string application)
	{
		var parts = value.Split('@', 2);
		if(!_names.TryGetValue(parts[0], out var definition) || parts.Length == 2 && definition.Abi != parts[1] ||
			!definition.Baseline && definition.Packages.Length == 0)
			throw new ContainerizationException(2, string.Format(Properties.Resources.LibraryPlan_Invalid, application, value));

		return definition;
	}
	#endregion

	#region 私有方法
	private static ContainerizationException Invalid(string name) => new(3, string.Format(Properties.Resources.LibraryPlan_Profile, name));
	#endregion

	#region 嵌套类型
	internal sealed record Definition(string Name, string Abi, bool Baseline, string[] Packages, string[] Provides);
	#endregion
}
