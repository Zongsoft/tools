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
using System.Linq;
using System.Globalization;
using System.Collections.Generic;

using Zongsoft.Common;
using Zongsoft.Components;
using Zongsoft.Text.Templating;
using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

internal static class ServicePlanner
{
	#region 公共方法
	public static List<ServiceBuildContext> Prepare(ContainerManifest manifest, Action<CommandOutletContent> output = null, PackageReader.Snapshots snapshots = null)
	{
		snapshots ??= new();
		var sources = new List<ServiceBuildContext>();

		foreach(var component in manifest.Components)
		{
			var package = component.IsPackage ? snapshots.Get(component) : null;
			var source = component.IsApplication ? ApplicationPlanner.Create(component, manifest, output, package) : TemplateCatalog.Read(component, manifest);

			if(component.IsPackage)
			{
				source.Runtime = RuntimeResolver.Resolve(source, manifest, output);
				source.Runtime?.ValidateLaunch(source, manifest);
				ApplicationPlanner.ValidateFileMounts(source, manifest);
				source.Libraries = LibraryPlan.Resolve(source, manifest, output);
			}

			foreach(var missing in source.MissingSettings.Distinct(StringComparer.OrdinalIgnoreCase))
			{
				var message = string.Format(Properties.Resources.NodeBuilder_1_Message, component.Name, missing);

				if(!manifest.IsPlanning)
					throw new ContainerizationException(2, message);

				output?.Invoke(Utility.FormatOutput(Properties.Resources.NodeBuilder_1_Message, CommandOutletColor.DarkYellow, component.Name, missing));
			}

			if(!component.IsApplication)
			{
				component["tag"] = source.Plan.Image.SourceTag;
				component["repository"] = source.Plan.Image.Repository;
				component["settings"] = ServiceSettings.Format(source.Settings);
			}

			if(!manifest.IsPlanning)
			{
				foreach(var pair in source.Environment.Where(pair => !source.ManagedEnvironment.Contains(pair.Key)))
					component[$"environment!{pair.Key}"] = pair.Value;

				foreach(var key in component.Values.Keys.Where(key => key.StartsWith("environment!", StringComparison.OrdinalIgnoreCase)).ToArray())
					component[key] = source.Environment[key[12..]];
			}

			sources.Add(source);
		}

		// 清单保留服务名，待所有模板加载后再为运行环境和命令参数生成内部地址。
		ResolveReferences(manifest, sources);
		ServicePlan.Mount.ValidateShares(sources.Select(source => source.Plan), Installation.Paths.GetDataPath(manifest["name"]), 2);

		foreach(var source in sources)
		{
			if(source.Component["dependencies"] is not string dependencies)
				continue;

			if(source.Plan.Kind is not ("infrastructure" or "application"))
				throw new ContainerizationException(2, string.Format(Properties.Resources.Manifest_8_Message, source.Plan.Id, "dependencies"));

			ApplyDependencies(source.Plan, dependencies);
		}

		WebIngress.Plan(manifest, sources);
		Validate(sources, manifest.Migrations);
		return sources;

		static void ApplyDependencies(ServicePlan plan, string dependencies)
		{
			// 先核对同一组件的显式声明，再覆盖模板及服务引用提供的默认状态。
			var declared = new OrderedDictionary<string, ServicePlan.Dependency>(StringComparer.Ordinal);
			foreach(var value in ContainerManifest.SplitDependencies(dependencies))
			{
				var dependency = ServicePlan.Dependency.Parse(value, 2);
				if(!declared.TryAdd(dependency.Name, dependency) && declared[dependency.Name] != dependency)
					throw new ContainerizationException(2, string.Format(Properties.Resources.Dependency_Conflict_Message, plan.Id, dependency.Name));
			}

			foreach(var dependency in declared.Values)
				ServicePlan.Dependency.Add(plan.Dependencies, dependency, replace: true);
		}
	}

	public static void Validate(IReadOnlyList<ServiceBuildContext> sources, IReadOnlyList<ContainerBundlePlan.Migration> migrations = null)
	{
		_ = new ContainerBundlePlan.Schedule(sources.Select(source => source.Plan), migrations ?? [], 2);

		if(ServicePlan.PortMapping.Conflicts(sources.SelectMany(source => source.Plan.Ports).Where(port => port.Host > 0)))
			throw new ContainerizationException(2, Properties.Resources.NodeBuilder_7_Message);
	}
	#endregion

	#region 私有方法
	private static void ResolveReferences(ContainerManifest manifest, List<ServiceBuildContext> sources)
	{
		Dictionary<string, ServiceBuildContext> services = null;

		foreach(var source in sources)
		{
			ReferenceFormatter formatter = null;

			foreach(var reference in source.References)
			{
				services ??= sources.ToDictionary(item => item.Plan.Id, StringComparer.OrdinalIgnoreCase);
				var name = source.Settings[reference.Parameter];

				if(!services.TryGetValue(name, out var target))
					throw new ContainerizationException(2, string.Format(Properties.Resources.ServiceReference_Missing_Message, source.Plan.Id, reference.Parameter, name));
				if(target.Component.IsApplication || !Matches(target.Plan.Template, reference.Template))
					throw new ContainerizationException(2, string.Format(Properties.Resources.ServiceReference_Template_Message, source.Plan.Id, reference.Parameter, name, reference.Template));

				ServicePlan.PortMapping port = null;
				if(reference.Port != null)
				{
					var key = TemplateCatalog.GetPortName(reference.Port);
					port = target.Plan.Ports.Find(item => string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase));
					if(port == null)
						throw new ContainerizationException(2, string.Format(Properties.Resources.ServiceReference_Port_Message, source.Plan.Id, reference.Parameter, name, reference.Port));
				}

				var value = port == null ? target.Plan.Id : $"{target.Plan.Id}:{port.Container}";
				if(reference.Format != null)
					value = (formatter ??= new(source)).Format(reference, target.Plan.Id, port?.Container, value);

				ServicePlan.Dependency.Add(source.Plan.Dependencies, $"{target.Plan.Id}:{reference.State}");

				if(reference.Environment != null)
					source.Environment[reference.Environment] = value;
				if(reference.ArgumentIndex is int index)
					source.Plan.Command[index] = value;
			}
		}

		bool Matches(string template, string expected)
		{
			if(TemplateCatalog.Contains(template) || TemplateCatalog.Contains(expected))
				return string.Equals(template, expected, StringComparison.OrdinalIgnoreCase);

			return BuildStorage.IsSamePath(manifest.ResolvePath(template), manifest.ResolvePath(expected));
		}
	}
	#endregion

	#region 嵌套类型
	private sealed class ReferenceFormatter
	{
		private readonly string _component;
		private readonly Variables _variables = new();
		private readonly TemplateEvaluator _evaluator = new(new() { Culture = CultureInfo.InvariantCulture });

		public ReferenceFormatter(ServiceBuildContext source)
		{
			_component = source.Plan.Id;
			_variables["settings"] = source.Settings;
			foreach(var setting in source.Settings)
				_variables[$"settings:{setting.Key}"] = setting.Value;

			_evaluator.Providers.Add(_variables);
		}

		public string Format(ServiceBuildContext.Reference reference, string host, int? port, string address)
		{
			_variables["host"] = host;
			_variables["address"] = address;

			if(port.HasValue)
				_variables["port"] = port.Value;
			else
				_variables.Remove("port");

			if(_evaluator.TryEvaluate(reference.Format, out var value, out var error))
				return value;

			var message = string.Format(Properties.Resources.ServiceSource_5_Message, _component, $"{reference.Parameter}.format");
			throw new ContainerizationException(2, $"{message} {error.Message}");
		}
	}
	#endregion
}
