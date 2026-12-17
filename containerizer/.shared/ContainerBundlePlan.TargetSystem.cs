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
using System.Collections.Generic;

namespace Zongsoft.Tools.Containerizer.Protocol;

partial class ContainerBundlePlan
{
	#region 公共方法
	public bool MatchesDistribution(IReadOnlyDictionary<string, string> release) => this.Target?.Matches(release) ?? (this.Distribution == null && this.Bootstrap?.Mode == "existing");
	#endregion

	#region 嵌套类型
	/// <summary>表示交付目标的系统标识、包管理器和预演镜像。</summary>
	internal sealed class TargetSystem
	{
		public string Manager { get; set; }
		public string Image { get; set; }
		public Dictionary<string, string> Release { get; set; } = new(StringComparer.Ordinal);

		public static Dictionary<string, string> ReadRelease(IEnumerable<string> lines)
		{
			var release = new Dictionary<string, string>(StringComparer.Ordinal);

			foreach(var text in lines)
			{
				var line = text.Trim();
				var index = line.IndexOf('=');

				if(index > 0 && !line.StartsWith('#'))
					release[line[..index]] = line[(index + 1)..].Trim('"', '\'');
			}

			return release;
		}

		public bool Matches(IReadOnlyDictionary<string, string> release)
		{
			foreach(var (name, expected) in this.Release)
			{
				if(!release.TryGetValue(name, out var actual) || string.IsNullOrEmpty(actual))
					return false;

				if(name == "VERSION_ID" && expected.EndsWith(".*", StringComparison.Ordinal))
				{
					if(actual != expected[..^2] && !actual.StartsWith(expected[..^1], StringComparison.Ordinal))
						return false;
				}
				else if(actual != expected)
					return false;
			}

			return true;
		}
	}
	#endregion
}
