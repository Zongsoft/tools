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
using System.Collections.Generic;
using System.Text.RegularExpressions;

#if PACKAGER
namespace Zongsoft.Tools.Packager;
#else
namespace Zongsoft.Tools.Containerizer;
#endif

partial class ApplicationDocument
{
	#region 公共方法
	public static ServiceDefinition ReadService(string root, string text)
	{
		if(Encoding.UTF8.GetByteCount(text) > BindingDocument.MaximumLength)
			throw Invalid("service", "size");

		var active = false;
		string directory = null, signal = null, type = null;
		string[] command = null;
		string user = null, group = null, dynamicUser = null;
		string invalidUser = null, invalidEnvironment = null;
		var environment = new Dictionary<string, string>(StringComparer.Ordinal);

		foreach(var (line, continued) in ReadLines(text.TrimStart('\uFEFF')))
		{
			var trimmed = line.Trim();
			if(trimmed.StartsWith('['))
			{
				active = trimmed == "[Service]";
				continue;
			}

			if(!active || trimmed.Length == 0)
				continue;

			var separator = line.IndexOf('=');
			var name = separator < 0 ? trimmed : line[..separator].Trim();
			var space = name.AsSpan().IndexOfAny(' ', '\t');

			if(separator < 0 || space >= 0)
			{
				if(space >= 0)
					name = name[..space];

				if(name is "User" or "Group" or "DynamicUser")
					invalidUser ??= name;
				else if(name == "KillSignal")
					signal = "";

				continue;
			}

			var value = line[(separator + 1)..];
			ReadDirective(name, name == "ExecStart" ? value : value.TrimEnd(), continued);
		}

		if(command == null)
			throw Invalid("command", "ExecStart");

		root = root.TrimEnd('/');
		if(!ApplicationCommand.IsAbsolutePath(directory) || directory != root && !directory.StartsWith(root + "/", StringComparison.Ordinal))
			throw Invalid("directory", "WorkingDirectory");

		// 已有服务可以随安装包原样交付。仅容器规划需要静态身份、可回放的环境变量和停止信号。
		if(dynamicUser != null && dynamicUser.ToLowerInvariant() is not ("0" or "false" or "no" or "off"))
			invalidUser ??= "DynamicUser";
		if(group != null && user == null)
			invalidUser ??= "Group";

		return new ServiceDefinition
		{
			Directory = directory == root ? "." : directory[(root.Length + 1)..],
			Command = command,
			Type = type,
			KillSignal = signal,
			User = user,
			Group = group,
			Environment = environment,
			InvalidUserDirective = invalidUser,
			InvalidEnvironmentDirective = invalidEnvironment,
		};

		static IEnumerable<(string Text, bool Continued)> ReadLines(string content)
		{
			using var reader = new StringReader(content);
			StringBuilder pending = null;

			while(reader.ReadLine() is string physical)
			{
				// 注释不参与拼接。即使不处理原指令，也必须消费它的续行，避免把参数当成服务指令。
				var line = physical.TrimStart();
				if(line is ['#' or ';', ..])
					continue;

				int index = line.Length;
				while(index > 0 && line[index - 1] == '\\')
					index--;

				if((line.Length - index) % 2 != 0)
				{
					pending ??= new StringBuilder();
					pending.Append(line, 0, line.Length - 1).Append(' ');
					continue;
				}

				yield return (pending?.Append(line).ToString() ?? line, pending != null);
				pending = null;
			}

			if(pending != null)
				throw Invalid("service", "continuation");
		}

		void ReadDirective(string name, string value, bool continued)
		{
			switch(name)
			{
				case "Type":
					type = value.Trim();
					break;
				case "WorkingDirectory":
					if(directory != null)
						throw Invalid("directory", name);

					directory = ApplicationPath.Normalize(value.Trim()) ?? throw Invalid("directory", name);
					break;
				case "ExecStart":
					if(command != null)
						throw Invalid("command", name);

					command = ParseCommand(value, name);
					break;
				case "KillSignal":
					// 仅省略指令时保留 null。空值、缺少等号和重复声明统一交给容器规划器拒绝。
					signal = signal == null ? value.Trim() : "";
					break;
				case "User":
					ReadIdentity(ref user, name, value);
					break;
				case "Group":
					ReadIdentity(ref group, name, value);
					break;
				case "DynamicUser":
					ReadIdentity(ref dynamicUser, name, value);
					break;
				case "Environment":
					if(invalidEnvironment == null && (continued || !TryReadEnvironment(value, environment)))
						invalidEnvironment = name;
					break;
				case "EnvironmentFile" or "PassEnvironment" or "UnsetEnvironment":
					invalidEnvironment ??= name;
					break;
			}
		}

		void ReadIdentity(ref string field, string name, string value)
		{
			value = value.Trim();
			if(field != null || value.Length == 0 || value.Contains(':'))
				invalidUser ??= name;
			else
				field = value;
		}
	}

	public static bool IsEnvironmentName(string name) => Regex.IsMatch(name, @"\A[A-Za-z_][A-Za-z0-9_]*\z");

	public static bool IsEnvironmentValue(string value) => value.Length == value.Trim().Length && !value.Any(char.IsControl);
	#endregion

	#region 私有方法
	private static bool TryReadEnvironment(string text, Dictionary<string, string> environment)
	{
		if(text.Length == 0)
		{
			environment.Clear();
			return true;
		}

		var index = 0;
		while(index < text.Length)
		{
			if(text[index] is ' ' or '\t')
			{
				index++;
				continue;
			}

			var assignment = ReadAssignment(text, ref index);
			var separator = assignment?.IndexOf('=') ?? -1;
			if(separator <= 0)
				return false;

			var name = assignment[..separator];
			var value = assignment[(separator + 1)..];
			if(!IsEnvironmentName(name) || !IsEnvironmentValue(value))
				return false;

			environment[name] = value;
		}

		return true;

		static string ReadAssignment(string text, ref int index)
		{
			var quote = text[index] is '\'' or '"' ? text[index++] : '\0';
			var result = new StringBuilder();

			while(index < text.Length)
			{
				var character = text[index++];
				if(quote == '\0' && character is ' ' or '\t')
					return result.ToString();

				if(character == quote && quote != '\0')
					return index < text.Length && text[index] is not (' ' or '\t') ? null : result.ToString();

				if(character == '\\')
				{
					if(index == text.Length || text[index] is not ('\\' or '\'' or '"'))
						return null;

					character = text[index++];
				}
				else if(character == '%')
				{
					if(index == text.Length || text[index++] != '%')
						return null;
				}
				else if(quote == '\0' && character is '\'' or '"')
					return null;

				result.Append(character);
			}

			return quote == '\0' ? result.ToString() : null;
		}
	}
	#endregion

	#region 嵌套类型
	/// <summary>主服务的解析结果，仅用于制包和规划，不随应用文档序列化。</summary>
	internal sealed class ServiceDefinition
	{
		public required string Directory { get; init; }
		public required string[] Command { get; init; }
		public string Type { get; init; }
		public string KillSignal { get; init; }
		public string User { get; init; }
		public string Group { get; init; }
		public required IReadOnlyDictionary<string, string> Environment { get; init; }
		public string InvalidUserDirective { get; init; }
		public string InvalidEnvironmentDirective { get; init; }

		public void Validate(ApplicationDocument document)
		{
			if(this.Directory != document.Directory)
				throw Invalid("directory", "WorkingDirectory");

			if(!this.Command.SequenceEqual(document.Command, StringComparer.Ordinal))
				throw Invalid("command", "ExecStart");
		}
	}
	#endregion
}
