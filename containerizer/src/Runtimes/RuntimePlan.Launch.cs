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

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

partial class RuntimePlan
{
	#region 公共方法
	public void ValidateLaunch(ServiceBuildContext source, ContainerManifest manifest)
	{
		var program = source.Plan.Entrypoint[0];
		var paths = this.GetExecutablePaths().ToHashSet(StringComparer.Ordinal);
		var package = source.Package;

		// 探测路径及其上级目录不能被安装包提供的同名程序或链接替换。
		foreach(var path in paths)
			CheckProgram(path);

		if(this.Definition.Name == ApplicationDocument.AspNetCoreRuntime)
		{
			CheckProgram("/bin/cat");
			CheckProgram("/usr/bin/cat");
		}

		if(this.Definition.Home != null)
			CheckHome(this.Definition.Home);

		if(this.Python != null && !this.Python.IgnoresEnvironment)
			CheckHome("PYTHONHOME");

		if(this.Definition.Framework != null)
		{
			CheckHome("DOTNET_ROOT");
			CheckHome("DOTNET_ROOT_" + package.Architecture.ToUpperInvariant());
		}

		// apphost 是应用程序，按包内原生入口校验，不作为运行时命令探测。
		if(source.Entry.IsAppHost)
			return;

		if(program.Contains('/'))
		{
			if(!paths.Contains(ApplicationPath.NormalizeFile(program)))
				throw Conflict(program);

			return;
		}

		if(source.IsProgramDeferred)
			return;

		foreach(var candidate in source.GetProgramPaths())
		{
			if(paths.Contains(candidate))
				return;

			if(package.IsNonDirectory(candidate) || package.HasNonDirectoryParent(candidate))
				throw Conflict("PATH");
		}

		throw Conflict("PATH");

		void CheckProgram(string path)
		{
			if(package.Entries.ContainsKey(path) || package.IsDirectory(path) || package.HasNonDirectoryParent(path))
				throw Conflict(path);
		}

		void CheckHome(string name)
		{
			if(ApplicationPlanner.ResolveEnvironment(source, manifest, name, out _) is not string value)
				return;

			var home = value.TrimEnd('/');
			bool valid = this.Definition.Framework == null ?
				home == this.Definition.Directory :
				home != "/usr/bin" && paths.Contains(home + "/" + this.Definition.Executable);

			if(!valid)
				throw Conflict(name);
		}

		ContainerizationException Conflict(string field) => new(2, string.Format(Properties.Resources.RuntimePlan_Location, source.Plan.Id, field));
	}
	#endregion
}
