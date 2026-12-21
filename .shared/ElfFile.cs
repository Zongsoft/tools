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
using System.Text;
using System.Buffers;
using System.Collections.Generic;

namespace Zongsoft.Tools;

/// <summary>只读 ELF64 小端程序头和动态段，不依赖节名、宿主机工具或可执行权限。</summary>
internal sealed class ElfFile
{
	#region 公共属性
	public string Architecture { get; private set; }
	public string Interpreter { get; private set; }
	public string RunPath { get; private set; }
	public string RPath { get; private set; }
	public List<string> Needed { get; } = [];
	public Dictionary<string, HashSet<string>> Requires { get; } = new(StringComparer.Ordinal);
	public HashSet<string> Provides { get; } = new(StringComparer.Ordinal);
	public DotnetEntry.AppHost AppHost { get; private set; }
	public bool HasEntryPoint { get; private set; }
	public bool IsStatic => this.Interpreter == null && this.Needed.Count == 0;
	#endregion

	#region 公共方法
	public static ElfFile Read(Stream input, long length, ReadOnlySpan<byte> magic)
	{
		//压缩包内的文件不能回退。大文件临时落盘，仅保留解析出的字符串，不按包内声明分配大块内存。
		using var buffer = input.CanSeek ? null : Buffer(input, length, magic);
		var stream = buffer ?? input;

		try
		{
			return Parse(stream, length);
		}
		catch(Exception exception) when(exception is EndOfStreamException or InvalidDataException or OverflowException or DecoderFallbackException)
		{
			//包中可能包含其他目标平台的工具。只在该文件实际参与加载时报告格式错误。
			return new();
		}

		static Stream Buffer(Stream input, long length, ReadOnlySpan<byte> magic)
		{
			var options = new FileStreamOptions
			{
				Mode = FileMode.CreateNew,
				Access = FileAccess.ReadWrite,
				Share = FileShare.None,
				Options = FileOptions.DeleteOnClose,
			};

			if(!OperatingSystem.IsWindows())
				options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

			Stream stream = length <= 4 * 1024 * 1024 ? new MemoryStream((int)length) : new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), options);
			var bytes = ArrayPool<byte>.Shared.Rent(65536);

			try
			{
				stream.Write(magic);
				for(long remaining = length - magic.Length; remaining > 0;)
				{
					int size = (int)Math.Min(bytes.Length, remaining);
					input.ReadExactly(bytes, 0, size);
					stream.Write(bytes, 0, size);
					remaining -= size;
				}

				stream.Position = magic.Length;
				return stream;
			}
			catch
			{
				stream.Dispose();
				throw;
			}
			finally
			{
				ArrayPool<byte>.Shared.Return(bytes);
			}
		}
	}
	#endregion

	#region 私有方法
	private static ElfFile Parse(Stream stream, long length)
	{
		using var reader = new BinaryReader(stream, Encoding.UTF8, true);
		var origin = stream.Position - 4;

		if(length < 64 || reader.ReadByte() != 2 || reader.ReadByte() != 1 || reader.ReadByte() != 1)
			throw new InvalidDataException();

		Seek(16, 48);
		if(reader.ReadUInt16() is not (2 or 3))
			throw new InvalidDataException();

		var file = new ElfFile
		{
			Architecture = reader.ReadUInt16() switch
			{
				62 => "x64",
				183 => "arm64",
				_ => throw new InvalidDataException(),
			},
		};

		Seek(24, 16);
		var entry = reader.ReadInt64();
		var offset = reader.ReadInt64();

		Seek(54, 4);
		var size = reader.ReadUInt16();
		var count = reader.ReadUInt16();

		if(size != 56 || count is 0 or > 4096)
			throw new InvalidDataException();

		List<(long Address, long Offset, long Length)> loads = [];
		long dynamicOffset = 0, dynamicSize = 0;
		int remaining = DotnetEntry.AppHost.MaximumLength;

		for(int i = 0; i < count; i++)
		{
			Seek(checked(offset + i * size), size);
			var type = reader.ReadUInt32();
			var flags = reader.ReadUInt32();

			var start = reader.ReadInt64();
			var address = reader.ReadInt64();

			reader.ReadUInt64();
			var bytes = reader.ReadInt64();
			Seek(start, bytes);

			switch(type)
			{
				case 1: // PT_LOAD，程序入口必须落在可执行段的文件内容内。
					if((flags & 1) != 0 && entry > 0 && address >= 0 && entry >= address && entry - address < bytes)
						file.HasEntryPoint = true;

					// apphost 绑定保存在可写加载段内，不依赖 ELF 节表或固定文件偏移。
					if(entry > 0 && (flags & 2) != 0 && file.AppHost == null && remaining > 0)
					{
						int limit = (int)Math.Min(bytes, remaining);
						file.AppHost = DotnetEntry.AppHost.Read(stream, limit, length);
						remaining -= limit;
					}

					loads.Add((address, start, bytes));
					break;
				case 2: // PT_DYNAMIC
					dynamicOffset = start;
					dynamicSize = bytes;
					break;
				case 3: // PT_INTERP
					file.Interpreter = ReadString(start, bytes);
					break;
			}
		}

		if(loads.Count == 0 || dynamicSize > 65536 * 16 || dynamicSize % 16 != 0)
			throw new InvalidDataException();

		var tags = new Dictionary<long, long>();
		var needed = new List<long>();
		Seek(dynamicOffset, dynamicSize);

		for(long position = 0; position < dynamicSize; position += 16)
		{
			var tag = reader.ReadInt64();
			var value = reader.ReadInt64();

			if(tag == 0)
				break;

			if(tag == 1)
				needed.Add(value);
			else
				tags[tag] = value;
		}

		// 静态 PIE 可以带 PT_DYNAMIC，因此不能仅凭 ET_DYN 或动态段判定外部依赖。
		int budget = 1024 * 1024;
		long strings = 0, stringLength = tags.GetValueOrDefault(10);

		if(stringLength < 0 || stringLength > length)
			throw new InvalidDataException();

		if(tags.TryGetValue(5, out var table))
			strings = Map(table, stringLength);
		else if(stringLength > 0)
			throw new InvalidDataException();

		foreach(var index in needed)
			file.Needed.Add(Name(index));

		if(tags.TryGetValue(15, out var rpath))
			file.RPath = Name(rpath);
		if(tags.TryGetValue(29, out var runpath))
			file.RunPath = Name(runpath);

		ReadVersions(false);
		ReadVersions(true);
		return file;

		void Seek(long position, long bytes)
		{
			if(position < 0 || bytes < 0 || position > length - bytes)
				throw new InvalidDataException();

			stream.Position = checked(origin + position);
		}

		long Map(long address, long bytes)
		{
			foreach(var load in loads)
			{
				long displacement = checked(address - load.Address);
				if(displacement >= 0 && displacement <= load.Length - bytes)
					return checked(load.Offset + displacement);
			}

			throw new InvalidDataException();
		}

		string Name(long index)
		{
			if(index < 0 || index >= stringLength || (budget -= 16) < 0)
				throw new InvalidDataException();

			var value = ReadString(checked(strings + index), stringLength - index);
			budget -= value.Length;
			return value;
		}

		string ReadString(long start, long available)
		{
			int limit = (int)Math.Min(available, 4096);
			Seek(start, limit);

			Span<byte> data = stackalloc byte[limit];
			stream.ReadExactly(data);
			int end = data.IndexOf((byte)0);

			if(end < 0)
				throw new InvalidDataException();

			return new UTF8Encoding(false, true).GetString(data[..end]);
		}

		void ReadVersions(bool definitions)
		{
			// DT_VERDEF / DT_VERNEED 的链表使用相对于当前记录的偏移。
			if(!tags.TryGetValue(definitions ? 0x6ffffffc : 0x6ffffffe, out var address))
				return;

			var total = tags.GetValueOrDefault(definitions ? 0x6ffffffd : 0x6fffffff);
			if(total is <= 0 or > 8192)
				throw new InvalidDataException();

			for(int i = 0; i < total; i++)
			{
				int bytes = definitions ? 20 : 16;
				var current = Map(address, bytes);

				Seek(current, bytes);
				reader.ReadUInt16();

				int entries = reader.ReadUInt16();
				var library = reader.ReadUInt32();

				if(definitions)
					reader.ReadUInt32();

				var auxiliary = checked(address + reader.ReadUInt32());
				var next = reader.ReadUInt32();

				if(definitions)
				{
					Seek(Map(auxiliary, 8), 8);
					file.Provides.Add(Name(reader.ReadUInt32()));
				}
				else
				{
					var key = Name(library);
					if(!file.Requires.TryGetValue(key, out var versions))
						file.Requires.Add(key, versions = new(StringComparer.Ordinal));

					for(int j = 0; j < entries; j++)
					{
						Seek(Map(auxiliary, 16), 16);
						reader.ReadUInt32();

						var flags = reader.ReadUInt16();
						reader.ReadUInt16();

						var index = reader.ReadUInt32();
						var step = reader.ReadUInt32();

						if((budget -= 8) < 0)
							throw new InvalidDataException();

						if((flags & 2) == 0)
							versions.Add(Name(index));

						if(step == 0 && j + 1 < entries)
							throw new InvalidDataException();

						auxiliary = checked(auxiliary + step);
					}
				}

				if(next == 0 && i + 1 < total)
					throw new InvalidDataException();

				address = checked(address + next);
			}
		}
	}
	#endregion
}
