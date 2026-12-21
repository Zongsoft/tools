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

using Zongsoft.Configuration.Profiles;
using Zongsoft.Serialization.Json;
using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

internal static class TemplateCatalog
{
	#region 静态字段
	private static readonly string[] _directories =
	[
		Path.Combine(AppContext.BaseDirectory, "templates"),
		Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "templates")),
	];
	private static readonly Lazy<Dictionary<string, string>> _templates = new(LoadTemplates);
	#endregion

	#region 公共方法
	public static bool Contains(string name) => !string.IsNullOrEmpty(name) && _templates.Value.ContainsKey(name);

	public static ServiceBuildContext Read(ContainerManifest.Component component, ContainerManifest manifest)
	{
		if(component.IsApplication)
			throw new ContainerizationException(2, string.Format(Properties.Resources.Manifest_8_Message, component.Name, "template"));

		var template = component["template"] ?? component.Name;
		if(_templates.Value.TryGetValue(template, out var path))
			template = template.ToLowerInvariant();
		else
			path = manifest.ResolvePath(template);

		if(!File.Exists(path))
			throw new ContainerizationException(2, string.Format(Properties.Resources.ServiceSource_1_Message, component.Name, path));

		var profile = Profile.Load(path, new ProfileOptions { Directives = { ProfileDirectiveOptions.Import(ProfileDirectiveBehavior.Suppress) } });
		var root = profile.Entries.ToDictionary(
			entry => entry.Name,
			entry => entry.Name.ToLowerInvariant() is "tag" or "entrypoint" or "command" or "health" ? entry.Value : Resolve(entry.Value), StringComparer.OrdinalIgnoreCase);

		ValidateRoot();

		var source = new ServiceBuildContext(component)
		{
			Plan = new()
			{
				Id = component.Name.ToLowerInvariant(),
				Image =
				{
					Repository = component["repository"] ?? root.GetValueOrDefault("image"),
					SourceTag = component["tag"] ?? root.GetValueOrDefault("tag") ?? "latest",
				},
				User = root.GetValueOrDefault("user"),
				Kind = root.GetValueOrDefault("kind") ?? "infrastructure",
				Entrypoint = ParseArguments(root.GetValueOrDefault("entrypoint")),
				Command = ParseArguments(root.GetValueOrDefault("command")),
				WorkingDirectory = root.GetValueOrDefault("workdir"),
				Restart = root.GetValueOrDefault("restart") ?? "unless-stopped",
				StopSignal = root.GetValueOrDefault("stop-signal") ?? "SIGTERM",
				Template = template,
				TemplateHash = Files.Hash(path),
				Health = new()
				{
					Test = ParseArguments(
						root.GetValueOrDefault("health"))?.Select(value => value.Replace("$$", "$", StringComparison.Ordinal)).ToArray(),
					TimeoutSeconds = int.Parse(root.GetValueOrDefault("health-timeout") ?? "5", System.Globalization.CultureInfo.InvariantCulture)
				},
			},
		};

		if(root.TryGetValue("dependencies", out var dependencies))
		{
			foreach(var dependency in dependencies.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
				ServicePlan.Dependency.Add(source.Plan.Dependencies, dependency);
		}

		ImageReference.ValidateRepository(source.Plan.Image.Repository);
		var settings = component.Settings;
		var declared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		foreach(var section in profile.Sections)
		{
			if(section.Name.Equals("environment", StringComparison.OrdinalIgnoreCase))
			{
				ReadEnvironment(section);
			}
			else if(section.Name.Equals("settings", StringComparison.OrdinalIgnoreCase))
			{
				ReadSettings(section);
			}
			else if(section.Name.Equals("ports", StringComparison.OrdinalIgnoreCase))
			{
				ReadPorts(section);
			}
			else if(section.Name.Equals("data", StringComparison.OrdinalIgnoreCase))
			{
				ReadData(section);
			}
			else if(section.Name.Equals("configuration", StringComparison.OrdinalIgnoreCase))
			{
				ReadConfiguration(section);
			}
			else
				throw new ContainerizationException(2, string.Format(Properties.Resources.ServiceSource_7_Message, section.Name));
		}

		source.ApplyData(Installation.Paths.GetDataPath(manifest["name"]), root.GetValueOrDefault("data-owner"));
		if(template != "nginx")
			source.ApplyFiles(manifest);

		ServiceOptions.Apply(component, manifest, source, declared);

		foreach(var key in settings.Keys)
		{
			if(!declared.Contains(key))
				throw new ContainerizationException(2, string.Format(Properties.Resources.ServiceSource_8_Message, component.Name, key));
		}

		ServiceOptions.ApplyEnvironment(component, source, manifest);
		return source;

		void ValidateRoot()
		{
			if(root.GetValueOrDefault("version") != "1")
				throw new ContainerizationException(2, Properties.Resources.ServiceSource_13_Message);
			if(root.GetValueOrDefault("kind") == "application")
				throw new ContainerizationException(2, string.Format(Properties.Resources.Manifest_8_Message, component.Name, "kind=application"));

			if(profile.Entries.TryGetValue("tag", out var tag) && !ImageReference.IsValidTag(tag.Value))
				throw new ContainerizationException(2, string.Format(Properties.Resources.Manifest_16_Message, path, tag.LineNumber + 1, Properties.Resources.Engine_8_Message));

			string[] permitted =
			[
				"image",
				"tag",
				"kind",
				"platforms",
				"version",
				"entrypoint",
				"command",
				"workdir",
				"user",
				"data-owner",
				"restart",
				"stop-signal",
				"health",
				"health-timeout",
				"dependencies"
			];

			foreach(var key in root.Keys)
			{
				if(!permitted.Contains(key, StringComparer.OrdinalIgnoreCase))
					throw new ContainerizationException(2, string.Format(Properties.Resources.ServiceSource_2_Message, path, key));
			}

			if(!(root.GetValueOrDefault("platforms") ?? "x64;arm64").Split(';').Contains(manifest["architecture"]))
				throw new ContainerizationException(3, string.Format(Properties.Resources.ServiceSource_3_Message, component.Name));
		}

		void ReadEnvironment(ProfileSection section)
		{
			foreach(var entry in section.Entries)
			{
				if(!component.Values.ContainsKey($"environment!{entry.Name}"))
					source.Environment.Add(entry.Name, Resolve(entry.Value) ?? "");
			}
		}

		void ReadSettings(ProfileSection section)
		{
			foreach(var parameter in section.Sections)
			{
				ReadSetting(parameter);
			}

			void ReadSetting(ProfileSection parameter)
			{
				declared.Add(parameter.Name);

				var fields = ReadFields(parameter);
				var reference = fields.GetValueOrDefault("reference");

				if(fields.TryGetValue("environment", out var managed))
					source.ManagedEnvironment.Add(managed);

				var value = ResolveValue();

				if(fields.GetValueOrDefault("required") == "true")
				{
					var missing = string.IsNullOrEmpty(value);
					if(!missing && manifest.IsPlanning)
					{
						missing = !manifest.Evaluator.TryEvaluate(value, out var evaluated, out _) || string.IsNullOrEmpty(evaluated);
					}

					if(missing)
						source.MissingSettings.Add(parameter.Name);
				}

				if(value == null)
				{
					if(manifest.IsPlanning && fields.GetValueOrDefault("required") == "true")
						source.Settings[parameter.Name] = "";
					return;
				}

				source.Settings[parameter.Name] = value;
				if(fields.TryGetValue("environment", out var environment))
					source.Environment[environment] = value;

				if(reference != null && value.Length == 0)
					return;

				var deferred = manifest.IsPlanning && ContainerManifest.HasVariables(value);
				if(!deferred && fields.TryGetValue("choices", out var choices) && !choices.Split(';').Contains(value, StringComparer.Ordinal))
					throw new ContainerizationException(2, string.Format(Properties.Resources.ServiceSource_5_Message, component.Name, parameter.Name));

				int? argumentIndex = null;
				if(fields.TryGetValue("argument", out var argument))
				{
					source.Plan.Command = [.. source.Plan.Command ?? [], argument, value];
					argumentIndex = source.Plan.Command.Length - 1;
				}

				if(reference != null && !deferred)
				{
					source.References.Add(new(
						parameter.Name,
						reference,
						fields.GetValueOrDefault("port"),
						fields.GetValueOrDefault("state", "healthy"),
						fields.GetValueOrDefault("format"),
						environment,
						argumentIndex));
				}

				string ResolveValue()
				{
					if(settings.TryGetValue(parameter.Name, out var supplied))
						return manifest.ResolveValue(supplied);
					if(fields.TryGetValue("environment", out var binding) && component.Values.TryGetValue($"environment!{binding}", out var explicitValue))
						return manifest.ResolveValue(explicitValue);

					if(fields.TryGetValue("variable", out var variable))
					{
						if(manifest.IsPlanning)
							return $"${{{variable}}}";
						if(manifest.Evaluator.TryGetVariable(variable, out var referenced))
							return Resolve(referenced?.ToString());
					}

					return Resolve(fields.GetValueOrDefault("default"));
				}
			}

			Dictionary<string, string> ReadFields(ProfileSection parameter)
			{
				var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

				foreach(var entry in parameter.Entries)
				{
					var key = entry.Name.ToLowerInvariant();
					if(key is not ("environment" or "argument" or "variable" or "default" or "required" or "choices" or "reference" or "port" or "state" or "format"))
						throw new ContainerizationException(2, string.Format(Properties.Resources.ServiceSource_4_Message, entry.Name));

					var literal = key is "reference" or "port" or "state";
					if(literal && (string.IsNullOrWhiteSpace(entry.Value) || ContainerManifest.HasVariables(entry.Value)))
						throw new ContainerizationException(2, string.Format(Properties.Resources.ServiceSource_5_Message, component.Name, $"{parameter.Name}.{key}"));

					fields.Add(key, literal || key is "default" or "format" ? entry.Value : Resolve(entry.Value));
				}

				if(fields.ContainsKey("port") && !fields.ContainsKey("reference"))
					throw new ContainerizationException(2, string.Format(Properties.Resources.ServiceSource_5_Message, component.Name, $"{parameter.Name}.port"));

				if(fields.TryGetValue("state", out var state) && (!fields.ContainsKey("reference") || state is not ("healthy" or "initialized")))
					throw new ContainerizationException(2, string.Format(Properties.Resources.ServiceSource_5_Message, component.Name, $"{parameter.Name}.state"));

				if(fields.TryGetValue("format", out var format) && (!fields.ContainsKey("reference") || string.IsNullOrWhiteSpace(format)))
					throw new ContainerizationException(2, string.Format(Properties.Resources.ServiceSource_5_Message, component.Name, $"{parameter.Name}.format"));

				return fields;
			}
		}

		void ReadPorts(ProfileSection section)
		{
			foreach(var entry in section.Entries)
			{
				var port = ParsePort(Resolve(entry.Value));
				port.Name = GetPortName(entry.Name);
				if(port.Name != "port")
					port.Host = 0;
				source.Plan.Ports.Add(port);
			}
		}

		void ReadData(ProfileSection section)
		{
			var directory = $"{Installation.Paths.GetDataPath(manifest["name"])}/{source.Plan.Id}";

			foreach(var entry in section.Entries)
			{
				ContainerManifest.ValidateIdentity(entry.Name);

				source.Plan.Mounts.Add(new()
				{
					Source = section.Entries.Count == 1 ? directory : $"{directory}/{entry.Name}",
					Target = Files.NormalizeLinuxPath(Resolve(entry.Value)),
					Owned = true,
					User = root.GetValueOrDefault("data-owner")
				});
			}
		}

		void ReadConfiguration(ProfileSection section)
		{
			foreach(var entry in section.Entries)
			{
				var input = Path.GetFullPath(Resolve(entry.Value), Path.GetDirectoryName(path));

				if(!File.Exists(input))
					throw new ContainerizationException(2, string.Format(Properties.Resources.ServiceSource_6_Message, input));

				source.AddFile(Files.NormalizeLinuxPath(entry.Name), input);
			}
		}

		string Resolve(string value) => value == null || manifest.IsPlanning ? value : ContainerManifest.Evaluate(value, manifest.Evaluator);
		string[] ParseArguments(string value) => ParseArray(value)?.Select(Resolve).ToArray();
	}

	public static string GetPortName(string name) => name == "default" ? "port" : $"{name}-port";

	// 安装配置与公共契约中的规范名称一一对应，配置本身不能扩展应用可声明的名称。
	public static Dictionary<string, Profile> LoadProfiles(string directory, IReadOnlyDictionary<string, string> names, Func<string, ContainerizationException> invalid)
	{
		var expected = names.Values.ToHashSet(StringComparer.Ordinal);
		var profiles = new Dictionary<string, Profile>(StringComparer.Ordinal);

		foreach(var path in Directory.EnumerateFiles(Find(directory, directory: true), "*.profile").Order(StringComparer.Ordinal))
		{
			var name = Path.GetFileNameWithoutExtension(path);
			if(!expected.Remove(name))
				throw invalid(name);

			Files.EnsureNoLinks(path);
			var profile = Profile.Load(path, new ProfileOptions { Directives = { ProfileDirectiveOptions.Import(ProfileDirectiveBehavior.Suppress) } });
			if(profile.Entries["aliases"] != null)
				throw invalid(name);

			profiles.Add(name, profile);
		}

		if(expected.Count > 0)
			throw invalid(expected.Order(StringComparer.Ordinal).First());

		return profiles;
	}

	public static string Find(string name, bool directory = false)
	{
		foreach(var root in _directories)
		{
			var path = Path.Combine(root, name);
			if(directory ? Directory.Exists(path) : File.Exists(path))
				return Path.GetFullPath(path);
		}

		throw new ContainerizationException(3, string.Format(Properties.Resources.ServiceSource_9_Message, name));
	}
	#endregion

	#region 私有方法
	private static Dictionary<string, string> LoadTemplates()
	{
		var templates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		var directory = Array.Find(_directories, Directory.Exists);
		if(directory == null)
			return templates;

		var options = new EnumerationOptions
		{
			MatchCasing = MatchCasing.CaseInsensitive,
			AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
			IgnoreInaccessible = false,
		};

		foreach(var path in Directory.EnumerateFiles(directory, "*.template", options))
		{
			var name = Path.GetFileNameWithoutExtension(path);
			if(ContainerBundle.IsValidIdentity(name) && !templates.TryAdd(name, path))
				throw new ContainerizationException(3, string.Format(Properties.Resources.Manifest_6_Message, Path.GetFileName(path)));
		}

		return templates;
	}

	private static string[] ParseArray(string value)
	{
		if(string.IsNullOrEmpty(value))
			return null;

		using var document = JsonDocument.Parse(value);
		return document.RootElement.GetArray(item => item.GetString() ?? throw new ContainerizationException(2, Properties.Resources.ServiceSource_10_Message)) ??
			throw new ContainerizationException(2, Properties.Resources.ServiceSource_10_Message);
	}

	private static ServicePlan.PortMapping ParsePort(string value)
	{
		var protocol = value.Split('/', 2);
		var parts = protocol[0].Split(':');

		if(parts.Length is < 2 or > 3 ||
		   !int.TryParse(parts[^1], out var target) ||
		   !int.TryParse(parts[^2], out var published) ||
		   target is < 1 or > 65535 ||
		   published is < 1 or > 65535 ||
		   protocol.Length == 2 &&
		   protocol[1] is not ("tcp" or "udp"))
			throw new ContainerizationException(2, Properties.Resources.ServiceSource_12_Message);

		if(parts.Length == 3 && (!System.Net.IPAddress.TryParse(parts[0], out var address) || address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork))
			throw new ContainerizationException(2, Properties.Resources.ServiceSource_12_Message);

		return new()
		{
			Address = parts.Length == 3 ? parts[0] : "0.0.0.0",
			Host = published,
			Container = target,
			Protocol = protocol.Length == 2 ? protocol[1] : "tcp"
		};
	}
	#endregion
}
