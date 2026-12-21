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
using System.Text.Json;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Collections.Generic;

namespace Zongsoft.Tools.Packager;

partial record ApplicationHost
{
	#region 内部方法
	internal static ApplicationDocument GetDocument(Package package, Package.EntryCollection.Snapshot snapshot)
	{
		var host = package.Host;
		var options = package.Options;
		var runtime = options.Contains(PackageOptions.RUNTIME);
		var libraries = options.Contains(PackageOptions.LIBRARIES);

		if(host == null || host.Kind == HostKind.None)
		{
			if(runtime || libraries)
				throw ApplicationDocument.Invalid(runtime ? "--runtime" : "--libraries", "service");

			return null;
		}

		var root = package.InstallPath.TrimEnd('/');
		var entries = package.Entries;
		var unit = ApplicationDocument.ReadService(root, ReadText(GetFile(root + "/" + host.ServiceName, metadata: true)));
		var work = unit.Directory == "." ? root : root + "/" + unit.Directory;

		if(!entries.IsInstalledDirectory(work))
			throw ApplicationDocument.Invalid("directory", work);

		var document = new ApplicationDocument(runtime ? options.Runtime ?? "" : null,
			libraries ? (options.Libraries ?? "").Split(';', StringSplitOptions.TrimEntries) : null)
		{
			Service = host.ServiceName,
			Directory = unit.Directory,
			Command = unit.Command,
		};

		var program = unit.Command[0];
		var installed = ApplicationPath.GetProgramPaths(program, work, unit.Environment.GetValueOrDefault("PATH"))
			.FirstOrDefault(path => program.StartsWith('/') ? entries.RequiresFile(path) : entries.FindInstalled(path) is { IsDirectory: false });
		var executable = installed == null ? default : CheckExecutable(GetFile(installed, executable: true), package);
		var builtin = document.Runtime != null && document.Runtime != ApplicationDocument.ProvidedRuntime;
		var entry = ApplicationEntry.Resolve(unit.Command, installed, installed, executable.Binding,
			installed != null && !executable.IsScript && entries.FindInstalled(installed + ".runtimeconfig.json") != null, builtin);

		if(entry.File != null)
		{
			var path = GetPath(entry.File);
			// 自备环境可以提供安装根外的文件。绑定的主程序集及包内明确引用的入口必须随包交付。
			if(builtin || entry.IsAppHost || entries.RequiresFile(path))
				GetFile(path);
		}

		if(builtin)
			CheckRuntime();

		return document;

		void CheckRuntime()
		{
			var requirement = document.RequiredRuntime;
			var version = requirement.Version;
			var framework = requirement.IsFramework;
			var expected = framework ? ApplicationDocument.DotnetRuntime : requirement.Name;

			if(entry.Runtime != expected || !entry.IsAppHost && program.Contains('/') && GetPath(program).StartsWith(root + "/", StringComparison.Ordinal))
				throw ApplicationDocument.Invalid("command", framework && installed == null && entry.Runtime == null ? $"PATH / {program}" : document.Runtime);

			if(entry.File == null && entry.Python?.Module == null)
			{
				if(entry.Runtime == ApplicationDocument.JavaRuntime)
					throw new InvalidDataException(string.Format(Properties.Resources.JavaEntry_Invalid, host.ServiceName));

				throw ApplicationDocument.Invalid("command", document.Runtime);
			}

			if(framework)
			{
				// 宿主还会读取主程序集旁的开发配置，它可能改变共享框架的版本要求。
				var development = GetPath(entry.DevelopmentConfiguration);
				if(entries.FindInstalled(development) != null)
					throw ApplicationDocument.Invalid(development, document.Runtime);

				CheckFramework(GetFile(GetPath(entry.FrameworkConfiguration), metadata: true), requirement.Name, version);
			}

			var executable = Path.GetFileName(program);
			if(entry.Python != null && version != null && PythonEntry.IsVersioned(executable) && !CompatiblePython(executable[6..], version))
				throw ApplicationDocument.Invalid("runtime", document.Runtime);
		}

		string GetPath(string value) => ApplicationPath.NormalizeFile(value.StartsWith('/') ? value : work + "/" + value) ??
			throw ApplicationDocument.Invalid("command", value);

		Package.Entry GetFile(string path, bool metadata = false, bool executable = false)
		{
			var entry = entries.FindInstalledFile(path) ?? throw ApplicationDocument.Invalid("file", path);
			if(metadata && entry.Size > BindingDocument.MaximumLength)
				throw ApplicationDocument.Invalid(entry.EntryName, "size");

			return snapshot.Capture(entry, executable);
		}

		static bool CompatiblePython(string line, string version) =>
			line == version || line.StartsWith(version + ".", StringComparison.Ordinal) || version.StartsWith(line + ".", StringComparison.Ordinal);
	}
	#endregion

	#region 私有方法
	private static string ReadText(Package.Entry entry)
	{
		using var stream = entry.OpenRead();
		var bytes = new byte[(int)entry.Size];
		stream.ReadExactly(bytes);

		try
		{
			return new UTF8Encoding(false, true).GetString(bytes);
		}
		catch(DecoderFallbackException exception)
		{
			throw ApplicationDocument.Invalid(entry.EntryName, "UTF-8", exception);
		}
	}

	private static void CheckFramework(Package.Entry metadata, string runtime, string version)
	{
		try
		{
			var frameworks = ApplicationDocument.ReadFrameworks(ReadText(metadata));
			if(!frameworks[0].Matches(runtime, version))
				throw ApplicationDocument.Invalid(metadata.EntryName, "runtime");
		}
		catch(Exception exception) when(exception is JsonException or InvalidOperationException or KeyNotFoundException)
		{
			throw ApplicationDocument.Invalid(metadata.EntryName, "runtimeOptions", exception);
		}
	}

	private static (DotnetEntry.AppHost Binding, bool IsScript) CheckExecutable(Package.Entry entry, Package package)
	{
		using var stream = entry.OpenRead();
		Span<byte> magic = stackalloc byte[(int)Math.Min(entry.Size, 4)];
		stream.ReadExactly(magic);

		if(!magic.SequenceEqual("\u007fELF"u8))
		{
			var script = ApplicationCommand.ReadInterpreter(stream, entry.Size, magic, out _) != null;
			if(package.Platform == Platform.Linux && !script)
				throw ApplicationDocument.Invalid(entry.EntryName, "ELF / #!");

			return (null, script);
		}

		// 32 位主机包不使用 ELF64 解析器，在程序头之后查找同样的 apphost 绑定。
		if(package.Architecture is Architecture.X86 or Architecture.Arm)
		{
			Span<byte> header = stackalloc byte[48];
			if(entry.Size < 52)
				throw ApplicationDocument.Invalid(entry.EntryName, "ELF32");

			stream.ReadExactly(header);
			if(header[0] != 1 || header[1] != 1 || header[2] != 1 ||
				BinaryPrimitives.ReadUInt16LittleEndian(header[12..]) is not (2 or 3) ||
				BinaryPrimitives.ReadUInt16LittleEndian(header[14..]) != (package.Architecture == Architecture.X86 ? 3 : 40) ||
				BinaryPrimitives.ReadUInt32LittleEndian(header[20..]) == 0)
				throw ApplicationDocument.Invalid(entry.EntryName, $"ELF32 / {package.Architecture}");

			return (DotnetEntry.AppHost.Read(stream, (int)Math.Min(entry.Size - 52, DotnetEntry.AppHost.MaximumLength), entry.Size), false);
		}

		var elf = ElfFile.Read(stream, entry.Size, magic);
		if(!elf.HasEntryPoint || !string.Equals(elf.Architecture, package.Architecture.ToString(), StringComparison.OrdinalIgnoreCase))
			throw ApplicationDocument.Invalid(entry.EntryName, $"ELF {elf.Architecture ?? "?"} / {package.Architecture}");

		return (elf.AppHost, false);
	}
	#endregion
}
