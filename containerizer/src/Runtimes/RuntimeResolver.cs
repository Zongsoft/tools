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

internal static class RuntimeResolver
{
	#region 公共方法
	public static RuntimePlan Resolve(ServiceBuildContext source, ContainerManifest manifest, Action<CommandOutletContent> output)
	{
		var component = source.Component;
		var value = component["runtime"];
		var required = source.Package.Application?.RequiredRuntime;
		var entry = source.Plan.Entrypoint;
		var executable = Path.GetFileName(entry[0]);
		var application = source.Entry;
		var locked = component.Values.ContainsKey("runtime-id") || component.Values.ContainsKey("runtime-sha256");

		if(locked)
		{
			if(!manifest.IsComplete || string.IsNullOrEmpty(value) || string.IsNullOrEmpty(component["runtime-id"]))
				throw Invalid("runtime-id");

			if(manifest.IsPlanning)
			{
				component.Values.Remove("runtime-id");
				component.Values.Remove("runtime-sha256");
			}
		}

		if(string.IsNullOrWhiteSpace(value))
		{
			// 原生入口不需要外部语言环境。识别入口只用于诊断，不选择默认框架。
			var standalone = application.Runtime == null || application.IsAppHost && application.File == null;
			if(!component.Values.ContainsKey("runtime") && standalone && required == null)
				return null;

			if(manifest.IsPlanning && manifest.InputPath == null)
			{
				component["runtime"] = "";
				output?.Invoke(Utility.FormatOutput(Properties.Resources.RuntimePlan_Required, CommandOutletColor.DarkYellow, component.Name));
				return null;
			}

			throw new ContainerizationException(2, string.Format(Properties.Resources.RuntimePlan_Required, component.Name));
		}

		if(!ApplicationDocument.TryParseRuntime(value, out var selection))
			throw Invalid(value);
		if(!selection.TryIntersect(required, out var version))
			throw Invalid($"{required} / {selection}");

		// 清单保留用户选择的版本范围，实际安装须同时满足包内约束。
		component["runtime"] = selection.ToString();
		if(selection.Name == ApplicationDocument.ProvidedRuntime)
		{
			if(locked)
				throw Invalid("runtime-id");

			return null;
		}

		var definition = RuntimeCatalog.Find(selection.Name);
		var deferred = source.IsProgramDeferred && application.Runtime == null && definition.Framework != null;
		if(!deferred && (application.IsAppHost ? application.File == null || definition.Framework == null : !definition.Accepts(executable)))
			throw InvalidEntry();

		var pin = component["runtime-id"];
		var digest = component["runtime-sha256"];

		if(manifest.IsComplete && !manifest.IsPlanning && pin == null)
			throw Invalid("runtime-id");

		if(definition.Framework != null)
		{
			if(component.Values.ContainsKey("runtime-sha256"))
				throw Invalid("runtime-sha256");

			return deferred ? null : ResolveFramework();
		}

		if(definition.Name == ApplicationDocument.PythonRuntime && entry[0].Contains('/') && ApplicationPath.NormalizeFile(entry[0]) != $"{definition.Directory}/bin/{executable}")
			throw new ContainerizationException(2, string.Format(Properties.Resources.PythonEntry_System, component.Name, entry[0]));

		var python = application.Python;
		if(python == null && application.File == null)
		{
			if(definition.Name == ApplicationDocument.NodeRuntime)
				throw NodeEntry.Invalid(source.Plan.Id, entry[0]);
			if(definition.Name == ApplicationDocument.JavaRuntime)
				throw new ContainerizationException(2, string.Format(Properties.Resources.JavaEntry_Invalid, component.Name));

			throw InvalidEntry();
		}

		// Python 的主版本不足以标识扩展 ABI。首次选择使用配置的默认次版本，回放仍按已锁定的制品。
		var useDefault = version == null || python != null && version == definition.Default.Split('.')[0];
		var requested = useDefault && pin == null ? definition.Default : version;
		var release = definition.Releases
			.Where(pair => pair.Key.Architecture == manifest["architecture"])
			.Select(pair => pair.Value)
			.Where(item => pin == null || pin == $"{definition.Provider}@{item.Version}")
			.Where(item => pin != null && version == null || ApplicationDocument.MatchesVersion(item.Version, requested))
			.OrderByDescending(item => Version.Parse(item.Version.Split('+')[0]))
			.ThenByDescending(item => item.Version, StringComparer.Ordinal)
			.FirstOrDefault();

		if(release == null || pin != null && release.Hash != digest)
			throw Invalid(pin ?? value);

		if(python != null && !PythonEntry.Matches(executable, release.Version))
			throw InvalidEntry();

		return new(definition, release, pin) { Python = python };

		string GetPath(string path) => ApplicationPath.Normalize(path.StartsWith('/') ? path : $"{source.Plan.WorkingDirectory}/{path}") ?? throw InvalidEntry();

		RuntimePlan ResolveFramework()
		{
			if(application.FrameworkConfiguration is not string configuration)
				throw InvalidEntry();

			try
			{
				var development = GetPath(application.DevelopmentConfiguration);
				if(source.Package.Entries.ContainsKey(development))
					throw ApplicationDocument.Invalid(development, value);

				var metadata = source.Package.Binaries.Resolve("/", GetPath(configuration));
				if(metadata == null || source.Package.ReadFrameworkConfiguration(metadata) is not string text)
					throw new ContainerizationException(2, Properties.Resources.ApplicationBuilder_9_Message);

				var rollForward = ApplicationPlanner.ResolveEnvironment(source, manifest, "DOTNET_ROLL_FORWARD", out _);
				var requirements = ApplicationDocument.ReadFrameworks(text, rollForward);
				if(!requirements[0].Matches(definition.Name, version))
					throw new ContainerizationException(2, Properties.Resources.ApplicationBuilder_10_Message);

				var frameworks = Array.ConvertAll(requirements, item =>
					new RuntimePlan.Framework(RuntimeCatalog.Find(item.Runtime), item.Version) { Exact = item.Exact });
				if(pin != null)
					ApplyLocks(frameworks, pin);

				return new(frameworks, rollForward);
			}
			catch(InvalidDataException exception)
			{
				throw new ContainerizationException(2, exception.Message, exception);
			}
			catch(Exception exception) when(exception is JsonException or InvalidOperationException or KeyNotFoundException)
			{
				throw new ContainerizationException(2, Properties.Resources.ApplicationBuilder_9_Message, exception);
			}

			void ApplyLocks(RuntimePlan.Framework[] frameworks, string identity)
			{
				var locks = identity.Split(';');
				if(locks.Length != frameworks.Length)
					throw Invalid(identity);

				for(int i = 0; i < frameworks.Length; i++)
				{
					var requirement = frameworks[i];
					var prefix = requirement.Definition.Name + "@";

					if(!locks[i].StartsWith(prefix, StringComparison.Ordinal) ||
						!ApplicationDocument.TryFrameworkVersion(locks[i][prefix.Length..], out var exact) || !requirement.Accepts(exact))
						throw Invalid(identity);

					frameworks[i] = requirement with { Locked = exact };
				}
			}
		}

		ContainerizationException Invalid(string detail) => new(2, string.Format(Properties.Resources.RuntimePlan_Invalid, component.Name, detail));
		ContainerizationException InvalidEntry() => new(2, string.Format(Properties.Resources.RuntimePlan_Entry, component.Name, value));
	}
	#endregion
}
