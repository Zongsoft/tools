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
using System.Diagnostics;
using System.Collections.Generic;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

internal sealed class ServiceBuildContext(ContainerManifest.Component component)
{
	#region 公共属性
	public ContainerManifest.Component Component { get; } = component ?? throw new ArgumentNullException(nameof(component));
	public ServicePlan Plan { get; init; } = new();
	public Dictionary<string, string> Environment { get; } = new(StringComparer.Ordinal);
	public Dictionary<string, string> Settings { get; } = new(StringComparer.OrdinalIgnoreCase);
	public Dictionary<string, (string Source, string RelativePath)> Configuration { get; } = new(StringComparer.Ordinal);
	public PackageReader.Descriptor Package { get; init; }
	public ApplicationEntry Entry { get; set; }
	public bool IsProgramDeferred { get; set; }
	public RuntimePlan Runtime { get; set; }
	public string SearchPath => this.Environment.GetValueOrDefault("PATH", this.Runtime?.Release == null ?
		ApplicationPath.SystemPath : $"{this.Runtime.Definition.Directory}/bin:{ApplicationPath.SystemPath}");
	public LibraryPlan Libraries { get; set; }
	public HashSet<string> ManagedEnvironment { get; } = new(StringComparer.Ordinal);
	public List<string> WritableDirectories { get; } = [];
	public List<string> MissingSettings { get; } = [];
	public List<Reference> References { get; } = [];
	#endregion

	#region 公共方法
	public IEnumerable<string> GetProgramPaths(string program = null, string searchPath = null)
	{
		if(this.IsProgramDeferred)
			yield break;

		program ??= this.Plan.Entrypoint[0];
		var search = !program.Contains('/');

		foreach(var path in ApplicationPath.GetProgramPaths(program, this.Plan.WorkingDirectory, searchPath ?? this.SearchPath))
		{
			if(!search || !this.Package.IsDirectory(this.Package.Binaries.Resolve("/", path)))
				yield return path;
		}
	}

	public string GetPackageProgram()
	{
		var package = this.Package;
		var program = this.Plan.Entrypoint[0];
		var root = package.InstallPath.TrimEnd('/') + "/";

		foreach(var path in this.GetProgramPaths())
		{
			// 安装根内的绝对路径必须由包交付。其余系统命令留给最终镜像检查。
			if(program.StartsWith('/') && path.StartsWith(root, StringComparison.Ordinal))
				return path;

			var target = package.Binaries.Resolve("/", path);
			if(target == null || package.Entries.ContainsKey(target))
				return path;
		}

		return null;
	}

	public void ApplyFiles(ContainerManifest manifest)
	{
		var component = this.Component;

		foreach(var pair in component.Values.Where(pair => pair.Key.StartsWith("file!", StringComparison.OrdinalIgnoreCase)))
		{
			var target = this.ResolveFileTarget(pair.Key[5..]);
			var input = manifest.ResolvePath(pair.Value ?? "");
			using var file = OpenConfiguration(input);

			// 清单可以按相同的容器路径替换模板自带的配置文件。
			if(!component.IsApplication && this.Configuration.ContainsKey(target))
				this.Configuration[target] = (input, null);
			else
				this.AddFile(target, input);
		}
	}

	public static FileStream OpenConfiguration(string path)
	{
		Files.EnsureNoLinks(path);

		try
		{
			if(File.Exists(path) && IsRegularFile(path))
				return File.OpenRead(path);
		}
		catch(Exception exception) when(exception is IOException or UnauthorizedAccessException)
		{
			throw new ContainerizationException(2, string.Format(Properties.Resources.ServiceSource_6_Message, path), exception);
		}

		throw new ContainerizationException(2, string.Format(Properties.Resources.ServiceSource_6_Message, path));

		static bool IsRegularFile(string path)
		{
			if(OperatingSystem.IsWindows())
				return (File.GetAttributes(path) & FileAttributes.Device) == 0;

			// Unix 的 File.Exists 也接受设备和命名管道，直接打开管道会等待写入方。
			using var test = Process.Start(new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", "test -f \"$1\"", "sh", path } });
			test.WaitForExit();
			return test.ExitCode == 0;
		}
	}

	public void ApplyData(string root, string user)
	{
		foreach(var pair in this.Component.Values.Where(pair => pair.Key.StartsWith("data!", StringComparison.OrdinalIgnoreCase)))
		{
			var target = NormalizeTarget(pair.Key[5..], this.Plan.Id, "data");
			this.ValidateTarget(target, "data");

			var parts = pair.Value?.Split(':', 2);
			if(parts == null || !parts.All(ContainerBundle.IsValidIdentity))
				throw new ContainerizationException(2, string.Format(Properties.Resources.ServiceSource_5_Message, this.Plan.Id, pair.Key));

			var reader = parts.Length == 2;
			var owner = reader ? parts[0].ToLowerInvariant() : this.Plan.Id;
			var path = ServicePlan.Mount.GetSharedPath(root, owner, parts[^1].ToLowerInvariant());

			if((reader && owner == this.Plan.Id) || this.Plan.Mounts.Exists(mount => mount.Source == path))
				throw new ContainerizationException(2, string.Format(Properties.Resources.ServiceSource_5_Message, this.Plan.Id, pair.Key));

			this.Plan.Mounts.Add(new()
			{
				Source = path,
				Target = target,
				Shared = true,
				Owned = !reader,
				ReadOnly = reader,
				User = reader ? null : user,
			});
		}
	}

	public static string NormalizeTarget(string path, string source, string option = "file")
	{
		if(!Files.IsLinuxPath(path) || path.Contains("//", StringComparison.Ordinal) || path.EndsWith('/') || path.Any(character => char.IsControl(character) || character is '$' or '"' or '*' or '?' or '[' or ']'))
			throw new ContainerizationException(2, string.Format(Properties.Resources.ServiceSource_5_Message, source, $"{option}!{path}"));

		return path;
	}

	public static bool Overlaps(string first, string second) =>
		first == second || first.StartsWith(second + "/", StringComparison.Ordinal) || second.StartsWith(first + "/", StringComparison.Ordinal);

	public void AddFile(string target, string file, string relativePath = null)
	{
		this.ValidateTarget(target, "file");
		this.Configuration.Add(target, (file, relativePath));
	}
	#endregion

	#region 私有方法
	private string ResolveFileTarget(string path)
	{
		var package = this.Package;
		if(package == null)
			return NormalizeTarget(path, this.Component.Name);

		if(!path.StartsWith('/'))
		{
			if(path.StartsWith("./", StringComparison.Ordinal))
				path = path[2..];

			path = package.InstallPath.TrimEnd('/') + "/" + path;
		}

		var target = NormalizeTarget(path, this.Component.Name);
		if(package.Metadata.ContainsKey(target) || package.HasNonDirectoryParent(target) || IsReservedTarget())
			throw InvalidTarget();

		return target;

		bool IsReservedTarget()
		{
			// 包内目录可能只有子项，工作目录和可写目录也可能在制作镜像时才创建。
			var prefix = target + "/";
			return package.Entries.GetValueOrDefault(target) is PackageReader.EntryKind.Link or PackageReader.EntryKind.Special || package.IsDirectory(target) ||
				ContainsDirectory(this.Plan.WorkingDirectory) || this.WritableDirectories.Any(ContainsDirectory);

			bool ContainsDirectory(string directory) => directory == target || directory.StartsWith(prefix, StringComparison.Ordinal);
		}

		ContainerizationException InvalidTarget() => new(2, string.Format(Properties.Resources.ServiceSource_FileConflict, this.Component.Name, target));
	}

	private void ValidateTarget(string target, string option)
	{
		if(this.Configuration.Keys.Concat(this.Plan.Mounts.Select(mount => mount.Target)).Any(existing => Overlaps(existing, target)))
			throw new ContainerizationException(2, string.Format(Properties.Resources.ServiceSource_5_Message, this.Plan.Id, $"{option}!{target}"));
	}
	#endregion

	#region 嵌套类型
	/// <summary>记录模板参数引用的目标模板、端口、状态、格式以及待填充的环境变量和命令参数位置。</summary>
	internal readonly record struct Reference(string Parameter, string Template, string Port, string State, string Format, string Environment, int? ArgumentIndex);
	#endregion
}
