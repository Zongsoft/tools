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
	private static string ReadTarArchitecture(Stream stream)
	{
		using var gzip = new GZipStream(stream, CompressionMode.Decompress, true);
		using var reader = new TarReader(gzip, true);

		while(reader.GetNextEntry() is { } entry)
		{
			if(entry is PaxGlobalExtendedAttributesTarEntry global)
				return global.GlobalExtendedAttributes.GetValueOrDefault("Architecture");

			if(entry.EntryType != TarEntryType.Directory || ApplicationPath.Normalize(entry.Name) is not ("." or "/" or ".root"))
				break;
		}

		return null;
	}

	private static void ReadTar(Stream stream, Descriptor result, Selection selection)
	{
		using var gzip = new GZipStream(stream, CompressionMode.Decompress, true);
		using var reader = new TarReader(gzip, true);

		while(reader.GetNextEntry() is { } entry)
		{
			if(entry is PaxGlobalExtendedAttributesTarEntry global && result.Format == "tar")
			{
				if(selection != null)
					continue;

				var root = result.InstallPath;
				var name = result.Name;
				result.Name = global.GlobalExtendedAttributes.GetValueOrDefault("PackageName");
				result.Architecture = global.GlobalExtendedAttributes.GetValueOrDefault("Architecture");
				result.Version = global.GlobalExtendedAttributes.GetValueOrDefault("Version");
				result.InstallPath = global.GlobalExtendedAttributes.GetValueOrDefault("InstallPath");

				// 已登记的安装路径和 Web 交接文件必须始终属于相同的安装根和包名。
				if(result.Entries.Count > 0 && result.InstallPath != root)
					throw InvalidPath("InstallPath");
				if(result.Entries.Count > 0 && result.Name != name)
					throw InvalidMetadata("PackageName");
			}
			else
			{
				var kind = entry.EntryType switch
				{
					TarEntryType.Directory => EntryKind.Directory,
					TarEntryType.RegularFile or TarEntryType.V7RegularFile => EntryKind.File,
					TarEntryType.SymbolicLink or TarEntryType.HardLink => EntryKind.Link,
					_ => EntryKind.Special,
				};

				Capture(result, selection, entry.Name, entry.DataStream, entry.Length, kind, entry.EntryType == TarEntryType.SymbolicLink ? entry.LinkName : null);
				if(selection?.Text != null)
					return;
			}
		}
	}
	#endregion
}
