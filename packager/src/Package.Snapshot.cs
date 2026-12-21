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
using System.Collections.Generic;

namespace Zongsoft.Tools.Packager;

partial class Package
{
	partial class EntryCollection
	{
		#region 嵌套类型
		/// <summary>在一次制包期间固定应用文档依赖的文件，供校验、载荷和摘要共用。</summary>
		internal sealed class Snapshot(EntryCollection entries) : IDisposable
		{
			#region 私有字段
			private readonly Dictionary<string, Entry> _originals = new(StringComparer.Ordinal);
			private readonly List<FileStream> _buffers = [];
			#endregion

			#region 公共方法
			public Entry Capture(Entry entry, bool executable)
			{
				// 生成的内存条目已有独立内容。以安装条目为单位处理同源文件的不同别名。
				if(entry.Source == null)
					return entry;

				var key = entry.Rooted ? "/" + entry.EntryName : entry.EntryName;
				if(_originals.ContainsKey(key))
					return entries._entries[key];

				using var input = entry.OpenRead();
				if(input.Length != entry.Size)
					throw ApplicationDocument.Invalid(entry.EntryName, "size");

				var open = entry.Size <= BindingDocument.MaximumLength ? ReadBytes(input, (int)entry.Size) : this.CopyFile(input);
				if(input.Position != entry.Size || input.Length != entry.Size)
					throw ApplicationDocument.Invalid(entry.EntryName, "size");

				var mode = executable ? GetExecutableMode(entry.Mode) : entry.Mode;
				_originals.Add(key, entry);
				return entries._entries[key] = new Entry(entry, mode, open);

				static Func<Stream> ReadBytes(Stream input, int size)
				{
					var bytes = new byte[size];
					input.ReadExactly(bytes);
					return () => new MemoryStream(bytes, false);
				}

				static UnixFileMode GetExecutableMode(UnixFileMode mode)
				{
					// 仅为可读该程序的用户增加执行权限，保留源文件及其他载荷的权限。
					if((mode & UnixFileMode.UserRead) != 0)
						mode |= UnixFileMode.UserExecute;
					if((mode & UnixFileMode.GroupRead) != 0)
						mode |= UnixFileMode.GroupExecute;
					if((mode & UnixFileMode.OtherRead) != 0)
						mode |= UnixFileMode.OtherExecute;

					return mode;
				}
			}

			public void Dispose()
			{
				foreach(var pair in _originals)
					entries._entries[pair.Key] = pair.Value;

				_originals.Clear();

				foreach(var buffer in _buffers)
					buffer.Dispose();

				_buffers.Clear();
			}
			#endregion

			#region 私有方法
			private Func<Stream> CopyFile(Stream input)
			{
				var options = new FileStreamOptions
				{
					Mode = FileMode.CreateNew,
					Access = FileAccess.Write,
					Share = FileShare.Read,
					Options = FileOptions.DeleteOnClose | FileOptions.SequentialScan,
				};

				if(!OperatingSystem.IsWindows())
					options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

				var path = Path.Combine(Path.GetTempPath(), "zongsoft-packager-" + Path.GetRandomFileName());
				var buffer = new FileStream(path, options);
				_buffers.Add(buffer);
				input.CopyTo(buffer);
				buffer.Flush();

				// 各次读取使用独立位置。Windows 要求读取句柄允许原句柄写入并在关闭时删除文件。
				return () => File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
			}
			#endregion
		}
		#endregion
	}
}
