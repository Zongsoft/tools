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

namespace Zongsoft.Tools.Containerizer.Protocol;

internal sealed class BootstrapPlan
{
	#region 常量定义
	internal const string ENGINE = "docker";
	#endregion

	#region 公共属性
	public string Mode { get; set; } = "offline";
	public string Profile { get; set; }
	public string BaseImageReference { get; set; }
	public string EngineVersion { get; set; }
	public string ComposeVersion { get; set; }
	public string Metadata { get; set; }
	public string Repository { get; set; }
	public List<string> Requirements { get; set; } = [];
	public List<Package> Packages { get; set; } = [];
	#endregion

	#region 公共方法
	/// <summary>校验 RPM 安装请求及仓库目录，返回仓库元数据的绝对路径。</summary>
	/// <param name="directory">包含仓库的引导集合或交付目录。</param>
	/// <returns>通过校验的仓库元数据目录。</returns>
	public string ValidateRepository(string directory)
	{
		if(this.Requirements == null || this.Requirements.Count == 0 || this.Packages == null)
			throw new ContainerizationException(4, Properties.Resources.Bundle_3_Message);

		var packages = this.Packages.Select(package => package?.Name).ToHashSet(StringComparer.Ordinal);
		foreach(var name in this.Requirements)
		{
			// 删除已选包名，同时拒绝重复请求和缺失的包。
			if(string.IsNullOrEmpty(name) || !char.IsAsciiLetterOrDigit(name[0]) ||
			   name.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '_' or '+' or '-')) ||
			   !packages.Remove(name))
				throw new ContainerizationException(4, Properties.Resources.Bundle_3_Message);
		}

		var repository = Files.ResolveRelativePath(directory, this.Repository);
		if(!File.Exists(Path.Combine(repository, "repomd.xml")))
			throw new ContainerizationException(4, Properties.Resources.Bundle_3_Message);

		Files.ValidateTree(repository);
		return repository;
	}
	#endregion

	#region 嵌套类型
	internal sealed class Package
	{
		#region 公共属性
		public string Name { get; set; }
		public string Version { get; set; }
		public string Architecture { get; set; }
		public string Path { get; set; }
		public string Url { get; set; }
		public string Hash { get; set; }
		public long Length { get; set; }
		public string Dependencies { get; set; }
		#endregion
	}
	#endregion
}
