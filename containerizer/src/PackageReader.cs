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

internal static partial class PackageReader
{
	#region 公共方法
	public static Candidate Select(string path, string name, string format, string architecture)
	{
		if(File.Exists(path))
			return SelectFile(path);

		if(!Directory.Exists(path))
			throw new ContainerizationException(2, string.Format(Properties.Resources.PackageReader_2_Message, path));

		string[] directories = [path, Path.Combine(path, ".packages")];
		string[] extensions = format == null ? [".deb", ".rpm"] : [$".{format}"];

		foreach(var directory in directories)
		{
			if(!Directory.Exists(directory))
				continue;

			foreach(var group in new[] { extensions, new[] { ".tar.gz" } })
			{
				var candidates = group.SelectMany(extension => Directory.EnumerateFiles(directory, $"*{extension}"))
					.Where(file => Path.GetFileName(file).StartsWith(name, StringComparison.OrdinalIgnoreCase))
					.Where(file => !file.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) ||
						!MigrationInput.IsArchiveName(file) && File.Exists($"{file[..^7]}.sh"))
					.Where(file => ReadArchitecture(file) == architecture)
					.Order(StringComparer.Ordinal).ToArray();

				if(candidates.Length > 0)
					return SelectFile(ComponentSelector.Choose(candidates)[0]);
			}
		}

		throw new ContainerizationException(2, string.Format(Properties.Resources.PackageReader_3_Message, path));

		// 预筛选仅读取包头。选定后与直接指定文件一样重新读取并核对架构。
		Candidate SelectFile(string file)
		{
			var package = Read(file);
			if(package.Architecture != architecture)
				throw new ContainerizationException(2, string.Format(Properties.Resources.PackageReader_1_Message, file));

			return new(file, package);
		}
	}

	public static Descriptor Read(string path) => Read(path, null);
	public static void Extract(Descriptor package, IReadOnlyDictionary<string, string> extraction) => ReadPayload(package, new() { Files = extraction });
	#endregion

	#region 私有方法
	private static string ReadArchitecture(string path)
	{
		using var stream = Open(path);
		var architecture = path.EndsWith(".deb", StringComparison.OrdinalIgnoreCase) ? ReadDebHeader(stream) :
			path.EndsWith(".rpm", StringComparison.OrdinalIgnoreCase) ? ReadRpmHeader(stream) : ReadTarArchitecture(stream);

		if(string.IsNullOrWhiteSpace(architecture))
			throw new ContainerizationException(2, string.Format(Properties.Resources.PackageReader_7_Message, path));

		return NormalizeArchitecture(architecture);
	}

	private static string NormalizeArchitecture(string architecture) => architecture switch
	{
		"amd64" or "x86_64" or "x64" => "x64",
		"aarch64" or "arm64" => "arm64",
		_ => null,
	};

	private static Descriptor Read(string path, Descriptor selected)
	{
		if(!File.Exists(path))
			throw new ContainerizationException(2, string.Format(Properties.Resources.PackageReader_4_Message, path));

		var script = path.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) ? $"{path[..^7]}.sh" : null;
		if(script != null && !File.Exists(script))
			throw new ContainerizationException(2, string.Format(Properties.Resources.PackageReader_5_Message, path[..^7]));

		using var stream = File.OpenRead(path);
		var result = new Descriptor
		{
			Path = path,
			Script = script,
			Hash = Files.Hash(stream),
			ScriptHash = script == null ? null : Files.Hash(script),
		};

		if(selected != null)
			Verify(selected, result.Hash, result.ScriptHash);

		ReadHeaders();
		ReadPayload(stream, result);
		ContainerManifest.ValidateIdentity(result.Name);
		ContainerManifest.ParseVersionNumber(result.Version);
		result.Architecture = NormalizeArchitecture(result.Architecture) ??
			throw new ContainerizationException(2, string.Format(Properties.Resources.PackageReader_7_Message, path));

		if(string.IsNullOrEmpty(result.InstallPath) || !result.InstallPath.StartsWith('/'))
			throw InvalidPath("InstallPath");

		var root = result.InstallPath.TrimEnd('/') + "/";
		var migration = root + ".migration/";

		foreach(var entry in result.Entries)
		{
			var target = entry.Key;
			if(entry.Value is EntryKind.File or EntryKind.Link && IsEmbeddedMigration(target, migration))
				throw new ContainerizationException(2, string.Format(Properties.Resources.PackageReader_EmbeddedMigration_Message, path, target));

			if(result.HasNonDirectoryParent(target))
				throw InvalidPath(target);
		}

		if(result.Bindings == null)
			throw new ContainerizationException(2, string.Format(Properties.Resources.BindingsInvalid_Message, root + BindingDocument.FileName, "missing"));

		if(result.Application != null)
		{
			// 主服务可能先于 .application 出现。仅在需要时从同一文件流回读指定条目，不缓存所有辅助服务。
			var service = root + result.Application.Service;
			if(!result.Metadata.ContainsKey(service) && result.Entries.ContainsKey(service))
				result.Metadata.Add(service, ReadPayload(stream, result, new() { Path = service }));
		}

		result.Web = WebPackage.Read(result);

		return result;

		void ReadHeaders()
		{
			stream.Position = 0;

			if(script != null)
			{
				result.Format = "tar";
				result.Payloads = [0];
				return;
			}

			if(path.EndsWith(".deb", StringComparison.OrdinalIgnoreCase))
			{
				result.Format = "deb";
				result.Architecture = ReadDebHeader(stream, result);
				return;
			}

			if(path.EndsWith(".rpm", StringComparison.OrdinalIgnoreCase))
			{
				result.Format = "rpm";
				result.Architecture = ReadRpmHeader(stream, result);
				return;
			}

			throw new ContainerizationException(2, Properties.Resources.PackageReader_6_Message);
		}
	}

	private static string ReadPayload(Descriptor package, Selection selection)
	{
		// 重新打开文件时先确认载荷偏移及路径索引仍属于同一份安装包。
		using var stream = Open(package.Path);
		if(Files.Hash(stream) != package.Hash)
			throw Changed(package.Path);

		return ReadPayload(stream, package, selection);
	}

	private static string ReadPayload(Stream stream, Descriptor result, Selection selection = null)
	{
		foreach(var position in result.Payloads)
		{
			stream.Position = position;
			if(result.Format == "rpm")
				ReadRpm(stream, result, selection);
			else
				ReadTar(stream, result, selection);

			if(selection?.Text != null)
				return selection.Text;
		}

		return selection?.Path == null ? null : throw InvalidMetadata(selection.Path);
	}

	private static ContainerizationException InvalidPath(string path, Exception exception = null) =>
		new(2, string.Format(Properties.Resources.PackageReader_InvalidPath_Message, path), exception);

	private static ContainerizationException InvalidMetadata(string path, Exception exception = null) =>
		new(2, string.Format(Properties.Resources.PackageReader_InvalidMetadata_Message, path), exception);

	private static bool IsEmbeddedMigration(string path, string directory)
	{
		if(!path.StartsWith(directory, StringComparison.Ordinal))
			return false;

		var name = path.AsSpan(directory.Length);
		return !name.Contains('/') && name.Contains("(migrate)@", StringComparison.Ordinal) &&
			(name.EndsWith(".tar.gz", StringComparison.Ordinal) || name.EndsWith(".sh", StringComparison.Ordinal));
	}

	private static long Capture(Descriptor result, Selection selection, string name, Stream stream, long length, EntryKind kind, string target)
	{
		name = ApplicationPath.Normalize(name) ?? throw InvalidPath(name);
		if(name is "." or "/" || result.Format == "tar" && name == ".root")
			return kind == EntryKind.Directory ? 0 : throw InvalidPath(name);

		if(result.InstallPath == null)
			throw InvalidPath("InstallPath");

		var root = result.InstallPath.TrimEnd('/') + "/";
		var path = result.Format == "tar" && !name.StartsWith('/') ?
			name.StartsWith(".root/", StringComparison.Ordinal) ? name[5..] : root + name : "/" + name.TrimStart('/');

		// 回读时只处理选中的 Web 资源、主服务或入口框架配置，复用已有的安装路径索引。
		if(selection?.Files != null)
		{
			if(!selection.Files.TryGetValue(path, out var destination))
				return 0;

			if(kind != EntryKind.File || length is < 0 or > 16 * 1024 * 1024)
				throw WebPackage.CreateException(result.Name, path);

			File.WriteAllBytes(destination, ReadData());
			if(!OperatingSystem.IsWindows())
				File.SetUnixFileMode(destination, UnixFileMode.UserRead | UnixFileMode.UserWrite);

			return length;
		}

		if(selection != null)
		{
			if(path != selection.Path)
				return 0;
		}
		else if(!result.Entries.TryAdd(path, kind) && (kind != EntryKind.Directory || result.IsNonDirectory(path)))
			throw InvalidPath(path);

		var relative = path.StartsWith(root, StringComparison.Ordinal) ? path.AsSpan(root.Length) : default;
		var application = relative.SequenceEqual(ApplicationDocument.FileName);
		var bindings = relative.SequenceEqual(BindingDocument.FileName);
		var required = selection != null || application || bindings ||
			result.Application != null && relative.SequenceEqual(result.Application.Service);
		var version = relative.SequenceEqual(".version");
		var metadata = required || version || WebPackage.IsConfiguration(relative, result.Name);

		if(!metadata)
		{
			if(target != null)
				result.Binaries.Link(path, target);

			if(kind != EntryKind.File || length == 0)
				return 0;

			return result.Binaries.Capture(path, stream ?? throw InvalidPath(path), length);
		}

		if(required && (length == 0 || stream == null))
			throw InvalidMetadata(path);

		if(kind != EntryKind.File || length < 0 || length > BindingDocument.MaximumLength)
			throw required || version ? InvalidMetadata(path) : WebPackage.CreateException(result.Name, path);

		ReadMetadata(ReadData());
		return length;

		byte[] ReadData()
		{
			if(length == 0)
				return [];

			var data = new byte[(int)length];
			(stream ?? throw InvalidPath(path)).ReadExactly(data);
			return data;
		}

		void ReadMetadata(byte[] data)
		{
			try
			{
				var text = new UTF8Encoding(false, true).GetString(data);
				if(selection != null)
				{
					selection.Text = text;
					return;
				}

				result.Metadata.Add(path, text);
				if(application)
					result.Application = ApplicationDocument.Deserialize(data);
				else if(bindings)
					result.Bindings = BindingDocument.Deserialize(data);
			}
			catch(DecoderFallbackException exception)
			{
				throw required || version ? InvalidMetadata(path, exception) : InvalidPath(path, exception);
			}
			catch(InvalidDataException exception) when(application)
			{
				throw new ContainerizationException(2, exception.Message, exception);
			}
		}
	}
	#endregion

	#region 嵌套类型
	internal enum EntryKind
	{
		Directory,
		File,
		Link,
		Special,
	}

	private sealed class Selection
	{
		public string Path { get; init; }
		public string Text { get; set; }
		public IReadOnlyDictionary<string, string> Files { get; init; }
	}

	internal sealed class Candidate(string path, Descriptor package)
	{
		public string Path { get; } = path;
		public Descriptor Package { get; } = package;
	}

	internal sealed class Descriptor
	{
		#region 成员字段
		private readonly Dictionary<string, string> _frameworkConfigurations = new(StringComparer.Ordinal);
		private HashSet<string> _directories;
		#endregion

		#region 公共属性
		public string Path { get; init; }
		public string Hash { get; init; }
		public string Script { get; init; }
		public string ScriptHash { get; init; }
		public string Name { get; set; }
		public string Version { get; set; }
		public string Architecture { get; set; }
		public string Format { get; set; }
		public string InstallPath
		{
			get;
			set => field = ApplicationPath.Normalize(value) ?? throw InvalidPath(value ?? "InstallPath");
		}
		public ApplicationDocument Application { get; set; }
		public BindingDocument Bindings { get; set; }
		public WebPackage Web { get; set; }
		public IReadOnlyList<long> Payloads { get; set; }
		public Dictionary<string, EntryKind> Entries { get; } = new(StringComparer.Ordinal);
		public ElfDirectory Binaries { get; } = new();
		public Dictionary<string, string> Metadata { get; } = new(StringComparer.Ordinal);
		#endregion

		#region 公共方法
		public string ReadFrameworkConfiguration(string path)
		{
			if(this.Metadata.TryGetValue(path, out var text) || _frameworkConfigurations.TryGetValue(path, out text))
				return text;

			if(!this.Entries.ContainsKey(path))
				return null;

			text = ReadPayload(this, new() { Path = path });
			_frameworkConfigurations.Add(path, text);
			return text;
		}

		public bool IsDirectory(string path)
		{
			if(path == null)
				return false;

			if(this.Entries.TryGetValue(path, out var kind))
				return kind == EntryKind.Directory;

			// 未显式列出的父目录也参与 PATH 查找、工作目录和挂载检查。
			return path == this.InstallPath || (_directories ??= GetDirectories(this.Entries.Keys)).Contains(path);

			static HashSet<string> GetDirectories(IEnumerable<string> entries)
			{
				var directories = new HashSet<string>(StringComparer.Ordinal);
				var lookup = directories.GetAlternateLookup<ReadOnlySpan<char>>();

				foreach(var entry in entries)
				{
					var parent = entry.AsSpan();
					for(int index = parent.LastIndexOf('/'); index > 0; index = parent.LastIndexOf('/'))
					{
						parent = parent[..index];
						if(!lookup.Add(parent))
							break;
					}
				}

				return directories;
			}
		}

		public bool IsNonDirectory(string path) => this.Entries.TryGetValue(path, out var kind) && kind != EntryKind.Directory;

		public bool HasNonDirectoryParent(string path)
		{
			// 目录可能由子项隐式建立，按最终路径检查，不能依赖归档顺序。
			for(int index = path.IndexOf('/', 1); index > 0; index = path.IndexOf('/', index + 1))
			{
				if(this.IsNonDirectory(path[..index]))
					return true;
			}

			return false;
		}
		#endregion
	}
	#endregion
}
