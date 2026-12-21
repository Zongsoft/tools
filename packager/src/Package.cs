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
using System.Collections;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;

using Zongsoft.Services;
using Zongsoft.Tools.Packager.Web;

namespace Zongsoft.Tools.Packager;

public abstract partial class Package
{
	#region 构造函数
	/// <summary>根据应用身份、目标平台及制作选项初始化安装包。</summary>
	/// <param name="name">应用名称，不能为空。</param>
	/// <param name="edition">应用发行版；为空时不附加发行版标识。</param>
	/// <param name="version">非零的应用版本。</param>
	/// <param name="platform">目标操作系统平台。</param>
	/// <param name="architecture">目标处理器架构。</param>
	/// <param name="options">本次制作的类型化选项；为空时使用独立的默认选项。</param>
	protected Package(string name, string edition, Version version, Platform platform, Architecture architecture, PackageOptions options = null)
	{
		ArgumentException.ThrowIfNullOrEmpty(name);

		if(version.IsZero())
			throw new ArgumentOutOfRangeException(nameof(version));

		this.Name = name;
		this.Edition = edition;
		this.Version = version;
		this.Platform = platform;
		this.Architecture = architecture;
		this.Options = options ?? new PackageOptions();
		this.PackageIdentity = name;
		this.PackageName = GetPackageName(this.PackageIdentity, edition);
		this.Framework = this.Options.Framework;
		this.Title = this.Options.Title;
		this.Summary = this.Options.Summary;
		this.Description = this.Options.Description;
		this.Homepage = this.Options.Homepage;
		this.Category = this.Options.Category;
		this.License = this.Options.License;
		this.Maintainer = this.Options.Maintainer;
		this.Manufacturer = this.Options.Manufacturer;
		this.Dependencies = this.Options.Dependencies;
		this.Entries = new(this);
		this.Bindings = new();
	}
	#endregion

	#region 公共属性
	public string Name { get; }
	public string PackageIdentity { get; }
	public string PackageName { get; }
	public string Edition { get; }
	public Version Version { get; }
	public Platform Platform { get; }
	public Architecture Architecture { get; }
	public string Framework { get; set; }
	public string Title { get; set; }
	public string Summary { get; set; }
	public string Description { get; set; }
	public string Maintainer { get; set; }
	public string Manufacturer { get; set; }
	public string License { get; set; }
	public string Homepage { get; set; }
	public string Category { get; set; }
	public string InstallPath
	{
		get;
		set => field = ApplicationPath.Normalize(value) is { } path && path.StartsWith('/') ? path :
			throw new InvalidDataException(string.Format(Properties.Resources.PackagePathInvalid_Message, value));
	}
	public string[] Dependencies { get; set; }
	public EntryCollection Entries { get; }
	public InstallScripts Scripts { get; set; }
	public Migration Migration { get; set; }
	public IScriptor Scriptor { get; protected set; }
	#endregion

	#region 内部属性
	internal PackageOptions Options { get; }
	internal ApplicationHost Host { get; set; }
	internal abstract string FileName { get; }
	internal BindingDocument Bindings { get; set; }
	internal Web.Configurator.Result Web { get; set; }
	internal virtual string EntryPrefix => this.InstallPath.TrimStart('/');
	#endregion

	#region 公共方法
	public abstract void Pack(string output, bool overwrite);
	#endregion

	#region 保护方法
	protected string GetFileName(string extension)
	{
		var name = $"{this.PackageName}@{this.Version}-{this.Architecture.ToString().ToLowerInvariant()}";

		if(string.IsNullOrEmpty(extension) || extension == ".")
			return name;

		return extension[0] == '.' ? $"{name}{extension}" : $"{name}.{extension}";
	}
	#endregion

	#region 重写方法
	public override string ToString() => $"{this.PackageName}@{this.Version}_{Utility.FormatRid(this.Platform, this.Architecture)}";
	#endregion

	#region 内部方法
	internal long GetPackageSize()
	{
		long result = 0;

		foreach(var entry in this.Entries)
			result += entry.Size;

		return result;
	}
	#endregion

	#region 私有方法
	private static string GetPackageName(string name, string edition) => string.IsNullOrEmpty(edition) ? name : $"{name}-{edition}";
	#endregion

	#region 嵌套结构
	public readonly record struct InstallScripts(
		string Installing,
		string Installed,
		string Uninstalling,
		string Uninstalled,
		string Delivered = null);

	public readonly struct Entry(string source, string entryName, long size, long modifiedTime, UnixFileMode mode, bool rooted, bool isDirectory = false)
	{
		private readonly Func<Stream> _open;

		internal Entry(byte[] content, string entryName, long modifiedTime, UnixFileMode mode, bool rooted) :
			this(null, entryName, content.LongLength, modifiedTime, mode, rooted)
		{
			var bytes = (byte[])content.Clone();
			_open = () => new MemoryStream(bytes, false);
		}

		internal Entry(Entry entry, UnixFileMode mode, Func<Stream> open) :
			this(entry.Source, entry.EntryName, entry.Size, entry.ModifiedTime, mode, entry.Rooted)
		{
			_open = open;
		}

		public readonly string Source = source;
		public readonly string EntryName = entryName;
		public readonly long Size = size;
		public readonly long ModifiedTime = modifiedTime;
		public readonly UnixFileMode Mode = mode;
		public readonly bool Rooted = rooted;
		public readonly bool IsDirectory = isDirectory;

		internal Stream OpenRead() => this.IsDirectory ? throw new InvalidOperationException(string.Format(Properties.Resources.PackageEntryTypeConflict_Message, this.EntryName)) : _open?.Invoke() ?? File.OpenRead(this.Source);

		public override string ToString() => string.IsNullOrEmpty(this.Source) ?
			$"{this.EntryName}({this.Size})" :
			$"[{this.Source}] {this.EntryName}({this.Size})";
	}

	public sealed partial class EntryCollection(Package package) : IReadOnlyCollection<Entry>
	{
		private readonly Package _package = package;
		private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
		private string _manifest;
		private string _bindings;
		private string _application;

		private string InstallPrefix => _package.InstallPath.TrimEnd('/') + "/";
		public int Count => _entries.Count;
		public bool Contains(string name) => name != null && _entries.ContainsKey(name);

		#region 安装路径
		internal string GetInstalledPath(Entry entry) =>
			entry.Rooted || _package.EntryPrefix != null ? "/" + entry.EntryName : this.InstallPrefix + entry.EntryName;

		// 同一安装路径可以来自相对条目或绝对别名。两者只能在同为目录时合并。
		internal Entry? FindInstalled(string path)
		{
			var rooted = _entries.TryGetValue(path, out var entry);
			var name = this.GetEntryName(path);
			if(name == null || !_entries.TryGetValue(name, out var relative))
				return rooted ? entry : null;

			if(rooted && (!entry.IsDirectory || !relative.IsDirectory))
				throw ApplicationDocument.Invalid("file", path);

			return relative;
		}

		internal Entry? FindInstalledFile(string path) => path != _package.InstallPath && path != this.InstallPrefix + ".version" &&
			this.FindInstalled(path) is { IsDirectory: false } file ? file : null;

		internal bool IsInstalledDirectory(string path) =>
			this.FindInstalled(path)?.IsDirectory ?? (path == _package.InstallPath || this.HasChildren(path));

		internal bool RequiresFile(string path)
		{
			if(path == _package.InstallPath || path.StartsWith(this.InstallPrefix, StringComparison.Ordinal) || this.FindInstalled(path) != null)
				return true;

			// 安装根外的目标也不能被包内文件阻断，或指向由子项隐式创建的目录。
			for(int index = path.IndexOf('/', 1); index > 0; index = path.IndexOf('/', index + 1))
			{
				if(this.FindInstalled(path[..index]) is { IsDirectory: false })
					return true;
			}

			return this.HasChildren(path);
		}

		private string GetEntryName(string path)
		{
			if(_package.EntryPrefix != null)
				return path[1..];

			if(path == _package.InstallPath)
				return ".";

			var prefix = this.InstallPrefix;
			return path.StartsWith(prefix, StringComparison.Ordinal) ? path[prefix.Length..] : null;
		}

		private bool HasChildren(string path)
		{
			var prefix = path + "/";
			if(_package.InstallPath.StartsWith(prefix, StringComparison.Ordinal))
				return true;

			var name = this.GetEntryName(path);
			var child = name + "/";
			return _entries.Keys.Any(key => key.StartsWith(prefix, StringComparison.Ordinal) || name != null && key.StartsWith(child, StringComparison.Ordinal));
		}

		private (string Name, string Rooted) GetTargets(string file)
		{
			var path = this.InstallPrefix + file;
			return (this.GetEntryName(path), path);
		}

		internal (string Name, string Rooted) ValidateGenerated(string file, string source = null, string generated = null)
		{
			var (name, rooted) = this.GetTargets(file);
			var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
			if(Conflicts(name) || Conflicts(rooted) || this.HasChildren(rooted))
				throw new InvalidOperationException(string.Format(Properties.Resources.GeneratedEntryConflicted_Message, name));

			return (name, rooted);

			// 允许重新生成本次交付的文档，或把同源的已有服务归到安装根。
			bool Conflicts(string key) => key != generated && _entries.TryGetValue(key, out var entry) &&
				(source == null || entry.IsDirectory || !string.Equals(entry.Source, source, comparison));
		}
		#endregion

		internal void AddServiceFile(string path, string name)
		{
			var source = Utility.Resolve(path).FullName;
			var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
			var (target, rooted) = this.ValidateGenerated(name, source);
			var original = Utility.NormalizePath(Path.Combine(_package.EntryPrefix ?? "", Path.GetRelativePath(_package.Options.Source, path)));

			// 整目录收录时将所选服务归到安装根，保留其他文件和显式别名。
			if(_entries.TryGetValue(original, out var existing) && string.Equals(existing.Source, source, comparison))
				_entries.Remove(original);

			_entries.Remove(target);
			_entries.Remove(rooted);
			this.AddGenerated(source, name, Utility.Unix.GetFileMode(source));
		}

		internal IDisposable PrepareDocuments()
		{
			var snapshot = new Snapshot(this);

			try
			{
				var application = ApplicationHost.GetDocument(_package, snapshot);
				SetDocument(ApplicationDocument.FileName, application?.Serialize(), ref _application);
				SetDocument(BindingDocument.FileName, _package.Bindings.Serialize(), ref _bindings);
				return snapshot;
			}
			catch
			{
				snapshot.Dispose();
				throw;
			}

			void SetDocument(string file, byte[] data, ref string generated)
			{
				var name = this.ValidateGenerated(file, generated: generated).Name;
				if(data != null)
				{
					_entries[name] = new(data, name, 0, Utility.Unix.Mode644, false);
					generated = name;
				}
			}
		}

		internal string RemoveGenerated(string name)
		{
			// 旧文件可以替换，但相对条目和绝对别名都不能在此建立目录。
			var (target, rooted) = this.GetTargets(name);
			if(_entries.GetValueOrDefault(target).IsDirectory || _entries.GetValueOrDefault(rooted).IsDirectory || this.HasChildren(rooted))
				throw new InvalidOperationException(string.Format(Properties.Resources.GeneratedEntryConflicted_Message, name));

			_entries.Remove(target);
			_entries.Remove(rooted);
			return target;
		}

		internal void SetVersion(ApplicationIdentifier identifier)
		{
			var name = this.RemoveGenerated(".version");
			using var content = new MemoryStream();
			identifier.Save(content);
			_entries[name] = new(content.ToArray(), name, Utility.Unix.GetTimestamp(DateTime.UtcNow), Utility.Unix.Mode644, false);
		}

		internal void AddGenerated(string source, string name, UnixFileMode mode, bool rooted = false)
		{
			var entryName = NormalizeEntry(rooted ? null : _package.EntryPrefix, name.TrimStart('/'));
			var key = rooted ? "/" + entryName : entryName;

			if(_entries.ContainsKey(key))
				throw new InvalidOperationException(string.Format(Properties.Resources.GeneratedEntryConflicted_Message, entryName));

			var file = new FileInfo(source);
			_entries.Add(key, new(source, entryName, file.Length, Utility.Unix.GetTimestamp(file.LastWriteTimeUtc), mode, rooted));
		}

		internal void AddGeneratedContent(string name, string content, UnixFileMode mode)
		{
			var entryName = NormalizeEntry(_package.EntryPrefix, name);
			if(_entries.ContainsKey(entryName))
				throw new InvalidOperationException(string.Format(Properties.Resources.GeneratedEntryConflicted_Message, entryName));

			_entries[entryName] = new(System.Text.Encoding.UTF8.GetBytes(content), entryName, Utility.Unix.GetTimestamp(DateTime.UtcNow), mode, false);
		}

		internal void Load(string source, IReadOnlyCollection<string> arguments, IEnumerable<string> exclusions = null)
		{
			_manifest = Path.GetFullPath(Path.Combine(source, ".edition"));
			var exclusion = EntryExclusion.Create(source, exclusions, _package.Options);

			if(arguments == null || arguments.Count == 0)
			{
				this.AddDirectory(source, source, string.Empty, _package.EntryPrefix, false, exclusion);
				return;
			}

			foreach(var argument in arguments)
			{
				var text = _package.Options.Evaluator.Evaluate(argument).Trim();
				var index = text.LastIndexOf(':');

				if(OperatingSystem.IsWindows() && index == 1)
					index = -1;

				var path = index > 0 ? text[..index].Trim() : text;
				var alias = index > 0 ? text[(index + 1)..].Trim() : null;

				this.AddEntry(source, path, alias, _package.EntryPrefix, exclusion);
			}
		}

		internal void AddEntry(string source, string path, string alias, string prefix) => this.AddEntry(source, path, alias, prefix, null);
		void AddEntry(string source, string path, string alias, string prefix, EntryExclusion exclusion)
		{
			var rooted = IsRootedAlias(alias);

			if(!Path.IsPathFullyQualified(path))
				path = Path.Combine(source, path);

			if(alias != null)
				alias = alias.Trim('~').Replace('\\', '/').Trim('/');
			else if(Utility.IsExternal(source, path))
				alias = string.Empty;

			if(path.Contains('*') || path.Contains('?'))
			{
				var matches = Utility.Search(path, sourceDirectory: source).ToArray();
				if(matches.Length == 0)
				{
					Dumper.PathNotExist(path);
					return;
				}

				var working = matches[0].Origin.FullName;
				alias ??= Path.GetRelativePath(source, working);

				if(alias == ".")
					alias = string.Empty;

				var directories = new List<string>();
				foreach(var match in matches)
				{
					var item = match.Path;
					if(directories.Any(directory => !Utility.IsExternal(directory, item)))
						continue;

					var target = Path.Combine(alias, Path.GetRelativePath(working, item));
					if(Directory.Exists(item))
					{
						directories.Add(item);
						this.AddDirectory(source, item, target, rooted ? null : prefix, rooted, exclusion);
					}
					else
						this.AddFile(item, target, rooted ? null : prefix, rooted, exclusion);
				}
			}
			else
			{
				alias ??= Path.GetRelativePath(source, path);

				if(alias == ".")
					alias = string.Empty;

				var match = Utility.Search(path).SingleOrDefault();
				if(match.IsFile(out _))
					this.AddFile(path, alias, rooted ? null : prefix, rooted, exclusion);
				else if(match.IsDirectory(out _))
					this.AddDirectory(source, path, alias, rooted ? null : prefix, rooted, exclusion);
				else
					Dumper.PathNotExist(path);
			}

			static bool IsRootedAlias(string alias) => !string.IsNullOrEmpty(alias) && (alias[0] == '/' || alias[0] == '\\');
		}

		void AddDirectory(string source, string path, string alias, string prefix, bool rooted, EntryExclusion exclusion)
		{
			var resolved = Utility.Resolve(path);
			var name = NormalizeEntry(prefix, alias);

			if(exclusion != null && exclusion.IsMatch(path, name))
				return;

			Installation.ValidateEntry(_package, name, rooted, path, true);
			var key = rooted ? "/" + name : name;

			if(_entries.TryGetValue(key, out var existing) && !existing.IsDirectory)
				throw new InvalidOperationException(string.Format(Properties.Resources.PackageEntryTypeConflict_Message, name));

			var directory = (DirectoryInfo)resolved;
			_entries[key] = new(directory.FullName, name, 0, Utility.Unix.GetTimestamp(directory.LastWriteTimeUtc), Utility.Unix.GetDirectoryMode(directory.FullName), rooted, true);

			foreach(var item in Directory.EnumerateFileSystemEntries(path).OrderBy(Path.GetFileName, StringComparer.Ordinal))
			{
				// 只有顶层选中的目录链接允许展开；载荷内部的目录链接一律跳过。
				var attributes = File.GetAttributes(item);
				if((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == (FileAttributes.Directory | FileAttributes.ReparsePoint))
					continue;

				var target = Path.Combine(alias, Path.GetFileName(item));

				if(Directory.Exists(item))
					this.AddDirectory(source, item, target, prefix, rooted, exclusion);
				else
					this.AddFile(item, target, prefix, rooted, exclusion);
			}
		}

		static string NormalizeEntry(string prefix, string name)
		{
			var path = string.IsNullOrEmpty(prefix) ? name : $"{prefix}/{name}";
			if(string.IsNullOrEmpty(path))
				return ".";

			var target = ApplicationPath.Normalize(path.Replace('\\', '/'));
			if(target == null || target.StartsWith('/'))
				throw new InvalidDataException(string.Format(Properties.Resources.PackagePathInvalid_Message, path));

			return target;
		}

		void AddFile(string source, string entryName, string prefix, bool rooted, EntryExclusion exclusion)
		{
			if(string.Equals(Path.GetFullPath(source), _manifest, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
				return;

			if(string.IsNullOrEmpty(entryName))
				entryName = Path.GetFileName(source);
			else
			{
				var filename = Path.GetFileName(entryName);

				if(string.IsNullOrEmpty(filename) || filename == ".")
					entryName = Path.Combine(Path.GetDirectoryName(entryName), Path.GetFileName(source));
			}

			entryName = NormalizeEntry(prefix, entryName);
			var manifest = Utility.NormalizePath(Path.Combine(rooted ? _package.InstallPath.TrimStart('/') : _package.EntryPrefix ?? string.Empty, ".edition"));

			if(string.Equals(entryName, manifest, StringComparison.Ordinal))
				return;

			var resolved = (FileInfo)Utility.Resolve(source);

			if(exclusion != null && exclusion.IsMatch(source, entryName))
				return;

			var key = rooted ? $"/{entryName}" : entryName;
			Installation.ValidateEntry(_package, entryName, rooted, source, false);

			if(_entries.TryGetValue(key, out var existing))
			{
				if(existing.IsDirectory)
					throw new InvalidOperationException(string.Format(Properties.Resources.PackageEntryTypeConflict_Message, entryName));

				Dumper.PackageEntryConflicted(source, entryName);
				return;
			}

			var file = resolved;
			_entries.Add(key, new(file.FullName, entryName, file.Length, Utility.Unix.GetTimestamp(file.LastWriteTimeUtc), Utility.Unix.GetFileMode(file.FullName), rooted));
		}

		IEnumerator IEnumerable.GetEnumerator() => this.GetEnumerator();
		public IEnumerator<Entry> GetEnumerator() => _entries.Values.GetEnumerator();

		sealed class EntryExclusion
		{
			private readonly string _source;
			private readonly Pattern[] _patterns;

			private EntryExclusion(string source, Pattern[] patterns)
			{
				_source = Utility.NormalizePath(Path.GetFullPath(source));
				_patterns = patterns;
			}

			public static EntryExclusion Create(string source, IEnumerable<string> exclusions, PackageOptions options)
			{
				if(exclusions == null)
					return null;

				var patterns = new List<Pattern>();

				foreach(var exclusion in exclusions)
				{
					if(string.IsNullOrWhiteSpace(exclusion))
						continue;

					var text = options.Evaluator.Evaluate(exclusion).Trim();
					if(string.IsNullOrWhiteSpace(text))
						continue;

					foreach(var pattern in text.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
						patterns.Add(new(pattern));
				}

				return patterns.Count == 0 ? null : new(source, patterns.ToArray());
			}

			public bool IsMatch(string source, string entryName)
			{
				var packagePath = Utility.NormalizePath(entryName).TrimStart('/');
				var sourcePath = Utility.NormalizePath(Path.GetFullPath(source));
				var sourceRelativePath = sourcePath.StartsWith(_source + "/", StringComparison.OrdinalIgnoreCase) ?
					sourcePath[(_source.Length + 1)..] :
					sourcePath;
				var fileName = Path.GetFileName(sourcePath);

				foreach(var pattern in _patterns)
				{
					if(pattern.IsMatch(packagePath) ||
					   pattern.IsMatch(sourceRelativePath) ||
					   pattern.IsMatch(fileName) ||
					   pattern.IsMatch(sourcePath))
						return true;
				}

				return false;
			}

			sealed class Pattern
			{
				private readonly Regex _regex;
				private readonly Regex _fileNameRegex;

				public Pattern(string text)
				{
					var pattern = Utility.NormalizePath(text.Trim());

					if(pattern.EndsWith("/", StringComparison.Ordinal))
						pattern += "**";

					pattern = pattern.TrimStart('/');
					_regex = new Regex(ToRegexPattern(pattern), RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
					_fileNameRegex = pattern.Contains('/') ? null : _regex;
				}

				public bool IsMatch(string path)
				{
					if(string.IsNullOrEmpty(path))
						return false;

					path = Utility.NormalizePath(path).TrimStart('/');

					return _regex.IsMatch(path) || (_fileNameRegex != null && _fileNameRegex.IsMatch(Path.GetFileName(path)));
				}

				static string ToRegexPattern(string pattern)
				{
					var result = new System.Text.StringBuilder();

					result.Append('^');

					for(int i = 0; i < pattern.Length; i++)
					{
						var character = pattern[i];

						if(character == '*')
						{
							if(i + 1 < pattern.Length && pattern[i + 1] == '*')
							{
								if(i + 2 < pattern.Length && pattern[i + 2] == '/')
								{
									result.Append("(?:.*/)?");
									i += 2;
								}
								else
								{
									result.Append(".*");
									i++;
								}
							}
							else
							{
								result.Append("[^/]*");
							}
						}
						else if(character == '?')
						{
							result.Append("[^/]");
						}
						else
						{
							result.Append(Regex.Escape(character.ToString()));
						}
					}

					result.Append("(?:/.*)?$");
					return result.ToString();
				}
			}
		}
	}
	#endregion
}
