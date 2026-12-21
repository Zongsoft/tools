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
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Text.RegularExpressions;

#if PACKAGER
namespace Zongsoft.Tools.Packager;
#else
namespace Zongsoft.Tools.Containerizer;
#endif

partial class ApplicationDocument
{
	#region 常量定义
	public const string DotnetRuntime = "dotnet";
	public const string AspNetCoreRuntime = "aspnetcore";
	public const string JavaRuntime = "java";
	public const string NodeRuntime = "nodejs";
	public const string PythonRuntime = "python";
	public const string ProvidedRuntime = "provided";
	#endregion

	#region 公共属性
	// 每组首项是写入文档的规范名称。provided 不选择内置运行时，没有对应的安装配置。
	public static IReadOnlyDictionary<string, string> RuntimeNames { get; } = CreateNames(
		[DotnetRuntime, "net"],
		[AspNetCoreRuntime, "aspnet"],
		[JavaRuntime, "jre"],
		[NodeRuntime, "node"],
		[PythonRuntime, "py", "python3"]);

	public static IReadOnlyDictionary<string, string> LibraryNames { get; } = CreateNames(
		["glibc"],
		["libgcc"],
		["libstdc++", "stdc++", "cpp"],
		["libatomic"],
		["libunwind"],
		["openssl"],
		["zlib"],
		["zstd"],
		["icu"]);
	#endregion

	#region 公共方法
	public static bool TryParseRuntime(string value, out RuntimeRequirement runtime)
	{
		runtime = null;
		if(string.IsNullOrWhiteSpace(value))
			return false;

		if(value.Equals(ProvidedRuntime, StringComparison.OrdinalIgnoreCase))
		{
			runtime = new(ProvidedRuntime, null);
			return true;
		}

		var parts = value.Split('@', 2);
		if(!RuntimeNames.TryGetValue(parts[0], out var name))
			return false;

		var version = parts.Length == 1 ? null : parts[1];
		if(version != null && (!Number().IsMatch(version) ||
			name is DotnetRuntime or AspNetCoreRuntime && version.Count(character => character == '.') is not (1 or 2)))
			return false;

		runtime = new(name, version);
		return true;
	}

	public static bool MatchesVersion(ReadOnlySpan<char> actual, ReadOnlySpan<char> requested)
	{
		// 制品的构建号不参与声明匹配。只有一段和两段版本可以继续收窄。
		int build = actual.IndexOf('+');
		if(build >= 0)
			actual = actual[..build];

		return actual.SequenceEqual(requested) || requested.Count('.') < 2 && actual.Length > requested.Length &&
			actual[requested.Length] == '.' && actual.StartsWith(requested, StringComparison.Ordinal);
	}

	public static string GetFrameworkRuntime(string framework) => framework switch
	{
		"Microsoft.NETCore.App" => DotnetRuntime,
		"Microsoft.AspNetCore.App" => AspNetCoreRuntime,
		_ => null,
	};

	public static FrameworkRequirement[] ReadFrameworks(string text, string rollForward = null)
	{
		var content = text.AsMemory(text.StartsWith('\uFEFF') ? 1 : 0);
		using var json = JsonDocument.Parse(content, new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = BindingDocument.MaximumDepth });
		var options = json.RootElement.GetProperty("runtimeOptions");
		var exact = IsExact(options, false);
		bool? environment = string.IsNullOrEmpty(rollForward) ? null : ParsePolicy(rollForward, "DOTNET_ROLL_FORWARD");
		var result = new List<FrameworkRequirement>(2);

		var single = options.TryGetProperty("framework", out var framework);
		var multiple = options.TryGetProperty("frameworks", out var frameworks);
		if((single || multiple) && options.TryGetProperty("includedFrameworks", out _))
			throw Invalid("runtimeconfig.json", "framework/frameworks + includedFrameworks");

		if(single)
			Add(framework);

		if(multiple)
		{
			foreach(var item in frameworks.EnumerateArray())
				Add(item);
		}

		return result.Count > 0 ? result.ToArray() : throw Invalid("runtimeconfig.json", "framework");

		void Add(JsonElement item)
		{
			var runtime = GetFrameworkRuntime(item.GetProperty("name").GetString());
			if(runtime == null || result.Exists(entry => entry.Runtime == runtime) ||
				!TryFrameworkVersion(item.GetProperty("version").GetString(), out var version))
				throw Invalid("runtimeconfig.json", "framework");

			// 声明 ASP.NET Core 时始终将它作为主框架，.NET 保留自己的补丁要求。
			result.Insert(runtime == AspNetCoreRuntime ? 0 : result.Count, new(runtime, version, IsExact(item, exact, environment)));
		}

		static bool IsExact(JsonElement element, bool inherited, bool? environment = null)
		{
			if(element.TryGetProperty("applyPatches", out _))
				throw Invalid("runtimeconfig.json", "applyPatches");

			if(element.TryGetProperty("rollForwardOnNoCandidateFx", out _))
				throw Invalid("runtimeconfig.json", "rollForwardOnNoCandidateFx");

			// 先校验配置契约。宿主按环境变量、框架项、全局设置的顺序选择实际策略。
			if(!element.TryGetProperty("rollForward", out var policy))
				return environment ?? inherited;

			var configured = ParsePolicy(policy.ValueKind == JsonValueKind.String ? policy.GetString() : null, "runtimeconfig.json / rollForward");
			return environment ?? configured;
		}

		static bool ParsePolicy(string value, string field)
		{
			// 工具只安装指定的主、次版本。Minor 在该版本存在时与 LatestPatch 一致。
			if(string.Equals(value, "Disable", StringComparison.OrdinalIgnoreCase))
				return true;

			if(string.Equals(value, "Minor", StringComparison.OrdinalIgnoreCase) || string.Equals(value, "LatestPatch", StringComparison.OrdinalIgnoreCase))
				return false;

			throw Invalid(field, "Disable | Minor | LatestPatch");
		}
	}

	public static bool TryFrameworkVersion(string value, out Version version) =>
		System.Version.TryParse(value, out version) && version.Build >= 0 && version.Revision < 0 && version.ToString() == value;

	public static string[] NormalizeLibraries(string[] values)
	{
		if(values == null || values.Length == 0)
			throw Invalid("libraries", "empty");

		var libraries = new SortedDictionary<string, string>(StringComparer.Ordinal);

		foreach(var value in values)
		{
			if(string.IsNullOrWhiteSpace(value))
				throw Invalid("libraries", "empty");

			var parts = value.Split('@', 2);
			if(!LibraryNames.TryGetValue(parts[0], out var name))
				throw Invalid("libraries", value);

			if(parts.Length == 1)
				libraries.TryAdd(name, null);
			else
			{
				if(!Number().IsMatch(parts[1]) || libraries.TryGetValue(name, out var abi) && abi != null && abi != parts[1])
					throw Invalid("libraries", value);

				libraries[name] = parts[1];
			}
		}

		return libraries.Select(pair => pair.Value == null ? pair.Key : $"{pair.Key}@{pair.Value}").ToArray();
	}
	#endregion

	#region 私有方法
	private static FrozenDictionary<string, string> CreateNames(params string[][] groups)
	{
		var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

		foreach(var group in groups)
		{
			foreach(var name in group)
				names.Add(name, group[0]);
		}

		return names.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
	}

	[GeneratedRegex(@"\A(?:0|[1-9][0-9]*)(?:\.(?:0|[1-9][0-9]*)){0,3}\z")]
	private static partial Regex Number();
	#endregion

	#region 嵌套类型
	internal sealed record RuntimeRequirement(string Name, string Version)
	{
		public bool IsFramework => this.Name is DotnetRuntime or AspNetCoreRuntime;

		public bool TryIntersect(RuntimeRequirement required, out string version)
		{
			version = this.Version;
			if(required == null)
				return true;
			if(required.Name != this.Name)
				return false;
			if(required.Version == null || version != null && MatchesVersion(version, required.Version))
				return true;
			if(version != null && !MatchesVersion(required.Version, version))
				return false;

			version = required.Version;
			return true;
		}

		public override string ToString() => this.Version == null ? this.Name : $"{this.Name}@{this.Version}";
	}

	internal readonly record struct FrameworkRequirement(string Runtime, Version Version, bool Exact)
	{
		public bool Matches(string runtime, string version) => this.Runtime == runtime &&
			(version == null || version == this.Version.ToString(2) || version == this.Version.ToString());
	}
	#endregion
}
