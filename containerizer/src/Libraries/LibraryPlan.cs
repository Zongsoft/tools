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
using System.Threading;
using System.Collections.Generic;

using Zongsoft.Components;
using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

/// <summary>规划阶段只补充已知的系统库，制作后再对镜像中实际解析到的共享库验证 ABI。</summary>
internal sealed class LibraryPlan
{
	#region 成员字段
	private readonly string _application;
	private readonly string _architecture;
	private readonly string _directory;
	private readonly string _entry;
	private readonly string _environment;
	private readonly string[] _system;
	private readonly Dictionary<string, LibraryCatalog.Definition> _libraries = new(StringComparer.Ordinal);
	private readonly HashSet<string> _explicit = new(StringComparer.Ordinal);
	#endregion

	#region 构造函数
	private LibraryPlan(ServiceBuildContext source, string entry, ContainerManifest manifest)
	{
		_application = source.Plan.Id;
		_architecture = source.Package.Architecture;
		_directory = source.Plan.WorkingDirectory;
		_entry = entry;
		// 只有 LD_LIBRARY_PATH 同时接受冒号和分号，空项表示工作目录。
		_environment = ApplicationPlanner.ResolveEnvironment(source, manifest, "LD_LIBRARY_PATH", out _)?.Replace(';', ':');
		var triplet = _architecture == "arm64" ? "aarch64-linux-gnu" : "x86_64-linux-gnu";
		_system = [$"/lib/{triplet}", $"/usr/lib/{triplet}", "/lib64", "/usr/lib64", "/lib", "/usr/lib", "/usr/local/lib"];
	}
	#endregion

	#region 公共属性
	public string Interpreter { get; private init; }
	public string Packages => string.Join(' ', _libraries.Values.SelectMany(item => item.Packages).Distinct().Order(StringComparer.Ordinal));
	public string Identity => string.Join(';', _libraries.Values.OrderBy(item => item.Name, StringComparer.Ordinal)
		.Select(item => item.Abi == null ? item.Name : $"{item.Name}@{item.Abi}"));
	public bool RequiresVerification => _entry != null || _explicit.Count > 0;
	#endregion

	#region 公共方法
	public static LibraryPlan Resolve(ServiceBuildContext source, ContainerManifest manifest, Action<CommandOutletContent> output)
	{
		var component = source.Component;
		var binaries = source.Package.Binaries;
		var program = source.Runtime == null || source.Entry.IsAppHost ? source.Entry.Program : null;
		var path = program == null ? null : binaries.Resolve(source.Plan.WorkingDirectory, program);
		var entry = binaries.Get(path);
		var interpreter = binaries.GetInterpreter(path)?.Path;

		if(program != null && interpreter == null && (entry == null || !entry.HasEntryPoint))
			throw new ContainerizationException(2, string.Format(Properties.Resources.LibraryPlan_Entry, component.Name, program));

		var requested = component["libraries"];
		var required = source.Package.Application?.Libraries;
		var runtime = source.Runtime?.Definition.Libraries;

		var hasLibraries = required != null || component.Values.ContainsKey("libraries");
		if(program == null && !hasLibraries && runtime == null)
			return null;

		var distribution = component.ResolveUpstream(manifest);
		var catalog = new LibraryCatalog(distribution);
		// 纯静态入口没有加载器及动态依赖，无显式运行库要求时无需导出最终文件系统。
		var verifyEntry = entry != null && (!entry.IsStatic || hasLibraries);
		var plan = new LibraryPlan(source, verifyEntry ? program : null, manifest) { Interpreter = interpreter };
		string[] explicitNames = [];

		if(hasLibraries)
		{
			var declared = component.Values.ContainsKey("libraries") ? (requested ?? "").Split(';', StringSplitOptions.TrimEntries) : [];
			explicitNames = Normalize([.. declared, .. required ?? []]);
			foreach(var item in explicitNames)
				plan._explicit.Add(Add(item).Name);

			component["libraries"] = string.Join(';', explicitNames);
		}

		if(runtime != null)
		{
			foreach(var item in Normalize(runtime.Split(';', StringSplitOptions.TrimEntries)))
				Add(item);
		}

		var inferred = new SortedSet<string>(StringComparer.Ordinal);
		if(entry != null)
		{
			plan.CheckArchitecture(path, entry);
			if(entry.IsStatic)
				output?.Invoke(Utility.FormatOutput(Properties.Resources.LibraryPlan_Static, component.Name, path));
			else
			{
				if(entry.Interpreter == null || !Files.IsLinuxPath(entry.Interpreter))
					throw plan.Failure(path, "PT_INTERP");

				plan.Walk(binaries, [path], Infer);
			}
		}

		if(plan._libraries.Count > 0 || inferred.Count > 0)
			output?.Invoke(Utility.FormatOutput(Properties.Resources.LibraryPlan_Report, component.Name, Format(inferred), runtime ?? "-", Format(explicitNames)));

		return plan;

		string[] Normalize(string[] values)
		{
			try
			{
				return ApplicationDocument.NormalizeLibraries(values);
			}
			catch(InvalidDataException exception)
			{
				throw new ContainerizationException(2, string.Format(Properties.Resources.LibraryPlan_Invalid, component.Name, string.Join(';', values)), exception);
			}
		}

		LibraryCatalog.Definition Add(string name)
		{
			var definition = catalog.Resolve(name, component.Name);
			plan._libraries[definition.Name] = definition;
			return definition;
		}

		void Infer(string name)
		{
			var definition = catalog.Find(name);
			if(definition == null)
				inferred.Add(name);
			else
			{
				inferred.Add(definition.Name);
				Add(definition.Name);
			}
		}

		static string Format(IReadOnlyCollection<string> values) => values.Count == 0 ? "-" : string.Join(';', values);
	}

	public void Verify(string archive, CancellationToken cancellation)
	{
		var binaries = ElfDirectory.Read(archive, cancellation);
		var roots = new List<string>();

		if(_entry != null)
		{
			var entry = binaries.Find(_directory, _entry) ?? throw this.Failure(_entry, "ELF");
			var file = binaries.Get(entry);
			this.CheckArchitecture(entry, file);

			if(!file.HasEntryPoint)
				throw this.Failure(entry, "ELF");

			roots.Add(entry);

			if(!file.IsStatic)
			{
				if(file.Interpreter == null || !Files.IsLinuxPath(file.Interpreter))
					throw this.Failure(entry, "PT_INTERP");

				roots.Add(binaries.Find("/", file.Interpreter) ?? throw this.Failure(entry, file.Interpreter));
			}
		}

		// 显式库还可以服务于插件和延迟加载的扩展，不一定在入口的 DT_NEEDED 中。
		foreach(var name in _explicit)
		{
			var definition = _libraries[name];
			foreach(var soname in definition.Baseline ? definition.Provides.Take(1) : definition.Provides)
				roots.Add(binaries.Search(_system, soname, true) ?? throw this.Failure(name, soname));
		}

		this.Walk(binaries, roots, null);
	}
	#endregion

	#region 私有方法
	private void Walk(ElfDirectory binaries, IReadOnlyList<string> roots, Action<string> missing)
	{
		var environment = roots.Count > 0 ? Expand(_environment, ElfDirectory.Parent(roots[0])).ToArray() : [];
		var visited = new HashSet<string>(StringComparer.Ordinal);
		var pending = new Queue<(string Path, string[] Inherited)>();

		foreach(var root in roots)
			pending.Enqueue((root, []));

		while(pending.TryDequeue(out var item))
		{
			if(!visited.Add(item.Path))
				continue;

			var file = binaries.Get(item.Path);
			this.CheckArchitecture(item.Path, file);

			if(file.Needed.Count == 0)
				continue;

			var origin = ElfDirectory.Parent(item.Path);
			var inherited = file.RunPath == null && file.RPath != null ?
				Expand(file.RPath, origin).Concat(item.Inherited).Distinct(StringComparer.Ordinal).ToArray() : item.Inherited;
			var search = (file.RunPath == null ? inherited : []).Concat(environment)
				.Concat(Expand(file.RunPath, origin)).Concat(_system).ToArray();

			foreach(var name in file.Needed)
			{
				var path = name.Contains('/') ? binaries.Find(_directory, ReplaceOrigin(name, origin)) : binaries.Search(search, name);
				if(path == null)
				{
					if(missing == null)
						throw this.Failure(item.Path, name);

					missing(name);
					continue;
				}

				var target = binaries.Get(path);
				this.CheckArchitecture(path, target);

				if(file.Requires.TryGetValue(name, out var required))
				{
					foreach(var version in required)
					{
						if(!target.Provides.Contains(version))
							throw this.Failure(item.Path, $"{path} ({version})");
					}
				}

				pending.Enqueue((path, inherited));
			}
		}

		IEnumerable<string> Expand(string value, string origin)
		{
			if(value != null)
			{
				foreach(var part in value.Split(':'))
					yield return ElfDirectory.Normalize(_directory, ReplaceOrigin(part, origin));
			}
		}

		static string ReplaceOrigin(string value, string origin) => value.Replace("${ORIGIN}", origin, StringComparison.Ordinal).Replace("$ORIGIN", origin, StringComparison.Ordinal);
	}

	private void CheckArchitecture(string path, ElfFile file)
	{
		if(file.Architecture != _architecture)
			throw this.Failure(path, $"ELF {file.Architecture ?? "?"} / {_architecture}");
	}

	private ContainerizationException Failure(string path, string detail) =>
		new(2, string.Format(Properties.Resources.LibraryPlan_Failure, _application, path, detail));
	#endregion
}
