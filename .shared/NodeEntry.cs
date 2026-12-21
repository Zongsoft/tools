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

/// <summary>仅识别可明确区分 Node.js 启动选项和主脚本的命令，脚本之后的参数原样保留。</summary>
internal static partial class NodeEntry
{
	#region 公共方法
	public static string Parse(string[] entry, bool requireExtension = true)
	{
		for(int i = 1; i < entry.Length; i++)
		{
			var argument = entry[i];
			if(argument == "--")
				return ++i < entry.Length ? Script(entry[i]) : null;
			if(!argument.StartsWith('-'))
				return Script(argument);

			int separator = argument.IndexOf('=');
			var option = separator < 0 ? argument : argument[..separator];

			switch(option)
			{
				case "-r" or "-C" or "--require" or "--import" or "--loader" or "--experimental-loader" or "--conditions" or
					"--env-file" or "--env-file-if-exists" or "--title" or "--dns-result-order" or "--unhandled-rejections" or "--icu-data-dir":
					if(separator >= 0)
					{
						if(option.Length == 2 || separator == argument.Length - 1)
							return null;
					}
					else if(++i >= entry.Length || entry[i].StartsWith('-'))
						return null;
					break;
				case "--no-warnings" or "--enable-source-maps" or "--trace-warnings" or "--trace-deprecation" or
					"--no-deprecation" or "--throw-deprecation" or "--trace-uncaught" or "--abort-on-uncaught-exception" or
					"--preserve-symlinks" or "--preserve-symlinks-main" or "--expose-gc" or "--use-strict" or "--watch":
					if(separator >= 0)
						return null;
					break;
				case "--max-old-space-size" or "--max-semi-space-size" or "--stack-size":
					if(separator < 0 || separator == argument.Length - 1)
						return null;
					break;
				case "--inspect" or "--inspect-brk":
					if(separator == argument.Length - 1)
						return null;
					break;
				default:
					// 短选项允许紧接操作数，例如 -r./register.cjs。
					if(!argument.StartsWith("-r", StringComparison.Ordinal) && !argument.StartsWith("-C", StringComparison.Ordinal))
						return null;
					break;
			}
		}

		return null;

		string Script(string path)
		{
			// 保留脚本原名以校验末尾的目录标记；自备环境的目录启动仍不推断入口文件。
			var extension = Path.GetExtension(ApplicationPath.Normalize(path) ?? path);
			if(extension is ".js" or ".mjs" or ".cjs")
				return path;

			// 自备运行时允许明确指定无扩展名文件，但不能将标准输入或目录当作脚本。
			if(requireExtension || extension.Length != 0 || path == "-" || Path.GetFileName(path) is "" or "." or "..")
				return null;

			return path;
		}
	}
	#endregion
}
