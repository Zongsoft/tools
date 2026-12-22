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
using System.Collections.Generic;
using System.Runtime.InteropServices;

using Microsoft.Win32.SafeHandles;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Execution;

partial class DockerHost
{
	#region 嵌套类型
	private static partial class DataDirectory
	{
		#region 常量定义
		private const string MARKER = ".containerizer-owner";
		private const int ENOENT = 2;
		private const int AT_FDCWD = -100;
		private const int AT_REMOVEDIR = 0x200;
		private const int AT_SYMLINK_NOFOLLOW = 0x100;
		private const int AT_EMPTY_PATH = 0x1000;
		private const int O_CLOEXEC = 0x80000;
		private const int O_NONBLOCK = 0x800;
		private const uint STATX_TYPE = 0x1;
		private const uint STATX_INO = 0x100;
		private const uint STATX_BASIC_STATS = 0x7ff;
		private const ulong STATX_ATTR_MOUNT_ROOT = 0x2000;
		#endregion

		#region 静态字段
		private static readonly UTF8Encoding _encoding = new(false, true);
		#endregion

		#region 公共方法
		public static void Delete(string path, string name, Installation.OwnedDirectory record)
		{
			// O_NOFOLLOW 只保护末级分量，必须从根目录开始逐级打开。
			using var current = new SafeFileHandle(AT_FDCWD, false);
			var parent = Open(current, "/", true) ?? throw InvalidOwnership();

			try
			{
				foreach(var part in Path.GetDirectoryName(path).Split('/', StringSplitOptions.RemoveEmptyEntries))
				{
					var next = Open(parent, part, true);
					if(next == null)
						return;

					parent.Dispose();
					parent = next;
				}

				DeleteOwned(parent, Path.GetFileName(path), name, record);
			}
			finally
			{
				parent.Dispose();
			}
		}
		#endregion

		#region 私有方法
		private static void DeleteOwned(SafeFileHandle parent, string leaf, string name, Installation.OwnedDirectory record)
		{
			using var directory = Open(parent, leaf, true);
			if(directory == null)
				return;
			if(!record.Created)
				throw new ContainerizationException(9, Properties.Resources.DockerHost_22_Message);

			var identity = Inspect(directory, "");
			using var marker = Open(directory, MARKER, false);

			if(marker != null)
			{
				var owner = Inspect(marker, "");
				if(!owner.IsFile || string.IsNullOrEmpty(record.Token))
					throw InvalidOwnership();

				using var stream = new FileStream(marker, FileAccess.Read);
				using var reader = new StreamReader(stream);
				if(reader.ReadToEnd().Trim() != $"{name}/{record.Token}")
					throw InvalidOwnership();

				DeleteContents(directory, true);
				identity.Verify(parent, leaf);
				owner.Verify(directory, MARKER);
				Remove(directory, MARKER, false);
			}

			// 标记已删除的重试仅允许移除空目录。
			identity.Verify(parent, leaf);
			Remove(parent, leaf, true);
		}

		private static void DeleteContents(SafeFileHandle directory, bool root)
		{
			foreach(var name in Enumerate(directory))
			{
				if(root && name == MARKER)
					continue;

				var entry = Inspect(directory, name);
				if(entry.IsDirectory)
				{
					using var child = Open(directory, name, true) ?? throw InvalidOwnership();
					entry.Verify(child, "");
					DeleteContents(child, false);
					entry.Verify(directory, name);
				}

				// unlinkat 不解析末级符号链接。目录被替换为链接时 AT_REMOVEDIR 会失败。
				Remove(directory, name, entry.IsDirectory);
			}
		}

		private static SafeFileHandle Open(SafeFileHandle parent, string name, bool directory)
		{
			// Linux 的 O_NOFOLLOW 和 O_DIRECTORY 随架构变化。
			var flags = RuntimeInformation.ProcessArchitecture switch
			{
				Architecture.X64 => 0x20000 | (directory ? 0x10000 : O_NONBLOCK),
				Architecture.Arm64 => 0x8000 | (directory ? 0x4000 : O_NONBLOCK),
				_ => throw new PlatformNotSupportedException(),
			};

			int descriptor = OpenAt(parent, name, O_CLOEXEC | flags);
			if(descriptor >= 0)
				return new SafeFileHandle(descriptor, true);

			if(Marshal.GetLastPInvokeError() == ENOENT)
				return null;

			throw InvalidOwnership();
		}

		private static IEnumerable<string> Enumerate(SafeFileHandle directory)
		{
			using var handle = Open(directory, ".", true) ?? throw InvalidOwnership();
			var stream = OpenDirectory((int)handle.DangerousGetHandle());
			if(stream == 0)
				throw InvalidOwnership();

			// fdopendir 成功后由 closedir 关闭描述符。
			handle.SetHandleAsInvalid();

			try
			{
				for(var entry = ReadDirectory(stream); entry != 0; entry = ReadDirectory(stream))
				{
					var name = GetName(entry);
					if(name is not ("." or ".."))
						yield return name;
				}

				if(Marshal.GetLastPInvokeError() != 0)
					throw InvalidOwnership();
			}
			finally
			{
				CloseDirectory(stream);
			}

			static unsafe string GetName(nint entry)
			{
				// Linux x64 和 ARM64 的 dirent.d_name 紧随 ino、off、reclen 和 type。
				const int OFFSET = sizeof(ulong) + sizeof(long) + sizeof(ushort) + sizeof(byte);
				return _encoding.GetString(MemoryMarshal.CreateReadOnlySpanFromNullTerminated((byte*)entry + OFFSET));
			}
		}

		private static Status Inspect(SafeFileHandle directory, string name)
		{
			if(Stat(directory, name, AT_SYMLINK_NOFOLLOW | AT_EMPTY_PATH, STATX_BASIC_STATS, out var status) != 0 || !status.HasIdentity)
				throw InvalidOwnership();

			if(status.IsMount)
				throw new ContainerizationException(9, Properties.Resources.DockerHost_26_Message);

			return status;
		}

		private static void Remove(SafeFileHandle parent, string name, bool directory)
		{
			if(UnlinkAt(parent, name, directory ? AT_REMOVEDIR : 0) != 0)
				throw InvalidOwnership();
		}

		private static ContainerizationException InvalidOwnership() => new(9, Properties.Resources.DockerHost_23_Message);
		#endregion

		#region 本机方法
		[LibraryImport("libc", EntryPoint = "openat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
		private static partial int OpenAt(SafeFileHandle directory, string name, int flags);

		[LibraryImport("libc", EntryPoint = "unlinkat", StringMarshalling = StringMarshalling.Utf8)]
		private static partial int UnlinkAt(SafeFileHandle directory, string name, int flags);

		[LibraryImport("libc", EntryPoint = "statx", StringMarshalling = StringMarshalling.Utf8)]
		private static partial int Stat(SafeFileHandle directory, string name, int flags, uint mask, out Status status);

		[LibraryImport("libc", EntryPoint = "fdopendir")]
		private static partial nint OpenDirectory(int descriptor);

		[LibraryImport("libc", EntryPoint = "readdir", SetLastError = true)]
		private static partial nint ReadDirectory(nint stream);

		[LibraryImport("libc", EntryPoint = "closedir")]
		private static partial int CloseDirectory(nint stream);
		#endregion

		#region 嵌套类型
		// Linux statx 的固定布局在 x64 和 ARM64 上相同。
		[StructLayout(LayoutKind.Explicit, Size = 256)]
		private struct Status
		{
			[FieldOffset(0)] private uint _mask;
			[FieldOffset(8)] private ulong _attributes;
			[FieldOffset(28)] private ushort _mode;
			[FieldOffset(32)] private ulong _inode;
			[FieldOffset(136)] private ulong _device;

			public readonly bool HasIdentity => (_mask & (STATX_TYPE | STATX_INO)) == (STATX_TYPE | STATX_INO);
			public readonly bool IsMount => (_attributes & STATX_ATTR_MOUNT_ROOT) != 0;
			public readonly bool IsFile => (_mode & 0xf000) == 0x8000;
			public readonly bool IsDirectory => (_mode & 0xf000) == 0x4000;

			public readonly void Verify(SafeFileHandle directory, string name)
			{
				var current = Inspect(directory, name);
				if(current._inode != _inode || current._device != _device)
					throw InvalidOwnership();
			}
		}
		#endregion
	}
	#endregion
}
