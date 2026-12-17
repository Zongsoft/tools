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
using System.Text.Json.Serialization;

namespace Zongsoft.Tools.Containerizer.Protocol;

partial class ServicePlan
{
	#region 嵌套类型
	/// <summary>表示服务的文件、目录或临时存储挂载。</summary>
	internal sealed class Mount
	{
		#region 公共属性
		public string Source { get; set; }
		public string Target { get; set; }
		public bool ReadOnly { get; set; }
		public bool Temporary { get; set; }
		public bool Owned { get; set; }
		public string User { get; set; }
		public string Selinux { get; set; }
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
		public bool Shared { get; set; }
		internal bool IsConfiguration => this.ReadOnly && !this.Shared;
		#endregion

		#region 公共方法
		public static string GetSharedPath(string root, string owner, string name) => $"{root}/.shared/{owner}/{name}";

		public static void ValidateShares(IEnumerable<ServicePlan> services, string root, int code)
		{
			var writers = new Dictionary<string, string>(StringComparer.Ordinal);
			foreach(var service in services)
			{
				foreach(var mount in service.Mounts)
				{
					if(!mount.Shared)
						continue;

					if(service.Kind == "application" || mount.Temporary || mount.Owned == mount.ReadOnly ||
					   mount.Selinux is not (null or "z") || string.IsNullOrEmpty(mount.Source) || (mount.ReadOnly && mount.User != null))
						throw Invalid(service, mount);

					if(mount.ReadOnly)
						continue;

					var name = mount.Source[(mount.Source.LastIndexOf('/') + 1)..];
					if(!ContainerBundle.IsValidIdentity(name) ||
					   mount.Source != GetSharedPath(root, service.Id, name) || !writers.TryAdd(mount.Source, service.Id))
						throw Invalid(service, mount);
				}
			}

			foreach(var service in services)
			{
				foreach(var mount in service.Mounts)
				{
					if(mount.Shared && mount.ReadOnly && (!writers.TryGetValue(mount.Source, out var owner) || owner == service.Id))
						throw Invalid(service, mount);
				}
			}

			ContainerizationException Invalid(ServicePlan service, Mount mount) =>
				new(code, string.Format(Properties.Resources.ServiceSource_5_Message, service.Id, $"data!{mount.Target}"));
		}
		#endregion
	}
	#endregion
}
