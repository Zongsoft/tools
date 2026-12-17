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
using System.Collections.Generic;

using Zongsoft.Components;
using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

internal static class ManifestFactory
{
	#region 公共方法
	public static ContainerManifest Create(CommandContext context, bool planning = false, bool make = false)
	{
		var initialEvaluator = Utility.CreateEvaluator(context);
		var options = context.Options;
		var arguments = context.Arguments.ToArray();
		var start = options.Contains("source") ? Path.GetFullPath(ContainerManifest.Evaluate(options.GetValue<string>("source"), initialEvaluator)) : Environment.CurrentDirectory;
		var manifests = arguments.Where(argument => argument.EndsWith(".container", StringComparison.OrdinalIgnoreCase)).ToArray();

		if(manifests.Length > 0 && (manifests.Length != 1 || arguments.Length != 1))
			throw new ContainerizationException(2, Properties.Resources.Manifest_1_Message);

		if(make && manifests.Length != 1)
			throw new ContainerizationException(2, Properties.Resources.Make_Input_Message);
		if(manifests.Length == 1 && options.Keys.Any(key => key is not ("version" or "source" or "output" or "engine" or "refresh")))
			throw new ContainerizationException(2, Properties.Resources.Make_Options_Message);

		var result = manifests.Length == 1 ? ContainerManifest.Read(Path.GetFullPath(manifests[0], start), planning, Utility.CreateEvaluator(context, start)) : new ContainerManifest(planning);

		if(!options.Contains("source") && !string.IsNullOrEmpty(result["source"]))
			start = Path.GetFullPath(result.IsComplete ? result["source"] : ContainerManifest.Evaluate(result["source"], initialEvaluator), result.SourceBaseDirectory ?? Path.GetDirectoryName(result.InputPath));
		if(!Directory.Exists(start))
			throw new ContainerizationException(2, string.Format(Properties.Resources.Manifest_2_Message, start));

		var evaluator = Utility.CreateEvaluator(context, start);
		evaluator.SetVariable("source", start.Replace('\\', '/'));

		ApplyOptions();
		SelectVersion();
		ResolveComponents();
		ReadArguments();
		SelectMigrations();

		result.Evaluator = evaluator;
		result.Evaluator.Providers.Insert(0, global::Zongsoft.Common.Variables.Wrap(result.Root));

		result.ApplyDefaults(result.InputPath != null ? new ServiceDefaults() : ServiceDefaults.Read(Path.Combine(result["output"], ".settings")));
		result.Normalize();

		return result;

		void ApplyOptions()
		{
			foreach(var key in ContainerManifest.RootKeys)
			{
				if(options.Contains(key))
					result[key] = options.GetValue<string>(key);
				if(result.Root.ContainsKey(key) && (!result.IsComplete || options.Contains(key)))
					result[key] = ContainerManifest.Evaluate(result[key], evaluator);
			}

			result["source"] = start.Replace('\\', '/');
			result["output"] = Path.GetFullPath(string.IsNullOrEmpty(result["output"]) ? "." : result["output"], start).Replace('\\', '/');
			result["architecture"] = Normalize(result["architecture"], "x64");
			result["engine"] = Normalize(result["engine"], ContainerEngine.AUTO);
			result["imaging"] = Normalize(result["imaging"], "offline");

			var hasDistribution = result["distribution"] != null;
			result["bootstrap"] = Normalize(result["bootstrap"], hasDistribution ? "offline" : "existing");

			if(hasDistribution || result["bootstrap"] != "existing")
				result["distribution"] = result.GetDistribution(result["distribution"]).Id;
			if(result["upstream"] != null)
				result["upstream"] = result.GetDistribution(result["upstream"]).Id;

			ContainerManifest.ValidateIdentity(result["name"]);

			if(!string.IsNullOrEmpty(result["tag"]))
				ContainerManifest.ValidateIdentity(result["tag"]);

			if(result["architecture"] is not ("x64" or "arm64") ||
			   result["imaging"] is not ("online" or "offline") ||
			   result["bootstrap"] is not ("online" or "offline" or "existing") ||
			   result["engine"] is not (ContainerEngine.AUTO or ContainerEngine.DOCKER or ContainerEngine.PODMAN))
				throw new ContainerizationException(2, Properties.Resources.Manifest_3_Message);

			static string Normalize(string value, string fallback) => string.IsNullOrEmpty(value) ? fallback : value.ToLowerInvariant();
		}

		void SelectVersion()
		{
			var automatic = string.IsNullOrEmpty(result["version"]);
			result["version"] = automatic ? ContainerManifest.GetDateVersion(DateTime.Today) : result["version"];
			var releaseVersion = ContainerManifest.ParseVersionNumber(result["version"]);

			for(int suffix = 1; ReleaseExists(result); suffix++)
			{
				if(!automatic)
					throw new ContainerizationException(2, Properties.Resources.Manifest_4_Message);

				result["version"] = new Versioning.Version.Number(releaseVersion.Major, releaseVersion.Minor, releaseVersion.Patch, checked((ushort)suffix)).ToString();
			}
		}

		void ResolveComponents()
		{
			foreach(var component in result.Components)
			{
				if(!result.IsComplete)
				{
					foreach(var key in component.Values.Keys.ToArray())
					{
						if(key != "settings" && !key.StartsWith("environment!", StringComparison.OrdinalIgnoreCase))
							component[key] = ContainerManifest.Evaluate(component[key], evaluator);
					}
				}
			}

			foreach(var migration in result.Migrations)
				migration.Archive = result.ResolvePath(result.IsComplete ? migration.Archive : ContainerManifest.Evaluate(migration.Archive, evaluator));
		}

		void ReadArguments()
		{
			if(manifests.Length == 0)
			{
				foreach(var argument in arguments)
				{
					var value = ContainerManifest.Evaluate(argument, evaluator);
					var parts = value.Split('@', 2);
					ContainerManifest.Component component;

					if(!value.Contains('/') && !value.Contains('\\') && TemplateCatalog.Contains(parts[0]))
					{
						component = new() { Name = parts[0].ToLowerInvariant() };
						if(parts.Length == 2)
							component["tag"] = parts[1];
					}
					else
					{
						var input = result.ResolvePath(value);
						var package = PackageReader.Select(input, result["name"], result["upstream"] == null ? null : result.GetDistribution(result["upstream"]).Format, result["architecture"]);
						component = new(package);
					}

					result.Components.Add(component);
				}
			}
		}

		void SelectMigrations()
		{
			if(options.Contains("migration"))
			{
				if(result.Migrations.Any(item => item.IsExplicit))
					throw new ContainerizationException(2, Properties.Resources.Dependency_Override_Message);

				result.Migrations.Clear();
				var migration = ContainerManifest.Evaluate(options.GetValue<string>("migration"), evaluator);

				if(!string.IsNullOrEmpty(migration))
					result.Migrations.AddRange(MigrationInput.Select(result.ResolvePath(migration), result["name"], result["architecture"]).Select(path => new ContainerBundlePlan.Migration { Archive = path }));
			}
		}
	}
	#endregion

	#region 私有方法
	private static bool ReleaseExists(ContainerManifest manifest) =>
		File.Exists(Path.Combine(manifest["output"], $"{manifest.ReleaseName}.tar.gz")) ||
		File.Exists(manifest.ManifestPath) &&
		(manifest.IsPlanning || manifest.InputPath == null || !BuildStorage.IsSamePath(manifest.InputPath, manifest.ManifestPath));
	#endregion
}
