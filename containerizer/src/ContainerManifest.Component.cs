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

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

partial class ContainerManifest
{
	#region 嵌套类型
	/// <summary>表示清单中的组件声明及其解析出的应用包。</summary>
	internal sealed class Component
	{
		#region 成员字段
		private string _packagePath;
		#endregion

		#region 构造函数
		public Component() { }
		public Component(PackageReader.Candidate candidate)
		{
			ArgumentNullException.ThrowIfNull(candidate);
			this.Name = candidate.Package.Name;
			this["package"] = _packagePath = candidate.Path;
			this.Package = candidate.Package;
		}
		#endregion

		#region 公共属性
		public string Name { get; init; }
		public Dictionary<string, string> Values { get; } = new(KeyComparer.Instance);
		public PackageReader.Descriptor Package { get; private set; }
		public string this[string key] { get => this.Values.GetValueOrDefault(key); set => this.Values[key] = value; }
		public IReadOnlyDictionary<string, string> Settings => ServiceSettings.Parse(this["settings"]);
		public bool IsApplication => this.IsPackage || this.IsImage;
		public bool IsPackage => this.Values.ContainsKey("package");
		public bool IsImage => this.Values.ContainsKey("image");
		#endregion

		#region 公共方法
		public Distribution ResolveUpstream(ContainerManifest manifest)
		{
			var format = this.ReadPackage().Format;
			var profile = manifest.GetDistribution(this["upstream"] ?? manifest["upstream"] ?? (format == "rpm" ? "rocky" : "debian"));

			if(format != "tar" && format != profile.Format)
				throw new ContainerizationException(2, Properties.Resources.ApplicationBuilder_1_Message);

			if(this["upstream"] != null)
				this["upstream"] = profile.Id;

			return profile;
		}

		public PackageReader.Descriptor ReadPackage()
		{
			if(this.Package == null || _packagePath != this["package"])
			{
				this.Package = PackageReader.Read(this["package"]);
				_packagePath = this["package"];
			}

			return this.Package;
		}
		#endregion

		#region 嵌套类型
		private sealed class KeyComparer : IEqualityComparer<string>
		{
			public static readonly KeyComparer Instance = new();

			// file! 和 data! 后是区分大小写的容器路径。
			public bool Equals(string left, string right) =>
				StringComparer.OrdinalIgnoreCase.Equals(left, right) && (!HasPath(left) || left.AsSpan(5).SequenceEqual(right.AsSpan(5)));

			public int GetHashCode(string value) => HasPath(value) ? string.GetHashCode(value.AsSpan(5)) : StringComparer.OrdinalIgnoreCase.GetHashCode(value);
			private static bool HasPath(string key) => key?.StartsWith("file!", StringComparison.OrdinalIgnoreCase) == true || key?.StartsWith("data!", StringComparison.OrdinalIgnoreCase) == true;
		}
		#endregion
	}
	#endregion
}
