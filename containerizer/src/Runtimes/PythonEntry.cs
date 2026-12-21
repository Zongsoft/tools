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
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

partial class PythonEntry
{
	#region 公共方法
	public IEnumerable<string> GetModuleFiles(ServiceBuildContext source, ContainerManifest manifest)
	{
		var (current, extra) = this.GetSearchPath(source, manifest);
		var version = source.Runtime?.Release == null ? null : Version.Parse(source.Runtime.Release.Version);
		return Enumerate();

		IEnumerable<string> Enumerate()
		{
			if(version != null)
				yield return $"{source.Runtime.Definition.Directory}/lib/python{version.Major}{version.Minor}.zip";

			// 挂载可在空目录中引入同名模块。扩展模块的查找优先于同目录的源码。
			var parts = this.Module.Split('.');

			foreach(var directory in Directories())
			{
				foreach(var file in Candidates(directory, parts))
				{
					yield return file + ".py";
					yield return file + ".pyc";
					yield return file + ".so";
					yield return file + ".abi3.so";
				}
			}
		}

		IEnumerable<string> Directories()
		{
			if(current)
				yield return source.Plan.WorkingDirectory;

			if(extra.Length > 0)
			{
				foreach(var directory in extra.Split(':'))
					yield return ElfDirectory.Normalize(source.Plan.WorkingDirectory, directory);
			}

			// 外供环境没有确定的安装布局。内置解释器即使禁用 site 也会搜索标准库归档和动态模块目录。
			if(version == null)
				yield break;

			var library = source.Runtime.Definition.Directory + "/lib/python" + version.ToString(2);
			yield return library;
			yield return library + "/lib-dynload";
			if(!_noSite)
				yield return library + "/site-packages";
		}

		static IEnumerable<string> Candidates(string directory, string[] parts)
		{
			foreach(var part in parts)
			{
				directory = directory.TrimEnd('/') + "/" + part;
				yield return directory;
				yield return directory + "/__init__";
			}

			yield return directory + "/__main__";
		}
	}

	public async Task VerifyAsync(ContainerEngine engine, BuildResources resources, string image, string directory, ServiceBuildContext source, CancellationToken cancellation)
	{
		// 仅执行受信的标准库检查。禁用 site、用户环境和工作目录导入，不把应用路径加入探测器的 sys.path。
		const string CHECK = """
			import os, sys, sysconfig, shutil, ssl, sqlite3, ctypes, zlib, zipfile, json
			from importlib.machinery import PathFinder, ExtensionFileLoader, EXTENSION_SUFFIXES
			from importlib.util import cache_from_source
			root, command, path, kind, target, mounts, cwd, extra, site = sys.argv[1:]
			def require(condition):
				if not condition:
					raise SystemExit(1)
			require(sys.implementation.name == 'cpython' and os.path.samefile(sys.prefix, root))
			require(os.path.samefile(shutil.which(command, path=path), root + '/bin/python'))
			def readable(path):
				return os.path.isfile(path) and os.access(path, os.R_OK)
			if kind == 'module':
				def find(name, paths):
					require(paths is not None)
					spec = PathFinder.find_spec(name, paths)
					require(spec is not None)
					if spec.origin:
						require(readable(spec.origin))
					if mounts and spec.origin:
						files.update((spec.origin, os.path.realpath(spec.origin)))
						if spec.origin.endswith('.py'):
							files.update(cache_from_source(spec.origin, optimization=level) for level in ('', 1, 2))
					return spec
				paths = [os.getcwd()] if cwd else []
				if extra:
					paths.extend(os.path.abspath(p) for p in extra.split(os.pathsep))
				paths.extend(sys.path)
				if site:
					paths.extend(sysconfig.get_path(k) for k in ('purelib', 'platlib'))
				parts = target.split('.')
				if mounts:
					files = set()
					# A mount may add a namespace package in an earlier search directory.
					for path in paths:
						for part in [*parts, '__main__']:
							path = os.path.join(path, part)
							for suffix in EXTENSION_SUFFIXES:
								files.update((path + suffix, os.path.join(path, '__init__' + suffix)))
				for part in parts:
					spec = find(part, paths)
					paths = spec.submodule_search_locations
				if paths is not None:
					spec = find('__main__', paths)
				require(spec.submodule_search_locations is None)
				require(spec.origin and not isinstance(spec.loader, ExtensionFileLoader))
				if mounts:
					print(json.dumps(sorted(files)))
			else:
				require(readable(target))
				if target.endswith('.pyz'):
					with zipfile.ZipFile(target) as archive:
						require(not archive.getinfo('__main__.py').is_dir())
			""";

		var (current, extra) = this.GetSearchPath(source);
		var mounts = this.Module != null && source.Configuration.Count > 0;
		var program = source.Plan.Entrypoint[0];
		var definition = source.Runtime.Definition;
		var result = await engine.RunProcessAsync(["run", "--name", resources.RegisterContainer(), "--rm", "--network", "none", "--entrypoint",
			source.Runtime.Executable, image, "-I", "-S", "-B", "-c", CHECK.ReplaceLineEndings("\n"),
			definition.Directory, program, source.SearchPath, this.Module == null ? "file" : "module",
			this.Module ?? this.File, mounts ? "1" : "", current ? "1" : "", extra, _noSite ? "" : "1"], directory, cancellation);

		if(result.ExitCode != 0)
			throw Invalid();

		if(!mounts)
			return;

		try
		{
			var files = JsonSerializer.Deserialize(result.Output, ProtocolJson.Default.StringArray);
			if(files == null || files.Length == 0 || Array.Exists(files, path => path == null || !path.StartsWith('/')))
				throw Invalid();

			ApplicationPlanner.ValidateFileMounts(source, files);
		}
		catch(JsonException)
		{
			throw Invalid();
		}

		ContainerizationException Invalid() => new(2, string.Format(Properties.Resources.PythonEntry_Invalid, source.Plan.Id, this.Module ?? this.File));
	}
	#endregion

	#region 私有方法
	private (bool Current, string Extra) GetSearchPath(ServiceBuildContext source, ContainerManifest manifest = null)
	{
		if(_ignoreEnvironment)
			return (!_safePath, "");

		// 安全路径开关未定时仅推迟工作目录检查，仍保护所有可确定的搜索目录。
		var extra = ApplicationPlanner.ResolveEnvironment(source, manifest, "PYTHONPATH", out _);
		var current = !_safePath && string.IsNullOrEmpty(ApplicationPlanner.ResolveEnvironment(source, manifest, "PYTHONSAFEPATH", out var deferred)) && !deferred;
		return (current, extra ?? "");
	}
	#endregion
}
