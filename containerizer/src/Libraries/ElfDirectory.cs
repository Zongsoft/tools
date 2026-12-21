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
using System.Threading;
using System.Formats.Tar;
using System.Collections.Generic;

namespace Zongsoft.Tools.Containerizer;

/// <summary>在包或导出文件系统的虚拟根目录中查找 ELF 文件，绝不跟随制作机上的链接。</summary>
internal sealed class ElfDirectory
{
	#region 成员字段
	private readonly Dictionary<string, ElfFile> _files = new(StringComparer.Ordinal);
	private readonly Dictionary<string, ApplicationCommand.Interpreter> _scripts = new(StringComparer.Ordinal);
	private readonly Dictionary<string, string> _links = new(StringComparer.Ordinal);
	#endregion

	#region 公共方法
	public static ElfDirectory Read(string archive, CancellationToken cancellation)
	{
		using var stream = File.OpenRead(archive);
		using var reader = new TarReader(stream);
		var directory = new ElfDirectory();

		while(reader.GetNextEntry() is { } entry)
		{
			cancellation.ThrowIfCancellationRequested();
			var path = Normalize("/", entry.Name);

			switch(entry.EntryType)
			{
				case TarEntryType.SymbolicLink:
					directory.Link(path, entry.LinkName);
					break;
				case TarEntryType.HardLink:
					directory.Link(path, Normalize("/", entry.LinkName));
					break;
				case TarEntryType.RegularFile:
				case TarEntryType.V7RegularFile:
					directory.Capture(path, entry.DataStream, entry.Length);
					break;
			}
		}

		return directory;
	}

	public long Capture(string path, Stream stream, long length)
	{
		if(length < 4)
			return 0;

		Span<byte> header = stackalloc byte[4];
		stream.ReadExactly(header);

		if(header.SequenceEqual("\u007fELF"u8))
		{
			_files[path] = ElfFile.Read(stream, length, header);
			return length;
		}

		// RPM 载荷共用顺序流，读取首行也必须向调用方报告准确的消耗量。
		if(ApplicationCommand.ReadInterpreter(stream, length, header, out var consumed) is { } interpreter)
			_scripts[path] = interpreter;

		return consumed;
	}

	public void Link(string path, string target) => _links[path] = Normalize(Parent(path), target);
	public ApplicationCommand.Interpreter GetInterpreter(string path) => path == null ? null : _scripts.GetValueOrDefault(path);
	public ElfFile Get(string path) => path == null ? null : _files.GetValueOrDefault(path);
	public string Find(string directory, string name)
	{
		var path = this.Resolve(directory, name);
		return path != null && _files.ContainsKey(path) ? path : null;
	}

	// 入口脚本和其他普通文件也可能通过包内符号链接启动。
	public string Resolve(string directory, string name)
	{
		var path = Normalize(directory, name);

		for(int depth = 0; depth < 40 && path.Length <= 4096; depth++)
		{
			if(_links.Count == 0 || _files.ContainsKey(path))
				return path;

			int end = 0;
			while(end < path.Length)
			{
				end = path.IndexOf('/', end + 1);
				if(end < 0)
					end = path.Length;

				if(_links.TryGetValue(path[..end], out var target))
				{
					path = target + path[end..];
					break;
				}

				if(end == path.Length)
					return path;
			}
		}

		return null;
	}

	public string Search(IEnumerable<string> directories, string name, bool allowPattern = false)
	{
		foreach(var directory in directories)
		{
			if(allowPattern && name.EndsWith('*'))
			{
				var prefix = name[..^1];

				foreach(var path in _files.Keys.Concat(_links.Keys))
				{
					var candidate = Path.GetFileName(path);
					if(candidate.StartsWith(prefix, StringComparison.Ordinal) && candidate.Length > prefix.Length &&
						candidate[prefix.Length..].All(char.IsAsciiDigit) && this.Find(directory, candidate) is { } match)
						return match;
				}
			}
			else if(this.Find(directory, name) is { } path)
				return path;
		}

		return null;
	}

	public static string Parent(string path) => path[..path.LastIndexOf('/')];
	public static string Normalize(string directory, string name) => ApplicationPath.Resolve(directory, name);
	#endregion
}
