using System;
using System.IO;
using System.Text;
using System.Buffers.Binary;
using System.Formats.Tar;
using System.Collections.Generic;

namespace Zongsoft.Tools.Containerizer.Tests;

internal static class ElfFixtures
{
	public static byte[] CreateAppHost(string assembly, bool bundled = false)
	{
		var data = Create();
		data[68] |= 2; // apphost 绑定位于可写的 PT_LOAD 段。
		Convert.FromHexString("8B1202B96A612038727B930214D7A03213F5B9E6EFAE3318EE3B2DCE24B36AAE").CopyTo(data, 520);
		Encoding.UTF8.GetBytes(assembly, data.AsSpan(1024));

		if(bundled)
			BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(512), 2800);

		return data;
	}

	// 构造只含程序头的 ELF64。动态表中的指针为虚拟地址，不能直接当成文件偏移。
	public static byte[] Create(string needed = null, string path = null, string requires = null, string provides = null,
		string loader = null, bool arm = false, bool pie = false, bool rpath = false)
	{
		const int ADDRESS = 0x400000;
		var data = new byte[3072];
		using var stream = new MemoryStream(data);
		using var writer = new BinaryWriter(stream);
		writer.Write("\u007fELF"u8);
		writer.Write(new byte[] { 2, 1, 1 });
		stream.Position = 16;
		writer.Write((ushort)(pie || provides != null ? 3 : 2));
		writer.Write((ushort)(arm ? 183 : 62));
		writer.Write(1);
		writer.Write((long)ADDRESS + 512);
		writer.Write(64L);
		stream.Position = 52;
		writer.Write((ushort)64);
		writer.Write((ushort)56);
		bool dynamic = pie || needed != null || provides != null;
		writer.Write((ushort)(1 + (dynamic ? 1 : 0) + (loader != null ? 1 : 0)));
		stream.Position = 64;
		Segment(1, 0, data.Length);

		if(dynamic)
			Segment(2, 512, 256);

		if(loader != null)
		{
			Segment(3, 320, loader.Length + 1);
			stream.Position = 320;
			writer.Write(Encoding.ASCII.GetBytes(loader));
		}

		if(!dynamic)
			return data;

		int cursor = 1;
		stream.Position = 512;
		Tag(5, ADDRESS + 1024);
		Tag(10, 1024);

		if(needed != null)
			Tag(1, Text(needed));
		if(path != null)
			Tag(rpath ? 15 : 29, Text(path));

		if(requires != null)
		{
			Tag(0x6ffffffe, ADDRESS + 2048);
			Tag(0x6fffffff, 1);
			stream.Position = 2048;
			writer.Write((ushort)1);
			writer.Write((ushort)1);
			writer.Write(Text(needed));
			writer.Write(16);
			stream.Position = 2072;
			writer.Write(Text(requires));
		}
		else if(provides != null)
		{
			Tag(0x6ffffffc, ADDRESS + 2048);
			Tag(0x6ffffffd, 1);
			stream.Position = 2060;
			writer.Write(20);
			stream.Position = 2068;
			writer.Write(Text(provides));
		}

		return data;

		void Segment(int type, int offset, int size)
		{
			writer.Write(type);
			writer.Write(5);
			writer.Write((long)offset);
			writer.Write((long)ADDRESS + offset);
			writer.Write(0L);
			writer.Write((long)size);
			writer.Write((long)size);
			writer.Write(8L);
		}

		void Tag(long tag, long value)
		{
			writer.Write(tag);
			writer.Write(value);
		}

		int Text(string value)
		{
			int start = cursor;
			cursor += Encoding.ASCII.GetBytes(value, data.AsSpan(1024 + cursor)) + 1;
			return start;
		}
	}

	public static void Export(string filename, Dictionary<string, byte[]> files, Dictionary<string, string> links = null)
	{
		using var stream = File.Create(filename);
		using var writer = new TarWriter(stream);

		foreach(var (name, data) in files)
		{
			using var content = new MemoryStream(data);
			writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = content });
		}

		if(links != null)
		{
			foreach(var (name, target) in links)
				writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, name) { LinkName = target });
		}
	}
}
