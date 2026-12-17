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
using System.Globalization;

#if PACKAGER
namespace Zongsoft.Tools.Packager;
#elif MIGRATOR
namespace Zongsoft.Tools.Migrator;
#elif CONTAINERIZER
namespace Zongsoft.Tools.Containerizer;
#endif

/// <summary>生成供 POSIX Shell 解析的参数和诊断脚本。</summary>
internal static class ShellUtility
{
	/// <summary>将任意文本作为一个字面参数传给 Shell。</summary>
	/// <param name="text">未经引用的文本。</param>
	/// <returns>由单引号保护的完整参数。</returns>
	internal static string QuoteArgument(string text) => $"'{text?.Replace("'", "'\"'\"'", StringComparison.Ordinal)}'";

	#if PACKAGER || MIGRATOR
	/// <summary>生成按现场语言输出到标准错误的脚本，读取资源时不改变制作进程的语言。</summary>
	/// <param name="name">错误消息的资源名称。</param>
	/// <returns>根据语言环境选择中英文消息的 Shell 语句。</returns>
	internal static string GetErrorScript(string name)
	{
		var resources = Properties.Resources.ResourceManager;
		var chinese = resources.GetString(name, CultureInfo.GetCultureInfo("zh-Hans"));
		var english = resources.GetString(name, CultureInfo.InvariantCulture);

		return $$$$"""
			case "${LC_ALL:-${LC_MESSAGES:-${LANG:-}}}" in
				zh*) printf '%s\n' {{{{QuoteArgument(chinese)}}}} ;;
				*) printf '%s\n' {{{{QuoteArgument(english)}}}} ;;
			esac >&2
			""";
	}
	#endif
}
