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
using System.Text.RegularExpressions;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

/// <summary>只加载工具随附的运行时定义，应用清单不能指定下载地址或安装命令。</summary>
internal static partial class RuntimeCatalog
{
	#region 静态字段
	private static readonly Lazy<Dictionary<string, Definition>> _definitions = new(Load);
	#endregion

	#region 公共方法
	public static Definition Find(string name) => ApplicationDocument.RuntimeNames.TryGetValue(name, out var key) ? _definitions.Value[key] : null;
	#endregion

	#region 私有方法
	private static Dictionary<string, Definition> Load()
	{
		var definitions = new Dictionary<string, Definition>(StringComparer.Ordinal);

		foreach(var (name, profile) in TemplateCatalog.LoadProfiles("runtimes", ApplicationDocument.RuntimeNames, Invalid))
		{
			if(!ContainerBundle.IsValidIdentity(name))
				throw Invalid(name);

			var fields = profile.Entries;
			var definition = new Definition
			{
				Name = name,
				Provider = Required("provider"),
				Executable = Required("executable"),
				Executables = fields["executables"]?.Value?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [],
				Verify = Required("verify"),
				Framework = fields["framework"]?.Value,
				Package = fields["package"]?.Value,
				Default = fields["default"]?.Value,
				Directory = fields["directory"]?.Value,
				Home = fields["home"]?.Value,
				Libraries = fields["libraries"]?.Value,
			};

			if(!ExecutableName().IsMatch(definition.Executable) || definition.Executables.Any(item => !ExecutableName().IsMatch(item)))
				throw Invalid(name);

			if(profile.Sections["environment"] is { } environment)
			{
				foreach(var item in environment.Entries)
				{
					if(!ApplicationDocument.IsEnvironmentName(item.Name) || item.Name == "PATH" || item.Name == definition.Home ||
						string.IsNullOrEmpty(item.Value) || item.Value.Any(c => char.IsControl(c) || c is '$' or '"' or '\\') ||
						!definition.Environment.TryAdd(item.Name, item.Value))
						throw Invalid(name);
				}
			}

			if(definition.Provider == "framework")
			{
				if(ApplicationDocument.GetFrameworkRuntime(definition.Framework) != name || string.IsNullOrEmpty(definition.Package))
					throw Invalid(name);
			}
			else
			{
				var validProvider = (name, definition.Provider) is (ApplicationDocument.JavaRuntime, "temurin") or
					(ApplicationDocument.NodeRuntime, "nodejs") or (ApplicationDocument.PythonRuntime, "cpython");
				if(!validProvider || definition.Framework != null || !Files.IsLinuxPath(definition.Directory) ||
					string.IsNullOrEmpty(definition.Default) || profile.Sections["release"] == null)
					throw Invalid(name);

				foreach(var section in profile.Sections["release"].Sections)
				{
					var version = section.Entries["version"]?.Value;
					var build = section.Entries["build"]?.Value ?? version;

					if(version == null || !ReleaseVersion().IsMatch(version))
						throw Invalid(name);

					foreach(var architecture in new[] { "x64", "arm64" })
					{
						var url = section.Entries[architecture]?.Value;
						var hash = section.Entries[$"{architecture}-sha256"]?.Value;

						if(!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
							hash?.Length != 64 || !hash.All(char.IsAsciiHexDigit) ||
							!definition.Releases.TryAdd((architecture, version), new(version, url, hash, build)))
							throw Invalid(name);
					}
				}
			}

			definitions.Add(name, definition);

			string Required(string key) => !string.IsNullOrWhiteSpace(fields[key]?.Value) ? fields[key].Value : throw Invalid(name);
		}

		return definitions;

		static ContainerizationException Invalid(string name) => new(3, string.Format(Properties.Resources.RuntimePlan_Profile, name));
	}

	[GeneratedRegex(@"\A[0-9]+(?:\.[0-9]+){2,3}(?:\+[0-9]+)?\z")]
	private static partial Regex ReleaseVersion();

	[GeneratedRegex(@"\A[a-zA-Z0-9][a-zA-Z0-9._-]*\z")]
	private static partial Regex ExecutableName();
	#endregion

	#region 嵌套类型
	internal sealed class Definition
	{
		public string Name { get; init; }
		public string Provider { get; init; }
		public string Executable { get; init; }
		public string[] Executables { get; init; }
		public Dictionary<string, string> Environment { get; } = new(StringComparer.Ordinal);
		public string Verify { get; init; }
		public string Framework { get; init; }
		public string Package { get; init; }
		public string Default { get; init; }
		public string Directory { get; init; }
		public string Home { get; init; }
		public string Libraries { get; init; }
		public Dictionary<(string Architecture, string Version), Release> Releases { get; } = [];

		public bool Accepts(string executable) => executable == this.Executable || this.Executables.Contains(executable) ||
			this.Name == ApplicationDocument.PythonRuntime && PythonEntry.IsVersioned(executable);
	}

	internal sealed record Release(string Version, string Url, string Hash, string Build);
	#endregion
}
