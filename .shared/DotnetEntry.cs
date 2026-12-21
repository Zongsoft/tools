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

namespace Zongsoft.Tools;

/// <summary>识别 dotnet 直接启动或通过 exec 启动的主程序集，程序集之后的参数由应用处理。</summary>
internal static partial class DotnetEntry
{
	#region 公共方法
	public static string Parse(string[] entry)
	{
		int index = entry.Length > 1 && entry[1] == "exec" ? 2 : 1;
		if(index >= entry.Length)
			return null;

		// 不跳过宿主选项或子命令，否则实际使用的框架配置可能与入口程序集不一致。
		var file = entry[index];
		if(file.StartsWith('-') || file.StartsWith('@') || !file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
			return null;

		return Path.GetFileName(file).Length > ".dll".Length && ApplicationPath.Normalize(file) != null ? file : null;
	}
	#endregion
}
