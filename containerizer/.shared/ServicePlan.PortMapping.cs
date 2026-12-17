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

using System.Net;
using System.Net.Sockets;
using System.Collections.Generic;

namespace Zongsoft.Tools.Containerizer.Protocol;

partial class ServicePlan
{
	#region 嵌套类型
	/// <summary>表示服务在宿主地址上的端口映射及其关联的应用绑定。</summary>
	internal sealed class PortMapping
	{
		#region 公共属性
		public string Name { get; set; }
		public int Host { get; set; }
		public int Container { get; set; }
		public string Protocol { get; set; } = "tcp";
		public string Address { get; set; } = "127.0.0.1";
		public List<BindingReference> Bindings { get; set; } = [];
		#endregion

		#region 公共方法
		public static bool Conflicts(PortMapping left, PortMapping right) =>
			left.Host == right.Host && left.Protocol == right.Protocol &&
			IPAddress.TryParse(left.Address, out var first) &&
			IPAddress.TryParse(right.Address, out var second) &&
			first.AddressFamily == second.AddressFamily &&
			(first.Equals(second) || first.Equals(GetWildcard(first)) || second.Equals(GetWildcard(second)));

		/// <summary>按宿主端口、协议和地址族检查同址或通配地址占用。</summary>
		/// <param name="ports">需要检查的端口映射。</param>
		/// <returns>存在占用冲突时返回真。</returns>
		public static bool Conflicts(IEnumerable<PortMapping> ports)
		{
			var listeners = new Dictionary<(int Host, string Protocol, AddressFamily Family), HashSet<IPAddress>>();

			foreach(var port in ports)
			{
				if(!IPAddress.TryParse(port.Address, out var address))
					continue;

				var key = (port.Host, port.Protocol, address.AddressFamily);
				if(!listeners.TryGetValue(key, out var addresses))
				{
					listeners.Add(key, [address]);
					continue;
				}

				var wildcard = GetWildcard(address);
				if(address.Equals(wildcard) || addresses.Contains(wildcard) || !addresses.Add(address))
					return true;
			}

			return false;
		}
		#endregion

		#region 私有方法
		private static IPAddress GetWildcard(IPAddress address) => address.AddressFamily == AddressFamily.InterNetwork ? IPAddress.Any : IPAddress.IPv6Any;
		#endregion

		#region 嵌套类型
		/// <summary>表示端口映射关联的应用、绑定及原始端点身份。</summary>
		internal sealed class BindingReference
		{
			public string Application { get; set; }
			public string Binding { get; set; }
			public string Endpoint { get; set; }
		}
		#endregion
	}
	#endregion
}
