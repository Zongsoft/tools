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

namespace Zongsoft.Tools;

/// <summary>规范化安装包中的 Linux 目标路径，不解析制作机文件系统或符号链接。</summary>
internal static class ApplicationPath
{
	#region 常量定义
	public const string SystemPath = "/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin";
	#endregion

	#region 公共方法
	public static IEnumerable<string> GetProgramPaths(string program, string directory, string searchPath)
	{
		if(program.Contains('/'))
		{
			yield return Resolve(directory, program);
			yield break;
		}

		foreach(var path in (searchPath ?? SystemPath).Split(':'))
			yield return Resolve(directory, path.Length == 0 ? program : path + "/" + program);
	}

	public static string Resolve(string directory, string name)
	{
		var absolute = name.StartsWith('/') ? name : $"{directory}/{name}";
		var segments = new List<string>();

		foreach(var segment in absolute.Split('/', StringSplitOptions.RemoveEmptyEntries))
		{
			if(segment == "..")
			{
				if(segments.Count > 0)
					segments.RemoveAt(segments.Count - 1);
			}
			else if(segment != ".")
				segments.Add(segment);
		}

		return "/" + string.Join('/', segments);
	}

	// 规范化目录允许末尾的 / 和 /.，明确的文件入口则必须在折叠路径前排除这两种写法。
	public static string NormalizeFile(string path) =>
		path.EndsWith('/') || path.EndsWith("/.", StringComparison.Ordinal) ? null : Normalize(path);

	public static string Normalize(string path)
	{
		if(string.IsNullOrEmpty(path) || path.Contains('\\') || path.Any(char.IsControl))
			return null;

		if(!path.StartsWith('.') && !path.EndsWith('/') && !path.Contains("//", StringComparison.Ordinal) && !path.Contains("/.", StringComparison.Ordinal))
			return path;

		var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
		if(parts.Contains(".."))
			return null;

		var name = string.Join('/', parts.Where(part => part != "."));
		return path.StartsWith('/') ? "/" + name : name.Length == 0 ? "." : name;
	}
	#endregion
}
