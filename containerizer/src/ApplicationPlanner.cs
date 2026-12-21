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
using System.Text.Json;
using System.Collections.Generic;

using Zongsoft.Components;
using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

internal static partial class ApplicationPlanner
{
	#region 公共方法
	public static ServiceBuildContext Create(ContainerManifest.Component component, ContainerManifest manifest, Action<CommandOutletContent> output = null, PackageReader.Descriptor package = null)
	{
		if(component["template"] != null || component["settings"] != null)
			throw new ContainerizationException(2, string.Format(Properties.Resources.Manifest_8_Message, component.Name, component["template"] != null ? "template" : "settings"));

		var source = new ServiceBuildContext(component)
		{
			Package = component.IsPackage ? package ?? component.ReadPackage() : null,
			Plan = new() { Id = component.Name.ToLowerInvariant(), Kind = "application", Restart = "unless-stopped", StopSignal = "SIGTERM", Health = new() },
		};

		if(component.IsImage)
		{
			ServiceOptions.ApplyEnvironment(component, source, manifest);
			source.Plan.Image = ImageReference.ParseApplication(component["image"]);
			ConfigureUser(source, manifest, output);
		}
		else
		{
			ResolveEntry(source.Package, source, manifest, output);
			ConfigureBindings(source, manifest);
		}

		source.ApplyFiles(manifest);
		ConfigureHealth(source);

		return source;
	}

	#endregion

	#region 私有方法
	private static void ResolveEntry(PackageReader.Descriptor package, ServiceBuildContext source, ContainerManifest manifest, Action<CommandOutletContent> output)
	{
		var document = package.Application;
		if(document == null)
			throw Invalid(ApplicationDocument.FileName, "missing");

		var root = package.InstallPath.TrimEnd('/') + "/";
		if(!package.Metadata.TryGetValue(root + document.Service, out var service))
			throw Invalid("service", document.Service);

		ApplicationDocument.ServiceDefinition unit;

		try
		{
			unit = ApplicationDocument.ReadService(package.InstallPath, service);
			unit.Validate(document);
			if(unit.Type is "oneshot" or "forking")
				throw Invalid("service", $"Type={unit.Type}");
		}
		catch(InvalidDataException exception)
		{
			throw new ContainerizationException(2, exception.Message, exception);
		}

		var directory = document.Directory == "." ? package.InstallPath : root + document.Directory;
		if(package.IsNonDirectory(directory) || package.HasNonDirectoryParent(directory))
			throw Invalid("directory", directory);

		var program = document.Command[0];
		var runtime = source.Component["runtime"] ?? document.Runtime;
		var provided = string.Equals(runtime, ApplicationDocument.ProvidedRuntime, StringComparison.OrdinalIgnoreCase);
		var builtin = !provided && !string.IsNullOrWhiteSpace(runtime);

		if(program.Contains('/'))
			CheckEntry(program, requireFile: false);

		source.Plan.Entrypoint = document.Command;
		source.Plan.WorkingDirectory = Files.NormalizeLinuxPath(directory);
		ConfigureUser(source, manifest, output, unit);
		ConfigureEnvironment(source, unit, manifest);

		if(!program.Contains('/'))
		{
			var search = ResolveEnvironment(source, manifest, "PATH", out var deferred);
			if(search != null)
				source.Environment["PATH"] = search;

			source.IsProgramDeferred = deferred;
		}

		source.Entry = ResolveProgram();
		if(source.Entry.File is string file)
			CheckEntry(file, requireFile: true);

		if(unit.KillSignal != null)
			source.Plan.StopSignal = NormalizeSignal(unit.KillSignal) ??
				throw new ContainerizationException(2, string.Format(Properties.Resources.ApplicationSignal_Invalid, source.Plan.Id));

		ApplicationEntry ResolveProgram()
		{
			// 只有允许 apphost 的运行环境才需要等待 PATH，以免无关的同名文件干扰内置解释器参数的校验。
			if(source.IsProgramDeferred)
			{
				var canUseAppHost = !builtin || ApplicationDocument.TryParseRuntime(runtime, out var selection) && selection.IsFramework;
				if(canUseAppHost && package.Entries.Keys.Any(IsAppHost))
					return ApplicationEntry.Unresolved;
			}

			var installed = source.GetPackageProgram();
			var path = installed == null ? null : package.Binaries.Resolve("/", installed);
			if(installed != null && (path == null || installed.StartsWith(root, StringComparison.Ordinal) && !path.StartsWith(root, StringComparison.Ordinal)))
				throw Invalid("command", installed);

			try
			{
				return ApplicationEntry.Resolve(document.Command, installed, path, package.Binaries.Get(path)?.AppHost,
					path != null && package.Binaries.GetInterpreter(path) == null && package.Entries.ContainsKey(path + ".runtimeconfig.json"), builtin, ResolveAssembly);
			}
			catch(InvalidDataException exception)
			{
				throw new ContainerizationException(2, exception.Message, exception);
			}

			bool IsAppHost(string name) => Path.GetFileName(name) == program && package.Binaries.Get(package.Binaries.Resolve("/", name))?.AppHost != null;

			string ResolveAssembly(string name)
			{
				var assembly = ApplicationPath.Resolve(directory, name);
				var resolved = package.Binaries.Resolve("/", assembly) ?? throw Invalid("command", name);
				return resolved == assembly ? name : resolved;
			}
		}

		void CheckEntry(string name, bool requireFile)
		{
			var path = ApplicationPath.NormalizeFile(name.StartsWith('/') ? name : directory + "/" + name);
			if(path == null || path == package.InstallPath)
				throw Invalid("command", name);

			var local = path.StartsWith(root, StringComparison.Ordinal);
			var target = package.Binaries.Resolve("/", path);
			if(package.IsDirectory(target) || local && target?.StartsWith(root, StringComparison.Ordinal) != true)
				throw Invalid("command", name);

			// 底图可以提供安装根外的程序，但解析链接后的父路径不能被包内文件阻断。
			if(!requireFile)
			{
				if(target == null || package.HasNonDirectoryParent(target))
					throw Invalid("command", name);

				return;
			}

			// 底图可以提供安装根外的文件；内置运行时的应用入口必须随包交付。
			var external = !local && !source.Entry.IsAppHost && !builtin;
			if(external && !package.Entries.ContainsKey(path) && !package.HasNonDirectoryParent(path))
				return;

			if(target != null && package.Entries.GetValueOrDefault(target) == PackageReader.EntryKind.File)
				return;

			if(source.Entry.Runtime == ApplicationDocument.NodeRuntime)
				throw NodeEntry.Invalid(source.Plan.Id, path);

			throw new ContainerizationException(2, string.Format(Properties.Resources.RuntimePlan_EntryFile, source.Plan.Id, path));
		}

		static string NormalizeSignal(string value)
		{
			// Linux x64 和 arm64 的普通信号按编号排列。32、33 由 glibc 保留。
			ReadOnlySpan<string> names =
			[
				"HUP", "INT", "QUIT", "ILL", "TRAP", "ABRT", "BUS", "FPE", "KILL", "USR1", "SEGV", "USR2", "PIPE", "ALRM", "TERM",
				"STKFLT", "CHLD", "CONT", "STOP", "TSTP", "TTIN", "TTOU", "URG", "XCPU", "XFSZ", "VTALRM", "PROF", "WINCH", "IO", "PWR", "SYS",
			];

			var number = ParseNumber(value);
			if(number < 0)
			{
				var name = value.ToUpperInvariant();
				if(name.StartsWith("SIG", StringComparison.Ordinal))
					name = name[3..];

				if(names.Contains(name))
					return "SIG" + name;

				number = name switch
				{
					"IOT" => 6,
					"CLD" => 17,
					"POLL" => 29,
					"RTMIN" => 34,
					"RTMAX" => 64,
					_ when name.StartsWith("RTMIN+", StringComparison.Ordinal) && ParseNumber(name.AsSpan(6)) is >= 0 and var offset => 34 + offset,
					_ when name.StartsWith("RTMAX-", StringComparison.Ordinal) && ParseNumber(name.AsSpan(6)) is >= 0 and <= 30 and var offset => 64 - offset,
					_ => -1,
				};
			}

			// 容器引擎以 RTMIN+1…15 和 RTMAX-14…1 表示中间的实时信号。
			return number switch
			{
				>= 1 and <= 31 => "SIG" + names[number - 1],
				34 => "SIGRTMIN",
				> 34 and <= 49 => $"SIGRTMIN+{number - 34}",
				> 49 and < 64 => $"SIGRTMAX-{64 - number}",
				64 => "SIGRTMAX",
				_ => null,
			};

			static int ParseNumber(ReadOnlySpan<char> text) => text.Length is 1 or 2 && !text.ContainsAnyExceptInRange('0', '9') ?
				int.Parse(text, System.Globalization.CultureInfo.InvariantCulture) : -1;
		}

		static ContainerizationException Invalid(string field, string rule) =>
			new(2, string.Format(Properties.Resources.ApplicationInvalid_Message, field, rule));
	}

	private static void ConfigureHealth(ServiceBuildContext source)
	{
		var text = source.Component["health"];
		if(text == null)
		{
			if(!source.Component.IsImage)
				source.Plan.Health.Test = ["CMD-SHELL", "kill -0 1"];

			return;
		}

		try
		{
			var command = JsonSerializer.Deserialize(text, ProtocolJson.Default.StringArray);
			if(!IsValid(command))
				throw CreateException(source, "health");

			source.Plan.Health.Test = command;
		}
		catch(JsonException)
		{
			throw CreateException(source, "health");
		}

		static bool IsValid(string[] command) =>
			command is ["CMD", _, ..] or ["CMD-SHELL", _] &&
			!string.IsNullOrWhiteSpace(command[1]) && !Array.Exists(command, value => value == null);
	}

	private static ContainerizationException CreateException(ServiceBuildContext source, string field) =>
		new(2, string.Format(Properties.Resources.ApplicationHealth_Invalid_Message, source.Plan.Id, field));
	#endregion
}
