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
using System.Text.RegularExpressions;

#if PACKAGER
namespace Zongsoft.Tools.Packager;
#else
namespace Zongsoft.Tools.Containerizer;
#endif

/// <summary>仅解析解释器选项和入口，保留服务中的启动参数和业务参数。</summary>
internal sealed partial class PythonEntry
{
	#region 成员字段
	private bool _ignoreEnvironment;
	private bool _safePath;
	private bool _noSite;
	#endregion

	#region 构造函数
	private PythonEntry() { }
	#endregion

	#region 公共属性
	public bool IgnoresEnvironment => _ignoreEnvironment;
	public string File { get; private set; }
	public string Module { get; private set; }
	#endregion

	#region 公共方法
	public static bool IsVersioned(string name) => VersionedName().IsMatch(name);

	public static bool Matches(string executable, string version) =>
		!IsVersioned(executable) || executable == $"python{Version.Parse(version).ToString(2)}";

	public static PythonEntry Parse(string[] entry, bool requireExtension = true)
	{
		var result = new PythonEntry();

		for(int i = 1; i < entry.Length; i++)
		{
			var argument = entry[i];

			if(argument == "--check-hash-based-pycs")
			{
				if(++i >= entry.Length || entry[i] is not ("default" or "always" or "never"))
					return null;

				continue;
			}

			if(argument == "--")
				return i + 1 < entry.Length ? Script(entry[i + 1]) : null;
			if(!argument.StartsWith('-'))
				return Script(argument);
			if(argument.Length == 1)
				return null;

			// -m 终止解释器选项。-W 和 -X 消耗紧随其后的值，支持合并的短选项。
			for(int j = 1; j < argument.Length; j++)
			{
				char option = argument[j];
				if(option is 'm' or 'W' or 'X')
				{
					var value = j + 1 < argument.Length ? argument[(j + 1)..] : ++i < entry.Length ? entry[i] : null;
					if(string.IsNullOrEmpty(value))
						return null;

					if(option != 'm')
						break;
					if(!ModuleName().IsMatch(value))
						return null;

					result.Module = value;
					return result;
				}

				if(!"bBdEIOPqRsSuvx".Contains(option))
					return null;

				result._ignoreEnvironment |= option is 'E' or 'I';
				result._safePath |= option is 'P' or 'I';
				result._noSite |= option == 'S';
			}
		}

		return null;

		PythonEntry Script(string path)
		{
			if(path == "-" || requireExtension && Path.GetExtension(path) is not (".py" or ".pyz"))
				return null;

			result.File = path;
			return result;
		}
	}
	#endregion

	#region 私有方法
	[GeneratedRegex(@"\Apython[0-9]+\.[0-9]+\z")]
	private static partial Regex VersionedName();

	[GeneratedRegex(@"\A[\p{L}_][\p{L}\p{N}_]*(?:\.[\p{L}_][\p{L}\p{N}_]*)*\z")]
	private static partial Regex ModuleName();
	#endregion
}
