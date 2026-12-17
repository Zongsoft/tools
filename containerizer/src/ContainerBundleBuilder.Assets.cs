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
using System.Buffers.Binary;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Globalization;
using System.Collections.Generic;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

partial class ContainerBundleBuilder
{
	#region 私有方法
	private static string FindExecutor(string architecture, string supplied)
	{
		string[] roots = [Path.Combine(AppContext.BaseDirectory, ".containerizer"), Path.Combine(AppContext.BaseDirectory, "..", "..", ".containerizer")];
		IEnumerable<string> candidates = supplied != null ? [supplied] :
			roots.Select(root => Path.GetFullPath(Path.Combine(root, $"linux-{architecture}", "containerizer")));

		foreach(var path in candidates)
		{
			if(File.Exists(path))
			{
				using var stream = File.OpenRead(path);
				if(!MatchesArchitecture(stream, architecture))
					throw new ContainerizationException(3, Properties.Resources.NodeBuilder_4_Message);

				return path;
			}
		}

		throw new ContainerizationException(3, Properties.Resources.NodeBuilder_5_Message);

		static bool MatchesArchitecture(FileStream stream, string architecture)
		{
			Span<byte> header = stackalloc byte[20];
			if(stream.Length < header.Length)
				return false;

			stream.ReadExactly(header);

			// ELF64 小端格式的 e_machine 位于文件头的第 18 字节偏移处。
			return header is [0x7F, (byte)'E', (byte)'L', (byte)'F', 2, 1, ..] &&
				BinaryPrimitives.ReadUInt16LittleEndian(header[18..]) == (architecture == "arm64" ? 183 : 62);
		}
	}

	private static string CreateImageReference(ContainerBundlePlan node, string service) => $"containerizer/{node.Project}/{service}:{Files.HashText($"{node.Version}/{node.Tag}")[..16]}";

	private static string CreateLauncher(string command) => $"#!/bin/sh\nset -eu\nbase=$(CDPATH= cd -- \"$(dirname -- \"$0\")\" && pwd -P)\nif [ \"$(id -u)\" -ne 0 ]; then printf 'Run as root.\\n' >&2; exit 3; fi\nexec \"$base/containerizer\" {command}{(command == "install" ? " \"$base\"" : " --from \"$base\"")} \"$@\"\n";

	private static string CreateInstructions(ContainerBundlePlan node, string release) => FormatInstructions(node, release, CultureInfo.InvariantCulture);

	private static string CreateInstructionsZhHans(ContainerBundlePlan node, string release) => FormatInstructions(node, release, CultureInfo.GetCultureInfo("zh-Hans"));

	private static string FormatInstructions(ContainerBundlePlan node, string release, CultureInfo culture)
	{
		var previous = CultureInfo.CurrentUICulture;

		try
		{
			CultureInfo.CurrentUICulture = culture;
			var instructions = string.Format(CultureInfo.InvariantCulture,
				Properties.Resources.NodeBuilder_Readme,
				node.Name,
				node.Version,
				node.Distribution ?? "linux",
				node.Architecture,
				string.Join(culture.Name == "zh-Hans" ? "、" : ", ", node.Services.Select(service => (service.Package?.Version ?? service.Image.SourceTag) is { } version ? $"{service.Id}@{version}" : service.Id)),
				string.Join(culture.Name == "zh-Hans" ? "、" : ", ", node.Migrations.Select(migration => migration.Version)),
				release);

			return node.Bootstrap.Mode == "existing" ? $"{instructions}\n{Properties.Resources.DockerHost_ExistingEngine_Message}\n" : instructions;
		}
		finally
		{
			CultureInfo.CurrentUICulture = previous;
		}
	}
	#endregion
}
