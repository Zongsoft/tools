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
using System.Buffers.Binary;

#if PACKAGER
using Zongsoft.Tools.Packager;
#else
using Zongsoft.Tools.Containerizer;
#endif

namespace Zongsoft.Tools;

partial class DotnetEntry
{
	#region 嵌套类型
	/// <summary>Linux apphost 内嵌的主程序集绑定。单文件发布的程序集由宿主从包内加载。</summary>
	internal sealed record AppHost(string Assembly, bool IsBundle)
	{
		#region 常量定义
		public const int MaximumLength = 1024 * 1024;
		private const int PATH_SIZE = 1025;
		#endregion

		#region 静态字段
		private static readonly byte[] _signature = Convert.FromHexString("8B1202B96A612038727B930214D7A03213F5B9E6EFAE3318EE3B2DCE24B36AAE");
		#endregion

		#region 公共方法
		public string GetAssemblyPath(string program)
		{
			if(this.IsBundle)
				return null;

			if(string.IsNullOrEmpty(this.Assembly) || this.Assembly.StartsWith('/'))
				throw ApplicationDocument.Invalid("apphost", program);

			return ApplicationPath.Normalize(program[..(program.LastIndexOf('/') + 1)] + this.Assembly) ??
				throw ApplicationDocument.Invalid("apphost", program);
		}

		public static AppHost Read(Stream stream, int size, long length)
		{
			if(size < PATH_SIZE)
				return null;

			var buffer = ArrayPool<byte>.Shared.Rent(size);

			try
			{
				var bytes = buffer.AsSpan(0, size);
				stream.ReadExactly(bytes);

				// .NET 宿主将 bundle 头的文件偏移存放在固定签名前。普通发布的偏移为零。
				int marker = bytes.IndexOf(_signature);
				if(marker < sizeof(long))
					return null;

				long offset = BinaryPrimitives.ReadInt64LittleEndian(bytes[(marker - sizeof(long))..]);
				if(offset != 0)
					return new(null, offset > 0 && offset < length);

				return new(ReadAssembly(bytes), false);
			}
			finally
			{
				ArrayPool<byte>.Shared.Return(buffer);
			}

			static string ReadAssembly(ReadOnlySpan<byte> bytes)
			{
				// HostWriter 填写以零补齐的 1024 字节 UTF-8 路径及终止符。宿主文件允许改名。
				while(bytes.Length >= PATH_SIZE)
				{
					int start = bytes.IndexOfAnyExcept((byte)0);
					if(start < 0 || bytes.Length - start < PATH_SIZE)
						break;

					bytes = bytes[start..];
					int end = bytes.IndexOf((byte)0);
					if(end < 0)
						break;

					if(end is > 4 and < PATH_SIZE && bytes[end - 4] == '.' && !bytes[end..PATH_SIZE].ContainsAnyExcept((byte)0))
					{
						var name = Encoding.UTF8.GetString(bytes[..end]);
						if(name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && !name.Contains('\uFFFD'))
							return name;
					}

					bytes = bytes[(end + 1)..];
				}

				return null;
			}
		}
		#endregion
	}
	#endregion
}
