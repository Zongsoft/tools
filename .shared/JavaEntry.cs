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

namespace Zongsoft.Tools;

/// <summary>按 Java 启动器的参数顺序识别可执行 JAR，不解释入口之后的应用参数。</summary>
internal static class JavaEntry
{
	#region 公共方法
	public static string Parse(string[] entry, bool requireExtension = true)
	{
		for(int i = 1; i < entry.Length; i++)
		{
			var argument = entry[i];
			if(argument == "-jar")
			{
				if(++i >= entry.Length || !IsOperand(entry[i]))
					return null;

				var file = entry[i];
				return !requireExtension || file.EndsWith(".jar", StringComparison.Ordinal) ? file : null;
			}

			// 遇到主类、源文件、参数文件或其他启动模式时停止，后面的 -jar 不能决定入口。
			if(!argument.StartsWith('-'))
				return null;

			int separator = argument.IndexOf('=');
			var option = separator < 0 ? argument : argument[..separator];

			switch(option)
			{
				case "-cp" or "-classpath" or "-p" or "--class-path" or "--module-path" or "--upgrade-module-path" or
					"--add-modules" or "--limit-modules" or "--add-exports" or "--add-opens" or "--add-reads" or
					"--patch-module" or "--enable-native-access":
					if(separator >= 0)
					{
						if(!option.StartsWith("--", StringComparison.Ordinal) || separator == argument.Length - 1)
							return null;
					}
					else if(++i >= entry.Length || !IsOperand(entry[i]))
						return null;
					break;
				case "--finalization" or "--illegal-access" or "--illegal-native-access" or "--sun-misc-unsafe-memory-access":
					if(separator < 0 || separator == argument.Length - 1)
						return null;
					break;
				default:
					if(!IsStandaloneOption(argument))
						return null;
					break;
			}
		}

		return null;

		static bool IsOperand(string value) => value.Length != 0 && value[0] is not ('-' or '@');
	}
	#endregion

	#region 私有方法
	private static bool IsStandaloneOption(string argument)
	{
		// 只判断选项是否占用下一个参数，具体的 JVM 配置由目标运行时校验。
		if(argument is "-server" or "-client" or "-showversion" or "--show-version" or "--show-module-resolution" or
			"--enable-preview" or "--disable-@files" or "-verbose" or "-ea" or "-enableassertions" or "-da" or
			"-disableassertions" or "-esa" or "-enablesystemassertions" or "-dsa" or "-disablesystemassertions")
			return true;

		if(argument is ['-', 'D' or 'X', _, ..])
			return argument is not ("-Xlog:help" or "-Xshare:dump");

		int separator = argument.IndexOf(':');
		if(separator < 0 || separator == argument.Length - 1)
			return false;

		return argument[..separator] is "-javaagent" or "-agentlib" or "-agentpath" or "-verbose" or
			"-ea" or "-enableassertions" or "-da" or "-disableassertions";
	}
	#endregion
}
