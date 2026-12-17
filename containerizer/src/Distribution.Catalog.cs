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
using System.Text.RegularExpressions;

using Zongsoft.Configuration.Profiles;
using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

partial class Distribution
{
	#region 嵌套类型
	/// <summary>按清单缓存已解析的发行版，项目配置按需读取。</summary>
	internal sealed partial class Catalog(string source)
	{
		#region 静态字段
		private static readonly Lazy<Dictionary<string, Definition>> _builtIns = new(() => ReadProfiles(TemplateCatalog.Find("distributions", directory: true)));
		#endregion

		#region 成员字段
		private readonly Dictionary<string, Distribution> _resolved = new(StringComparer.Ordinal);
		private Dictionary<string, Definition> _project;
		#endregion

		#region 公共方法
		public Distribution Load(string value)
		{
			if(string.IsNullOrWhiteSpace(value))
				throw new ContainerizationException(2, Properties.Resources.Manifest_19_Message);

			var parts = value.ToLowerInvariant().Split('@', 2);
			if(!GetNameRegex().IsMatch(parts[0]))
				throw Invalid(value, "distribution");

			if(!_builtIns.Value.TryGetValue(parts[0], out var definition))
			{
				if(source == null)
					throw Invalid(value, "distribution");

				_project ??= ReadProfiles(Path.Combine(source, ".containerizer", "distributions"), _builtIns.Value);
				if(!_project.TryGetValue(parts[0], out definition))
					throw Invalid(value, "distribution");
			}

			var version = parts.Length == 1 ? definition.Versions[0] : parts[1];
			var id = $"{definition.Name}@{version}";
			if(_resolved.TryGetValue(id, out var distribution))
				return distribution;

			if(!definition.Versions.Contains(version, StringComparer.Ordinal))
				throw Invalid(id, "versions");

			distribution = Resolve(definition.Profile, id, version);
			_resolved.Add(id, distribution);

			return distribution;
		}
		#endregion

		#region 私有方法
		private static Dictionary<string, Definition> ReadProfiles(string directory, Dictionary<string, Definition> builtIns = null)
		{
			var profiles = new Dictionary<string, Definition>(StringComparer.OrdinalIgnoreCase);
			if(!Directory.Exists(directory))
				return profiles;

			Files.EnsureNoLinks(directory);
			foreach(var path in Directory.EnumerateFiles(directory, "*.profile").Order(StringComparer.Ordinal))
			{
				Files.EnsureNoLinks(path);
				var name = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
				var definition = ReadProfile(path, name);
				Register(name);

				if(definition.Profile.Entries.TryGetValue("aliases", out var aliases))
				{
					foreach(var alias in (aliases.Value ?? "").ToLowerInvariant().Split(',', StringSplitOptions.TrimEntries))
						Register(alias);
				}

				void Register(string key)
				{
					if(!GetNameRegex().IsMatch(key) || builtIns?.ContainsKey(key) == true || !profiles.TryAdd(key, definition))
						throw Invalid(name, $"aliases/{key}");
				}
			}

			return profiles;
		}

		private static Definition ReadProfile(string path, string name)
		{
			Profile profile;

			try
			{
				profile = Profile.Load(path, new ProfileOptions { Directives = { ProfileDirectiveOptions.Import(ProfileDirectiveBehavior.Suppress) } });
			}
			catch(Exception exception) when(exception is ProfileException or ArgumentException)
			{
				throw Invalid(Path.GetFileName(path), exception.Message);
			}

			var versions = profile.Entries["versions"]?.Value?.ToLowerInvariant().Split(',', StringSplitOptions.TrimEntries);
			if(versions == null || versions.Any(item => !GetIdentifierRegex().IsMatch(item) || item.Contains("..", StringComparison.Ordinal)) ||
				versions.Distinct(StringComparer.Ordinal).Count() != versions.Length)
				throw Invalid(name, "versions");

			var overrides = profile.Sections["versions"];
			if(overrides != null && (overrides.Entries.Count != 0 || overrides.Sections.Any(section => !versions.Contains(section.Name, StringComparer.OrdinalIgnoreCase))))
				throw Invalid(name, "versions");

			return new(name, profile, versions);
		}

		[GeneratedRegex(@"\A[a-z0-9][a-z0-9_-]*\z")]
		private static partial Regex GetNameRegex();

		[GeneratedRegex(@"\A[a-z0-9][a-z0-9._-]*\z")]
		private static partial Regex GetIdentifierRegex();
		#endregion

		#region 嵌套类型
		private sealed record Definition(string Name, Profile Profile, string[] Versions);
		#endregion
	}
	#endregion
}
