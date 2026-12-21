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
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

/// <summary>在已安装应用的文件系统或固定镜像中解析运行身份。</summary>
internal static class ApplicationUser
{
	#region 公共方法
	public static bool IsId(string value) => uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) &&
		id < uint.MaxValue && (value.Length == 1 || value[0] != '0') && value.All(char.IsAsciiDigit);

	public static bool IsNumeric(string user) => user?.Split(':') is [var uid, var gid] && IsId(uid) && IsId(gid);

	public static async Task<string> ResolveAsync(ContainerEngine engine, ServiceBuildContext source, string container, string directory, CancellationToken cancellation)
	{
		var user = source.Plan.User;
		var parts = user.Split(':');
		var accounts = await ReadAsync("passwd", 7);
		var account = Find(accounts, parts[0]);
		var groups = await ReadAsync("group", 4);
		var group = Find(groups, parts.Length == 2 ? parts[1] : account[3]);
		var identity = $"{account[2]}:{group[2]}";

		if(!IsNumeric(identity) || account[2] == "0" || group[2] == "0" ||
			source.Component["user-id"] is string expected && identity != expected)
			throw Unknown();

		source.Component["user-id"] = source.Plan.User = identity;
		return account[5];

		async Task<string[][]> ReadAsync(string file, int length)
		{
			var path = Path.Combine(directory, file);
			var result = await engine.RunProcessAsync(["cp", $"{container}:/etc/{file}", path], null, cancellation);

			if(result.ExitCode != 0 || !File.Exists(path))
				throw Unknown();

			Files.EnsureNoLinks(path);
			return File.ReadLines(path).Select(line => line.Split(':')).Where(fields => fields.Length == length).ToArray();
		}

		string[] Find(string[][] entries, string key)
		{
			var index = IsId(key) ? 2 : 0;
			var matches = entries.Where(fields => fields[index] == key).ToArray();

			if(matches.Length != 1 || !IsId(matches[0][2]) ||
				entries.Count(fields => fields[2] == matches[0][2] || fields[0] == matches[0][0]) != 1)
				throw Unknown();

			return matches[0];
		}

		ContainerizationException Unknown() => new(2, string.Format(Properties.Resources.ApplicationUser_Unknown_Message, source.Plan.Id, user));
	}
	#endregion
}
