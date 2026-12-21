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
using System.Threading;
using System.Collections.Generic;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

partial class PackageReader
{
	#region 私有方法
	private static FileStream Open(string path)
	{
		try
		{
			return File.OpenRead(path);
		}
		catch(Exception exception) when(exception is IOException or UnauthorizedAccessException)
		{
			throw Changed(path, exception);
		}
	}

	private static void Verify(Descriptor selected, string hash, string scriptHash)
	{
		if(selected.Hash != hash)
			throw Changed(selected.Path);
		if(selected.ScriptHash != scriptHash)
			throw Changed(selected.Script);
	}

	private static ContainerizationException Changed(string path, Exception exception = null) =>
		new(2, string.Format(Properties.Resources.PackageReader_Changed_Message, path), exception);
	#endregion

	#region 嵌套类型
	/// <summary>在一次规划或制作中固定每个安装包及其配套脚本。</summary>
	internal sealed class Snapshots(string workspace = null, CancellationToken cancellation = default)
	{
		private readonly Dictionary<string, Descriptor> _packages = new(StringComparer.Ordinal);

		public Descriptor Get(ContainerManifest.Component component)
		{
			cancellation.ThrowIfCancellationRequested();
			var selected = component.ReadPackage();

			if(workspace == null)
			{
				Verify(selected, Hash(selected.Path), selected.Script == null ? null : Hash(selected.Script));
				return selected;
			}

			// 每个应用都使用独立的构建上下文。同一路径只从原件复制一次。
			ContainerManifest.ValidateIdentity(component.Name);
			var directory = Path.Combine(workspace, component.Name.ToLowerInvariant(), "input");
			Files.CreatePrivateDirectory(directory);

			var snapshot = _packages.GetValueOrDefault(selected.Path);
			if(snapshot != null)
				Verify(selected, snapshot.Hash, snapshot.ScriptHash);

			var source = snapshot ?? selected;
			var archive = Copy(source.Path);

			if(source.Script != null)
				Copy(source.Script);

			if(snapshot == null)
			{
				snapshot = Read(archive, selected);
				_packages.Add(selected.Path, snapshot);
			}

			return snapshot;

			string Copy(string source)
			{
				var target = Path.Combine(directory, Path.GetFileName(source));
				using var input = Open(source);
				using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
				input.CopyTo(output);
				cancellation.ThrowIfCancellationRequested();
				return target;
			}

			static string Hash(string path)
			{
				using var stream = Open(path);
				return Files.Hash(stream);
			}
		}
	}
	#endregion
}
