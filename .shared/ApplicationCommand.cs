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
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Zongsoft.Tools;

/// <summary>解析 Packager 和 Containerizer 共用的单条前台启动命令，不执行 Shell 或展开参数。</summary>
internal static class ApplicationCommand
{
	#region 公共方法
	public static bool TryParse(string command, out string[] arguments, out string relativeProgram, bool allowRelativeProgram = false)
	{
		arguments = null;
		relativeProgram = null;
		if(string.IsNullOrWhiteSpace(command) ||
			command.Any(character => char.IsControl(character) || character is '$' or '%' or '\\' or '\'' or '"' or '|' or '&' or ';' or '<' or '>' or '`'))
			return false;

		var parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
		// 只有生成服务前的 --daemon-command 可以使用 ./ 简写，交付的程序路径必须是绝对路径。
		if(!allowRelativeProgram && !parts[0].StartsWith('/') && parts[0].Contains('/'))
		{
			relativeProgram = parts[0];
			return false;
		}

		if(!IsProgram(parts[0]))
			return false;

		// 只校验独立的 ./ 文件引用，--config=./... 等普通参数保持原义。
		for(int i = 1; i < parts.Length; i++)
		{
			var value = parts[i];
			if(value == ".." || value.StartsWith("../", StringComparison.Ordinal) ||
				value.StartsWith("./", StringComparison.Ordinal) && !IsValidPath(ApplicationPath.Normalize(value)))
				return false;
		}

		arguments = parts;
		return true;
	}

	public static bool IsAbsolutePath(string path) => IsValidPath(path) && path.StartsWith('/');

	/// <summary>检查 Linux 脚本首行，返回解释器、env 选取的程序及包含已读文件头的总读取长度。</summary>
	public static Interpreter ReadInterpreter(Stream input, long length, ReadOnlySpan<byte> magic, out int consumed)
	{
		consumed = magic.Length;
		if(!magic.StartsWith("#!"u8))
			return null;

		Span<byte> header = stackalloc byte[(int)Math.Min(length, 256)];
		magic.CopyTo(header);
		input.ReadExactly(header[magic.Length..]);
		consumed = header.Length;

		int end = header.IndexOf((byte)'\n');
		if(end < 0)
		{
			if(header.Length == 256)
				return null;

			end = header.Length;
		}

		var line = Encoding.UTF8.GetString(header[2..end]);
		if(line.Any(character => char.IsControl(character) && character != '\t' || character == '\uFFFD'))
			return null;

		var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
		if(parts.Length == 0 || !IsAbsolutePath(ApplicationPath.NormalizeFile(parts[0])))
			return null;

		if(Path.GetFileName(parts[0]) != "env")
			return new(parts[0]);

		return parts switch
		{
			[_, var program] when !program.StartsWith('-') => new(parts[0], program),
			[_, "-S", var program, ..] => new(parts[0], program),
			_ => null,
		};
	}
	#endregion

	#region 私有方法
	private static bool IsProgram(string program)
	{
		if(program.StartsWith('/') || program.StartsWith("./", StringComparison.Ordinal))
		{
			var path = ApplicationPath.NormalizeFile(program);
			if(!IsValidPath(path))
				return false;

			program = path[(path.LastIndexOf('/') + 1)..];
		}
		else if(!Regex.IsMatch(program, @"\A[a-zA-Z0-9_][a-zA-Z0-9_.+-]*\z"))
			return false;

		// 仅按程序文件名识别 Shell，publish、refresh 等名称是普通程序。
		return program is not ("sh" or "bash" or "rbash" or "dash" or "ash" or "zsh" or "ksh" or "mksh" or "ksh93" or
			"fish" or "csh" or "tcsh" or "pwsh" or "powershell") && !program.EndsWith(".sh", StringComparison.Ordinal);
	}

	private static bool IsValidPath(string path) => !string.IsNullOrEmpty(path) && path is not ("." or "/") &&
		path.All(character => char.IsLetterOrDigit(character) || character is '/' or '.' or '_' or '-' or '+' or '@');
	#endregion

	#region 嵌套类型
	public sealed record Interpreter(string Path, string Program = null);
	#endregion
}
