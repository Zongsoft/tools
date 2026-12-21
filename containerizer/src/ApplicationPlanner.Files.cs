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
	#region 公共方法
	public static void ValidateFileMounts(ServiceBuildContext source, ContainerManifest manifest)
	{
		// 模块搜索依赖的环境变量在没有挂载时也要参与规划，候选文件只在需要时枚举。
		var modules = source.Entry.Python?.Module == null ? null : source.Entry.Python.GetModuleFiles(source, manifest);
		ValidateFileMounts(source, GetEntryFiles(source, manifest, modules));
	}

	public static void ValidateFileMounts(ServiceBuildContext source, IEnumerable<string> files)
	{
		if(source.Configuration.Count == 0)
			return;

		foreach(var file in files)
		{
			var path = source.Package.Binaries.Resolve(source.Plan.WorkingDirectory, file);
			if(path == null)
				throw UnknownEntry(source, file);

			foreach(var target in source.Configuration.Keys)
			{
				if(ServiceBuildContext.Overlaps(target, path))
					throw new ContainerizationException(2, string.Format(Properties.Resources.ServiceSource_EntryConflict, source.Component.Name, target, path));
			}
		}
	}
	#endregion

	#region 私有方法
	private static IEnumerable<string> GetEntryFiles(ServiceBuildContext source, ContainerManifest manifest, IEnumerable<string> modules)
	{
		var entry = source.Entry;
		foreach(var path in source.GetProgramPaths())
		{
			yield return path;

			var binaries = source.Package.Binaries;
			var interpreter = binaries.GetInterpreter(binaries.Resolve(source.Plan.WorkingDirectory, path));
			if(interpreter == null)
				continue;

			yield return interpreter.Path;
			if(interpreter.Program is not string command)
				continue;

			foreach(var candidate in GetInterpreterPrograms(command))
				yield return candidate;
		}

		if(entry.File != null)
		{
			yield return entry.File;

			if(entry.FrameworkConfiguration is string configuration)
			{
				yield return configuration;
				yield return entry.DevelopmentConfiguration;
			}
		}
		else if(modules != null)
		{
			foreach(var module in modules)
				yield return module;
		}
		else if(!entry.IsAppHost && entry.Runtime != null)
		{
			var program = source.Plan.Entrypoint[0];
			if(entry.Runtime == ApplicationDocument.NodeRuntime)
				throw NodeEntry.Invalid(source.Plan.Id, program);

			throw UnknownEntry(source, program);
		}

		if(source.Runtime != null)
		{
			foreach(var executable in source.Runtime.GetExecutablePaths())
				yield return executable;
		}

		IEnumerable<string> GetInterpreterPrograms(string command)
		{
			// env 可按 PATH 选取程序。复杂选项和赋值无法静态确定入口。
			if(command.StartsWith('-') || command.AsSpan().ContainsAny("=\\\"'$"))
				throw UnknownEntry(source, command);

			// 裸命令的 PATH 在解析启动程序时已展开，带路径的脚本此时才需要它。
			string search = null;
			if(!command.Contains('/') && source.Plan.Entrypoint[0].Contains('/'))
			{
				search = ResolveEnvironment(source, manifest, "PATH", out var deferred);
				if(deferred)
					return [];
			}

			return source.GetProgramPaths(command, search);
		}
	}

	private static ContainerizationException UnknownEntry(ServiceBuildContext source, string entry) =>
		new(2, string.Format(Properties.Resources.ServiceSource_EntryUnknown, source.Plan.Id, entry));
	#endregion
}
