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
using System.Text;
using System.Text.Json;
using System.Collections.Generic;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

partial class RuntimePlan
{
	#region 私有方法
	private string VerifyFrameworks(string output, FrameworkMetadata metadata)
	{
		var selected = this.SelectFramework(output, _frameworks[0]);
		var identity = $"{this.Definition.Name}@{selected.Version}";
		if(this.Definition.Name != ApplicationDocument.AspNetCoreRuntime)
			return identity;

		// 旧缓存不含依赖配置，或者配置不属于本次选中的补丁时，不能复用该缓存。
		if(metadata?.Path != selected.Configuration || string.IsNullOrEmpty(metadata.Content) ||
			Encoding.UTF8.GetByteCount(metadata.Content) > BindingDocument.MaximumLength)
			throw this.Failure(selected.Configuration);

		var dependency = this.ReadDependency(metadata);
		var direct = _frameworks.Length > 1 ? _frameworks[1] : null;

		if(direct != null)
		{
			var minimum = direct.Minimum > dependency.Minimum ? direct.Minimum : dependency.Minimum;
			if(direct.Definition != dependency.Definition || !direct.Accepts(minimum) || !dependency.Accepts(minimum))
				throw this.Failure($"{dependency.Definition.Framework} {direct.Minimum} / {dependency.Minimum}");

			dependency = direct with { Minimum = minimum, Exact = direct.Exact || dependency.Exact };
		}

		// 只显式声明 ASP.NET Core 的应用同样核验其依赖，完成清单仍按应用直接声明的框架锁定。
		var actual = this.SelectFramework(output, dependency);
		return direct == null ? identity : $"{identity};{direct.Definition.Name}@{actual.Version}";
	}

	private Framework ReadDependency(FrameworkMetadata metadata)
	{
		try
		{
			var requirements = ApplicationDocument.ReadFrameworks(metadata.Content, _rollForward);
			if(requirements is not [{ Runtime: ApplicationDocument.DotnetRuntime } requirement])
				throw this.Failure(metadata.Path);

			return new(RuntimeCatalog.Find(requirement.Runtime), requirement.Version) { Exact = requirement.Exact };
		}
		catch(Exception exception) when(exception is JsonException or InvalidOperationException or InvalidDataException or KeyNotFoundException)
		{
			throw new ContainerizationException(2, string.Format(Properties.Resources.RuntimePlan_Verification, metadata.Path), exception);
		}
	}

	private (Version Version, string Configuration) SelectFramework(string output, Framework framework)
	{
		var name = framework.Definition.Framework;
		Version actual = null;
		string directory = null;

		foreach(var line in output.Split('\n'))
		{
			var parts = line.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			if(parts.Length != 3 || parts[0] != name || !ApplicationDocument.TryFrameworkVersion(parts[1], out var version) ||
				!framework.Accepts(version) || actual != null && version <= actual)
				continue;

			if(parts[2] is not ['[', .., ']'] || !Files.IsLinuxPath(parts[2][1..^1]))
				throw this.Failure(name);

			actual = version;
			directory = parts[2][1..^1];
		}

		if(actual == null || framework.Locked != null && framework.Locked != actual)
		{
			var required = (framework.Locked ?? framework.RequiredPatch)?.ToString() ?? $"{framework.Minimum.ToString(2)}.x (>= {framework.Minimum})";
			throw this.Failure($"{name} {required}");
		}

		return (actual, $"{directory}/{actual}/{name}.runtimeconfig.json");
	}
	#endregion

	#region 嵌套类型
	/// <summary>保存所选共享框架的配置及安装位置，复用时按当前应用的前滚策略重新解析。</summary>
	internal sealed record FrameworkMetadata(string Path, string Content);
	#endregion
}
