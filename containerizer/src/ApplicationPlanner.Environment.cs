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
using System.Collections.Generic;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

partial class ApplicationPlanner
{
	#region 内部方法
	internal static string ResolveEnvironment(ServiceBuildContext source, ContainerManifest manifest, string name, out bool deferred)
	{
		deferred = false;
		var value = source.Environment.GetValueOrDefault(name);
		if(manifest?.IsPlanning != true || manifest.IsComplete || !ContainerManifest.HasVariables(value))
			return value;

		// 仅展开清单中的表达式。主服务保留字面值，Linux 环境变量名须按实际大小写匹配。
		const string PREFIX = "environment!";
		foreach(var key in source.Component.Values.Keys)
		{
			if(!key.StartsWith(PREFIX, StringComparison.OrdinalIgnoreCase) || !key.AsSpan(PREFIX.Length).SequenceEqual(name))
				continue;

			if(manifest.Evaluator.TryEvaluate(value, out var result, out _))
				return result;

			deferred = true;
			if(!source.MissingSettings.Contains(key))
				source.MissingSettings.Add(key);

			return null;
		}

		return value;
	}
	#endregion

	#region 私有方法
	private static void ConfigureEnvironment(ServiceBuildContext source, ApplicationDocument.ServiceDefinition unit, ContainerManifest manifest)
	{
		if(unit.InvalidEnvironmentDirective != null)
			throw Invalid(unit.InvalidEnvironmentDirective);

		foreach(var item in unit.Environment)
			source.Environment[item.Key] = item.Value;

		// 空的 Environment= 仅重置服务自身的声明，清单始终最后覆盖。
		ServiceOptions.ApplyEnvironment(source.Component, source, manifest);

		// Linux 环境变量区分大小写，完成清单中的同名键则不能仅以大小写区分。
		var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach(var name in source.Environment.Keys)
		{
			if(!names.Add(name))
				throw Invalid($"Environment ({name})");
		}

		ContainerizationException Invalid(string directive) =>
			new(2, string.Format(Properties.Resources.ApplicationBuilder_6_Message, source.Plan.Id, source.Package.Application.Service, directive));
	}
	#endregion
}
