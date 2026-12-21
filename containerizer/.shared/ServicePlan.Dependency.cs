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

partial class ServicePlan
{
	#region 嵌套类型
	/// <summary>服务依赖始终要求目标健康，initialized 还要求指定的升迁成功。</summary>
	internal readonly record struct Dependency(string Name, bool Initialized)
	{
		public static Dependency Parse(string text, int code)
		{
			var parts = text?.Split(':', StringSplitOptions.TrimEntries);
			if(parts == null || string.IsNullOrEmpty(parts[0]) || parts.Length > 2 || parts.Length == 2 && parts[1] is not ("healthy" or "initialized"))
				throw new ContainerizationException(code, string.Format(Properties.Resources.Dependency_Invalid_Message, text));

			return new(parts[0].ToLowerInvariant(), parts.Length == 2 && parts[1] == "initialized");
		}

		public static void Add(List<string> dependencies, string text) => Add(dependencies, Parse(text, 2), false);

		public static void Add(List<string> dependencies, Dependency dependency, bool replace)
		{
			var index = dependencies.FindIndex(item => item == dependency.Name || item == $"{dependency.Name}:initialized");

			if(index < 0)
				dependencies.Add(dependency.ToString());
			else if(replace || dependency.Initialized)
				dependencies[index] = dependency.ToString();
		}

		public override string ToString() => this.Initialized ? $"{this.Name}:initialized" : this.Name;
	}
	#endregion
}
