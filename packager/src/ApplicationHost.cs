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

namespace Zongsoft.Tools.Packager;

internal sealed partial record ApplicationHost(ApplicationHost.HostKind Kind, string ServiceName = null, string ServiceSource = null,
	string WorkingDirectory = null, string Command = null, bool IsAutomatic = false)
{
	#region 公共方法
	internal static ApplicationHost Resolve(Package package)
	{
		var options = package.Options;
		var daemon = options.Daemon;
		var hasCommand = options.Contains(PackageOptions.DaemonOptions.DAEMON_COMMAND);
		var hasDirectory = options.Contains(PackageOptions.DaemonOptions.DAEMON_DIRECTORY);

		if(daemon.Disabled)
		{
			RequireNoOverrides();
			return new(HostKind.None);
		}

		var identifier = string.IsNullOrEmpty(daemon.Identifier) ? package.Name.ToLowerInvariant() : daemon.Identifier;
		var service = identifier.EndsWith(".service", StringComparison.Ordinal);

		// 原生程序常与服务同名，只有 .service 文件才是现成的服务定义。
		if(service)
		{
			var file = new FileInfo(Path.Combine(options.Source, identifier));
			if(file.Exists)
			{
				ValidateServiceName(file.Name);
				RequireNoOverrides();
				return new(HostKind.Existing, file.Name, file.FullName);
			}
		}

		var name = service ? identifier : identifier + ".service";
		ValidateServiceName(name);
		var root = package.InstallPath.TrimEnd('/');
		var directory = hasDirectory ? ResolveDirectory(root, daemon.Directory) : root;
		string[] arguments;

		if(hasCommand)
			arguments = ResolveCommand(daemon.Command, root, directory, package.Entries);
		else
		{
			var entry = GetEntry(options.Source, package, root);
			if(entry == null)
			{
				if(package.Migration != null)
					throw new InvalidOperationException(Properties.Resources.MigrationHostRequired_Message);

				Dumper.HostLocateFailed();
				return new(HostKind.None);
			}

			if(!ApplicationCommand.TryParse($"dotnet {entry}", out arguments, out _) || arguments.Length != 2)
				throw new InvalidDataException(Properties.Resources.Daemon_Command_Message);
		}

		package.Entries.ValidateGenerated(name);
		if(!ApplicationCommand.IsAbsolutePath(directory) || !package.Entries.IsInstalledDirectory(directory))
			throw new InvalidDataException(Properties.Resources.Daemon_Directory_Message);

		// 生成的服务会在 ExecStartPre 中创建工作目录下的 logs 目录。
		var logs = directory + "/logs";
		if(package.Entries.FindInstalled(logs) is { IsDirectory: false })
			throw new InvalidOperationException(string.Format(Properties.Resources.PackageEntryTypeConflict_Message, logs));

		return new(HostKind.Generated, name, WorkingDirectory: directory, Command: string.Join(' ', arguments), IsAutomatic: !hasCommand);

		void RequireNoOverrides()
		{
			if(hasCommand || hasDirectory)
				throw new InvalidOperationException(string.Format(Properties.Resources.Daemon_Conflict_Message, daemon.Identifier));
		}
	}
	#endregion

	#region 私有方法
	private static string ResolveDirectory(string root, string value)
	{
		if(string.IsNullOrWhiteSpace(value) || !ApplicationCommand.IsAbsolutePath(root))
			throw new InvalidDataException(Properties.Resources.Daemon_Directory_Message);

		var directory = ApplicationPath.Normalize(value.StartsWith('/') ? value : root + "/" + value);
		if(!ApplicationCommand.IsAbsolutePath(directory) || directory != root && !directory.StartsWith(root + "/", StringComparison.Ordinal))
			throw new InvalidDataException(Properties.Resources.Daemon_Directory_Message);

		return directory;
	}

	private static string[] ResolveCommand(string command, string root, string directory, Package.EntryCollection entries)
	{
		if(!ApplicationCommand.IsAbsolutePath(root) || !ApplicationCommand.TryParse(command, out var arguments, out _, allowRelativeProgram: true))
			throw new InvalidDataException(Properties.Resources.Daemon_Command_Message);

		if(arguments[0].StartsWith('/'))
		{
			var executable = ApplicationPath.Normalize(arguments[0]);
			if(executable == root)
				throw new InvalidDataException(Properties.Resources.Daemon_Command_Message);

			arguments[0] = executable;
			if(executable.StartsWith(root + "/", StringComparison.Ordinal))
				RequireSource(executable);
		}

		// 仅在生成服务时将显式文件引用展开为安装后的绝对路径。
		for(int i = 0; i < arguments.Length; i++)
		{
			if(arguments[i].StartsWith("./", StringComparison.Ordinal))
			{
				arguments[i] = ApplicationPath.NormalizeFile(directory + "/" + arguments[i]) ??
					throw new InvalidDataException(string.Format(Properties.Resources.Daemon_File_Message, arguments[i]));
				RequireSource(arguments[i]);
			}
		}

		return arguments;

		void RequireSource(string path)
		{
			if(entries.FindInstalledFile(path)?.Source == null)
				throw new InvalidDataException(string.Format(Properties.Resources.Daemon_File_Message, path));
		}
	}

	private static void ValidateServiceName(string name)
	{
		if(!ApplicationDocument.IsServiceName(name))
			throw ApplicationDocument.Invalid("service", name);
	}

	private static string GetEntry(string source, Package package, string root)
	{
		var assembly = FindAssembly(source, package.Name);
		if(assembly == null && !string.IsNullOrWhiteSpace(package.Options.Compilation) && !string.IsNullOrWhiteSpace(package.Options.Framework))
			assembly = FindAssembly(Path.Combine(source, "bin", package.Options.Compilation, package.Options.Framework), package.Name);

		if(assembly == null)
			return null;

		// 源目录只确定候选宿主。别名、排除规则和根路径映射均以最终载荷为准。
		if(!File.Exists(assembly))
			throw InvalidAssembly();

		var target = Utility.Resolve(assembly).FullName;
		var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
		string result = null;

		foreach(var entry in package.Entries)
		{
			if(entry.IsDirectory || !string.Equals(entry.Source, target, comparison))
				continue;

			var path = package.Entries.GetInstalledPath(entry);
			if(!path.StartsWith(root + "/", StringComparison.Ordinal) || !path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
				continue;

			if(result != null)
				throw InvalidAssembly();

			result = path;
		}

		return result ?? throw InvalidAssembly();

		InvalidDataException InvalidAssembly() => new(string.Format(Properties.Resources.Daemon_Assembly_Message, Path.GetFileName(assembly)));

		static string FindAssembly(string directory, string name)
		{
			if(!Directory.Exists(directory))
				return null;

			var path = Path.Combine(directory, name + ".dll");
			if(File.Exists(path))
				return path;

			var files = Directory.GetFiles(directory, "*.exe", SearchOption.TopDirectoryOnly);
			return files.Length == 1 ? Path.ChangeExtension(files[0], ".dll") : null;
		}
	}
	#endregion

	#region 嵌套类型
	internal enum HostKind
	{
		None,
		Existing,
		Generated,
	}
	#endregion
}
