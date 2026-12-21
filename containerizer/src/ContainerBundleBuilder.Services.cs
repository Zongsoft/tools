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
using System.Threading;
using System.Threading.Tasks;
using System.Globalization;
using System.Collections.Generic;

using Zongsoft.Terminals;
using Zongsoft.Components;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

partial class ContainerBundleBuilder
{
	#region 私有方法
	private static void CollectConfiguration(ServiceBuildContext source, string delivery)
	{
		foreach(var pair in source.Configuration)
		{
			var path = pair.Value.RelativePath ?? $"{Files.HashText(pair.Key)[..16]}/{Path.GetFileName(pair.Value.Source)}";
			var relative = $"config/{source.Plan.Id}/{path}";
			var target = Files.ResolveRelativePath(delivery, relative);
			Directory.CreateDirectory(Path.GetDirectoryName(target));

			if(!source.Component.IsApplication && Directory.Exists(pair.Value.Source))
				Files.CopyTree(pair.Value.Source, target);
			else
			{
				// 仅复制内容，避免继承 Windows 只读属性而无法清理制作目录。
				using var input = ServiceBuildContext.OpenConfiguration(pair.Value.Source);
				using var output = File.Open(target, FileMode.CreateNew, FileAccess.Write);
				input.CopyTo(output);
			}

			source.Plan.Mounts.Add(new() { Source = relative, Target = pair.Key, ReadOnly = true, Owned = true });
		}
	}

	private static void UpdateConfigurationHash(ServiceBuildContext source, string delivery)
	{
		var hashes = new List<string>();

		foreach(var mount in source.Plan.Mounts.Where(mount => mount.IsConfiguration))
		{
			var path = Files.ResolveRelativePath(delivery, mount.Source);

			if(File.Exists(path))
				hashes.Add($"{mount.Target}{Files.Hash(path)}");
			else
				hashes.AddRange(Files.EnumerateFiles(path).Order(StringComparer.Ordinal).Select(file => $"{mount.Target}/{Path.GetRelativePath(path, file).Replace('\\', '/')}{Files.Hash(file)}"));
		}

		var signature = JsonSerializer.Deserialize(JsonSerializer.Serialize(source.Plan, ProtocolJson.Default.ServicePlan), ProtocolJson.Default.ServicePlan);
		signature.Image = new() { Id = source.Plan.Image.Id, Platform = source.Plan.Image.Platform };
		signature.Template = null;
		signature.TemplateHash = null;
		signature.ConfigurationHash = null;
		var configuration = JsonSerializer.Serialize(signature, ProtocolJson.Default.ServicePlan);
		var environment = string.Join('\n', source.Environment.OrderBy(pair => pair.Key).Select(pair => $"{pair.Key}={pair.Value}"));
		source.Plan.ConfigurationHash = Files.HashText($"{configuration}{environment}{string.Join('\n', hashes)}");
	}
	#endregion
}
