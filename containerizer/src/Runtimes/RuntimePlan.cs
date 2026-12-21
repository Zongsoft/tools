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
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

/// <summary>同一运行时要求用于公共环境、缓存复核及安装后的最终镜像。</summary>
internal sealed partial class RuntimePlan(RuntimeCatalog.Definition definition, RuntimeCatalog.Release release, string pin)
{
	#region 成员字段
	private readonly Framework[] _frameworks = [];
	private readonly string _rollForward;
	#endregion

	#region 构造函数
	public RuntimePlan(Framework[] frameworks, string rollForward = null) : this(frameworks[0].Definition, null, null)
	{
		_frameworks = frameworks;
		_rollForward = rollForward;
	}
	#endregion

	#region 公共属性
	public RuntimeCatalog.Definition Definition { get; } = definition;
	public RuntimeCatalog.Release Release { get; } = release;
	public Version Minimum => _frameworks.Length == 0 ? null : _frameworks[0].Minimum;
	public bool HasLockedFrameworks => _frameworks.Length > 0 && _frameworks[0].Locked != null;
	public string Profile => $"{this.Definition.Name}-{this.Release?.Version ?? this.Minimum.ToString(2)}";
	public PythonEntry Python { get; init; }
	public string Executable => this.Definition.Framework == null ? $"{this.Definition.Directory}/bin/{this.Definition.Executable}" : $"/usr/bin/{this.Definition.Executable}";
	public string Environment { get; } = GetEnvironment(definition, release);
	#endregion

	#region 公共方法
	public IEnumerable<string> GetExecutablePaths()
	{
		var executable = this.Definition.Executable;
		if(this.Python == null)
			yield return "/usr/bin/" + executable;

		if(this.Definition.Framework != null)
		{
			// 系统包的命令链接和实际宿主可能位于不同的目录。
			foreach(var root in new[] { "/usr/share", "/usr/lib", "/usr/lib64" })
				yield return $"{root}/{executable}/{executable}";

			yield break;
		}

		var directory = this.Definition.Directory + "/bin/";
		yield return directory + executable;

		foreach(var alias in this.Definition.Executables)
			yield return directory + alias;

		if(this.Python != null)
			yield return directory + executable + Version.Parse(this.Release.Version).ToString(2);
	}

	public async Task<(string Output, FrameworkMetadata Metadata)> ProbeAsync(ContainerEngine engine, BuildResources resources, string image, string directory, CancellationToken cancellation)
	{
		string[] options = this.Python == null ? [] : ["-I", "-S", "-B"];
		var result = await engine.RunProcessAsync(["run", "--name", resources.RegisterContainer(), "--rm", "--network", "none", "--entrypoint",
			this.Executable, image, .. options, this.Definition.Verify], directory, cancellation);

		if(result.ExitCode != 0)
			throw this.Failure();

		// java -version 将版本写到标准错误流。
		var output = this.Definition.Provider == "temurin" ? $"{result.Output}\n{result.Error}".Trim() : result.Output.Trim();
		if(this.Definition.Name != ApplicationDocument.AspNetCoreRuntime)
			return (output, null);

		// 只读取宿主所选 ASP.NET Core 的配置。不能按两个框架的补丁号相同来推导依赖。
		var path = this.SelectFramework(output, _frameworks[0]).Configuration;
		var configuration = await engine.RunProcessAsync(["run", "--name", resources.RegisterContainer(), "--rm", "--network", "none", "--entrypoint",
			"/bin/cat", image, path], directory, cancellation);

		if(configuration.ExitCode != 0)
			throw this.Failure(path);

		return (output, new(path, configuration.Output));
	}

	public string Verify(string output, FrameworkMetadata metadata = null)
	{
		if(this.Release != null)
		{
			var version = this.Release.Version;
			var valid = this.Definition.Provider switch
			{
				// JRE 8 的 java -version 使用旧式构建号，锁定标识仍使用发行版本。
				"temurin" => output.Contains($"(build {this.Release.Build})", StringComparison.Ordinal) || output.Contains($"(build {this.Release.Build}-", StringComparison.Ordinal),
				"nodejs" => output == $"v{version}",
				"cpython" => output == $"Python {version}",
				_ => false,
			};

			return valid ? $"{this.Definition.Provider}@{version}" : throw this.Failure();
		}

		return this.VerifyFrameworks(output, metadata);
	}

	#endregion

	#region 私有方法
	private static string GetEnvironment(RuntimeCatalog.Definition definition, RuntimeCatalog.Release release)
	{
		var text = new StringBuilder();
		if(release != null)
		{
			text.Append($"ENV PATH=\"{definition.Directory}/bin:{ApplicationPath.SystemPath}\"\n");
			if(definition.Home != null)
				text.Append($"ENV {definition.Home}=\"{definition.Directory}\"\n");
		}

		foreach(var (key, value) in definition.Environment)
			text.Append($"ENV {key}=\"{value}\"\n");

		return text.ToString().TrimEnd('\n');
	}

	private ContainerizationException Failure(string requirement = null) => new(2, string.Format(Properties.Resources.RuntimePlan_Verification, requirement ?? pin ?? this.Profile));
	#endregion

	#region 嵌套类型
	internal sealed record Framework(RuntimeCatalog.Definition Definition, Version Minimum, Version Locked = null)
	{
		public bool Exact { get; init; }
		public Version RequiredPatch => this.Exact ? this.Minimum : null;
		public bool Accepts(Version version) => this.Exact ? version == this.Minimum :
			version != null && version.Major == this.Minimum.Major && version.Minor == this.Minimum.Minor && version >= this.Minimum;
	}
	#endregion
}
