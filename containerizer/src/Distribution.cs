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
using System.Collections.Generic;
using System.Text.RegularExpressions;

using Zongsoft.Configuration.Profiles;
using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

/// <summary>表示一个已合并版本覆盖的 Linux 发行版配置。</summary>
internal sealed partial class Distribution
{
	#region 公共属性
	public string Id { get; private init; }
	public string Format { get; private init; }
	public string Runtime { get; private init; }
	public bool Relabel { get; private init; }
	public string Repository { get; private init; }
	public string[] Engines { get; private init; }
	public string Compose { get; private init; }
	public bool IsAutomatic => this.Repository != null;
	public ContainerBundlePlan.TargetSystem Target { get; private init; }
	public string Image => this.Target.Image;
	#endregion

	#region 私有方法
	private static Distribution Resolve(Profile profile, string id, string version)
	{
		var overrides = profile.Sections["versions"];
		var evaluator = Utility.CreateEvaluator();
		evaluator.SetVariable("version", version);
		var root = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		var release = new Dictionary<string, string>(StringComparer.Ordinal);
		var bootstrap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

		Apply(profile.Entries, profile.Sections, true);
		if(overrides != null && overrides.Sections.TryGetValue(version, out var section))
			Apply(section.Entries, section.Sections, false);

		return Create(id, root, release, bootstrap);

		void Apply(ProfileEntryCollection entries, ProfileSectionCollection sections, bool common)
		{
			foreach(var entry in entries)
			{
				var key = entry.Name.ToLowerInvariant();
				if(common && key is ("versions" or "aliases"))
					continue;

				if(key is not ("name" or "format" or "manager" or "image" or "runtime" or "relabel"))
					throw Invalid(id, entry.Name);

				root[key] = Evaluate(entry);
			}

			foreach(var section in sections)
			{
				if(common && section == overrides)
					continue;

				var key = section.Name.ToLowerInvariant();
				if(section.Sections.Count != 0 || key is not ("release" or "bootstrap"))
					throw Invalid(id, section.FullName);

				foreach(var entry in section.Entries)
				{
					if(key == "release")
					{
						if(!GetFieldRegex().IsMatch(entry.Name))
							throw Invalid(id, entry.Name);

						release[entry.Name] = Evaluate(entry);
					}
					else
					{
						if(entry.Name.ToLowerInvariant() is not ("engine" or "compose" or "collection" or "repository"))
							throw Invalid(id, entry.Name);

						bootstrap[entry.Name] = Evaluate(entry);
					}
				}
			}
		}

		string Evaluate(ProfileEntry entry)
		{
			if(!evaluator.TryEvaluate(entry.Value, out var result, out _) || string.IsNullOrWhiteSpace(result))
				throw Invalid(id, entry.Name);

			return result;
		}
	}

	private static Distribution Create(string id, Dictionary<string, string> root, Dictionary<string, string> release, Dictionary<string, string> bootstrap)
	{
		var format = root.GetValueOrDefault("format");
		var manager = root.GetValueOrDefault("manager");
		var runtime = root.GetValueOrDefault("runtime", "system");
		var image = root.GetValueOrDefault("image");
		var version = release.GetValueOrDefault("VERSION_ID");

		var engines = (bootstrap.GetValueOrDefault("engine") ?? "docker-ce").Split(',', StringSplitOptions.TrimEntries);
		var compose = bootstrap.GetValueOrDefault("compose", "docker-compose-plugin");
		var collection = bootstrap.GetValueOrDefault("collection", "import");
		var repository = bootstrap.GetValueOrDefault("repository");

		if(!bool.TryParse(root.GetValueOrDefault("relabel", "true"), out var relabel))
			throw Invalid(id, "relabel");

		ValidateEnvironment();
		ValidateBootstrap();

		return new()
		{
			Id = id,
			Format = format,
			Runtime = runtime,
			Relabel = relabel,
			Repository = repository,
			Engines = engines,
			Compose = compose,
			Target = new() { Image = image, Manager = manager, Release = release },
		};

		void ValidateEnvironment()
		{
			if((format, manager) is not (("deb", "apt") or ("rpm", "dnf")))
				throw Invalid(id, "format/manager");
			if(!release.ContainsKey("ID") || version == null || !GetVersionRegex().IsMatch(version))
				throw Invalid(id, "release");
			if(runtime != "system" && (!GetRuntimeRegex().IsMatch(runtime ?? "") || runtime.StartsWith("rhel/", StringComparison.Ordinal) != (manager == "dnf")))
				throw Invalid(id, "runtime");
			if(string.IsNullOrEmpty(image) || image.StartsWith("sha256:", StringComparison.Ordinal))
				throw Invalid(id, "image");

			ImageReference.ParseApplication(image);
		}

		void ValidateBootstrap()
		{
			var packages = new HashSet<string>(StringComparer.Ordinal);
			foreach(var name in engines.Append(compose))
			{
				if(string.IsNullOrEmpty(name) || !GetPackageRegex().IsMatch(name) || !packages.Add(name))
					throw Invalid(id, "bootstrap.engine/compose");
			}

			if(collection is not ("import" or "automatic") || (collection == "automatic") != (repository != null))
				throw Invalid(id, "bootstrap.collection");
			if(repository != null && (!GetRepositoryRegex().IsMatch(repository) || engines is not ["docker-ce"] || compose != "docker-compose-plugin"))
				throw Invalid(id, "bootstrap.repository");
		}
	}

	private static ContainerizationException Invalid(string id, string key) => new(2, string.Format(Properties.Resources.Distribution_Invalid_Message, id, key));

	[GeneratedRegex(@"\A[A-Z][A-Z0-9_]*\z")]
	private static partial Regex GetFieldRegex();

	[GeneratedRegex(@"\A[a-zA-Z0-9][a-zA-Z0-9._-]*(?:\.\*)?\z")]
	private static partial Regex GetVersionRegex();

	[GeneratedRegex(@"\A(?:ubuntu|debian|rhel)/[0-9]+(?:\.[0-9]+)*\z")]
	private static partial Regex GetRuntimeRegex();

	[GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._+-]*\z")]
	private static partial Regex GetPackageRegex();

	[GeneratedRegex(@"\A[a-z][a-z0-9_-]*\z")]
	private static partial Regex GetRepositoryRegex();
	#endregion
}
