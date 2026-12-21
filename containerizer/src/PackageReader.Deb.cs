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
using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Buffers.Binary;
using System.Collections.Generic;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

partial class PackageReader
{
	#region 私有方法
	private static string ReadDebHeader(FileStream stream, Descriptor result = null)
	{
		var magic = new byte[8];
		stream.ReadExactly(magic);

		if(Encoding.ASCII.GetString(magic) != "!<arch>\n")
			throw new ContainerizationException(2, Properties.Resources.PackageReader_8_Message);

		string control = null;
		var payloads = new List<long>();
		var header = new byte[60];

		while(stream.Position < stream.Length)
		{
			stream.ReadExactly(header);

			if(header[58] != '`' ||
				header[59] != '\n' ||
				!long.TryParse(Encoding.ASCII.GetString(header, 48, 10).Trim(), out var length) ||
				length < 0 ||
				length > stream.Length - stream.Position)
				throw new ContainerizationException(2, Properties.Resources.PackageReader_9_Message);

			var name = Encoding.ASCII.GetString(header, 0, 16).Trim().TrimEnd('/');
			var next = stream.Position + length + (length & 1);

			if(name == "control.tar.gz")
			{
				control = control == null ? ReadControl(stream) : throw new ContainerizationException(2, Properties.Resources.PackageReader_11_Message);
				if(result == null)
					break;
			}
			else if(name == "data.tar.gz")
				payloads.Add(stream.Position);
			else if(name.StartsWith("control.tar", StringComparison.Ordinal) || result != null && name.StartsWith("data.tar", StringComparison.Ordinal))
				throw new ContainerizationException(2, Properties.Resources.PackageReader_10_Message);

			stream.Position = next;
		}

		if(control == null)
			throw new ContainerizationException(2, Properties.Resources.PackageReader_11_Message);

		var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach(var line in control.Split('\n'))
		{
			var separator = line.IndexOf(':');
			if(separator < 0 || char.IsWhiteSpace(line[0]))
				continue;

			var name = line[..separator];
			if(result == null && !name.Equals("Architecture", StringComparison.OrdinalIgnoreCase))
				continue;

			if(!fields.TryAdd(name, line[(separator + 1)..].Trim()))
				throw new ContainerizationException(2, Properties.Resources.PackageReader_11_Message);
		}

		if(result != null)
		{
			result.Name = fields.GetValueOrDefault("Package");
			result.Version = fields.GetValueOrDefault("Version");
			result.InstallPath = fields.GetValueOrDefault("InstallPath");
			result.Payloads = payloads;
		}

		return fields.GetValueOrDefault("Architecture");

		// 控制归档不属于安装载荷，不能向应用提供服务、启动文档或其他文件。
		static string ReadControl(Stream input)
		{
			using var gzip = new GZipStream(input, CompressionMode.Decompress, true);
			using var reader = new TarReader(gzip, true);
			string text = null;

			while(reader.GetNextEntry() is { } entry)
			{
				if(ApplicationPath.Normalize(entry.Name) != "control")
					continue;

				if(text != null || entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) ||
					entry.Length is <= 0 or > BindingDocument.MaximumLength || entry.DataStream == null)
					throw new ContainerizationException(2, Properties.Resources.PackageReader_11_Message);

				var data = new byte[(int)entry.Length];
				entry.DataStream.ReadExactly(data);

				try
				{
					text = new UTF8Encoding(false, true).GetString(data);
				}
				catch(DecoderFallbackException exception)
				{
					throw new ContainerizationException(2, Properties.Resources.PackageReader_11_Message, exception);
				}
			}

			return text ?? throw new ContainerizationException(2, Properties.Resources.PackageReader_11_Message);
		}
	}
	#endregion
}
