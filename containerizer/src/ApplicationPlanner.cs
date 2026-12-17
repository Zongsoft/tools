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

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

internal static partial class ApplicationPlanner
{
	#region 公共方法
	public static ServiceBuildContext Create(ContainerManifest.Component component, ContainerManifest manifest)
	{
		if(component["template"] != null || component["settings"] != null)
			throw new ContainerizationException(2, string.Format(Properties.Resources.Manifest_8_Message, component.Name, component["template"] != null ? "template" : "settings"));

		var source = new ServiceBuildContext(component)
		{
			Plan = new() { Id = component.Name.ToLowerInvariant(), Kind = "application", Restart = "unless-stopped", StopSignal = "SIGTERM", Health = new() },
		};

		ServiceOptions.ApplyEnvironment(component, source, manifest);

		if(component.IsImage)
		{
			source.Plan.Image = ImageReference.ParseApplication(component["image"]);
			source.ApplyFiles(manifest);
		}
		else
		{
			ResolveEntry(component.ReadPackage(), source);
			ConfigureBindings(source, manifest);
		}

		ConfigureHealth(source);

		return source;
	}

	public static string ResolveRuntime(ServiceBuildContext source)
	{
		var package = source.Package;
		var component = source.Component;
		var entry = source.Plan.Entrypoint.FirstOrDefault(value => value.EndsWith(".dll", StringComparison.Ordinal));

		if(entry == null)
			return null;

		var name = $"{Path.GetFileNameWithoutExtension(entry)}.runtimeconfig.json";
		var candidates = package.Texts.Where(pair => pair.Key.EndsWith($"/{name}", StringComparison.Ordinal) || pair.Key == name).ToArray();

		if(candidates.Length != 1)
			throw new ContainerizationException(2, Properties.Resources.ApplicationBuilder_9_Message);

		using var json = JsonDocument.Parse(candidates[0].Value);
		var options = json.RootElement.GetProperty("runtimeOptions");
		var frameworks = options.TryGetProperty("frameworks", out var array) ? array.EnumerateArray().ToArray() : options.TryGetProperty("framework", out var framework) ? [framework] : [];

		if(frameworks.Length == 0)
			return null;

		var selected = frameworks.OrderBy(item => item.GetProperty("name").GetString() == "Microsoft.AspNetCore.App" ? 0 : 1).First();
		var runtime = $"{(selected.GetProperty("name").GetString() == "Microsoft.AspNetCore.App" ? "aspnetcore-runtime-" : "dotnet-runtime-")}{selected.GetProperty("version").GetString()}";

		foreach(var dependency in (component["dependences"] ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(value => value.StartsWith("runtime-", StringComparison.Ordinal)))
		{
			var expected = dependency.StartsWith("runtime-aspnetcore-", StringComparison.Ordinal) ? $"aspnetcore-runtime-{dependency[18..]}" : $"dotnet-runtime-{dependency[8..]}";
			if(expected != runtime)
				throw new ContainerizationException(2, Properties.Resources.ApplicationBuilder_10_Message);
		}

		return runtime;
	}

	#endregion

	#region 私有方法
	private static void ResolveEntry(PackageReader.Descriptor package, ServiceBuildContext source)
	{
		var services = package.Texts.Where(pair => pair.Key.EndsWith(".service", StringComparison.Ordinal)).ToArray();
		if(services.Length != 1)
			throw new ContainerizationException(2, Properties.Resources.ApplicationBuilder_3_Message);

		var lines = services[0].Value.Split('\n').Select(line => line.Trim()).Where(line => line.Contains('=')).Select(line => line.Split('=', 2)).ToArray();
		var entries = lines.Where(pair => pair[0] == "ExecStart").ToArray();
		var directories = lines.Where(pair => pair[0] == "WorkingDirectory").ToArray();

		if(entries.Length != 1 || directories.Length != 1)
			throw new ContainerizationException(2, Properties.Resources.ApplicationBuilder_4_Message);

		var entry = entries[0][1];

		if(entry.IndexOfAny(['$', '%', '\\', '\'', '"', '|', '&', '\n']) >= 0)
			throw new ContainerizationException(2, Properties.Resources.ApplicationBuilder_4_Message);

		var arguments = entry.Split(' ', StringSplitOptions.RemoveEmptyEntries);
		if(arguments.Length == 0 || arguments[0].EndsWith("sh", StringComparison.Ordinal))
			throw new ContainerizationException(2, Properties.Resources.ApplicationBuilder_5_Message);

		source.Plan.Entrypoint = arguments;
		source.Plan.WorkingDirectory = Files.NormalizeLinuxPath(directories[0][1]);

		foreach(var environment in lines.Where(pair => pair[0] == "Environment"))
		{
			var pair = environment[1].Split('=', 2);
			if(pair.Length != 2 || pair[0].Any(char.IsWhiteSpace))
				throw new ContainerizationException(2, Properties.Resources.ApplicationBuilder_6_Message);

			source.Environment.TryAdd(pair[0], pair[1]);
		}

		var signal = lines.FirstOrDefault(pair => pair[0] == "KillSignal");
		if(signal != null)
			source.Plan.StopSignal = signal[1];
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
