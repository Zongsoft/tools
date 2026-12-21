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

#if PACKAGER
namespace Zongsoft.Tools.Packager;
#else
namespace Zongsoft.Tools.Containerizer;
#endif

/// <summary>按主服务命令及包内已选中的程序识别应用入口，不推断要安装的运行时。</summary>
internal sealed class ApplicationEntry
{
	#region 构造函数
	private ApplicationEntry(string program, string runtime = null, string file = null)
	{
		this.Program = program;
		this.Runtime = runtime;
		this.File = file;
	}
	#endregion

	#region 公共属性
	public static ApplicationEntry Unresolved { get; } = new(null);

	/// <summary>获取包内程序的安装路径，系统提供的程序为 <c>null</c>。</summary>
	public string Program { get; }
	public string Runtime { get; }
	public string File { get; }
	public bool IsAppHost { get; private init; }
	public PythonEntry Python { get; private init; }
	public string FrameworkConfiguration { get; private init; }
	public string DevelopmentConfiguration { get; private init; }
	#endregion

	#region 公共方法
	public static ApplicationEntry Resolve(string[] command, string program, string target, DotnetEntry.AppHost binding, bool configuration, bool requireExtension,
		Func<string, string> resolveAssembly = null)
	{
		// ELF 绑定不随宿主改名而改变。只有未识别的非脚本程序才使用同名配置推断宿主。
		if(binding != null)
			return Framework(binding.GetAssemblyPath(target), true);

		var name = Path.GetFileName(command[0]);

		switch(name)
		{
			case "dotnet":
				return Framework(DotnetEntry.Parse(command) ??
					throw ApplicationDocument.Invalid("command", "dotnet [exec] <assembly.dll> [args...]"));
			case "java":
				return new(program, ApplicationDocument.JavaRuntime, JavaEntry.Parse(command, requireExtension));
			case "node":
				return new(program, ApplicationDocument.NodeRuntime, NodeEntry.Parse(command, requireExtension));
			case "python" or "python3":
			case var _ when PythonEntry.IsVersioned(name):
				var python = PythonEntry.Parse(command, requireExtension);
				return new(program, ApplicationDocument.PythonRuntime, python?.File) { Python = python };
			default:
				return configuration ? Framework(target + ".dll", true) : new(program);
		}

		ApplicationEntry Framework(string file, bool appHost = false)
		{
			// 保留命令中的程序集路径，按宿主实际加载的 DLL 确定两个配置文件。
			var assembly = file == null ? null : resolveAssembly?.Invoke(file) ?? file;
			return new(program, ApplicationDocument.DotnetRuntime, file)
			{
				IsAppHost = appHost,
				FrameworkConfiguration = Path.ChangeExtension(assembly, ".runtimeconfig.json"),
				DevelopmentConfiguration = Path.ChangeExtension(assembly, ".runtimeconfig.dev.json"),
			};
		}
	}
	#endregion
}
