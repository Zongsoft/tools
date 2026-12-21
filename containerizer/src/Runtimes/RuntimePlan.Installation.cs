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

namespace Zongsoft.Tools.Containerizer;

internal sealed partial class RuntimePlan
{
	#region 公共方法
	public static string GetRecipe(Distribution distribution, RuntimePlan runtime, LibraryPlan libraries, bool restorePatch = false)
	{
		var probes = runtime?.Minimum == null || distribution.Format != "deb" || distribution.Runtime == "system";
		var install = runtime == null ? "" : runtime.Release != null ? runtime.GetArchiveInstallCommand(distribution) : runtime.GetFrameworkInstallCommand(distribution, restorePatch);
		var packages = GetLibraryInstallCommand(distribution, libraries, probes);
		return $"{GetProbeInstallCommand(distribution, probes)}{packages}{install}rm -rf /tmp/* /var/tmp/* /var/log/* /var/cache/apt/* /var/cache/dnf/*";
	}
	#endregion

	#region 私有方法
	private static string GetLibraryInstallCommand(Distribution distribution, LibraryPlan libraries, bool updated)
	{
		if(libraries == null || libraries.Packages.Length == 0)
			return string.Empty;

		// 软件包名全部来自受信的库配置。底图已安装的库交由最终 ELF 校验，不主动升级。
		if(distribution.Format == "deb")
			return $"{(updated ? "" : "apt-get update && ")}apt-get install -y --no-install-recommends --no-upgrade {libraries.Packages} && ";

		return $"(missing=''; for package in {libraries.Packages}; do rpm -q \"$package\" >/dev/null 2>&1 || missing=\"$missing $package\"; done; " +
			"test -z \"$missing\" || dnf install -y $missing) && ";
	}

	private static string GetProbeInstallCommand(Distribution distribution, bool required)
	{
		if(!required)
			return string.Empty;

		if(distribution.Format == "deb")
			return "apt-get update && apt-get install -y --no-install-recommends ca-certificates curl && ";

		return "dnf install -y ca-certificates && (command -v curl >/dev/null 2>&1 || dnf install -y curl-minimal) && ";
	}

	private string GetFrameworkInstallCommand(Distribution distribution, bool restorePatch)
	{
		var number = this.Minimum;
		var repository = distribution.Runtime;
		var locked = restorePatch && this.HasLockedFrameworks;
		var packages = new List<string>(_frameworks.Length);
		var setup = string.Empty;

		// 首次安装主框架和所有禁用补丁前滚的框架，回放时在同一事务中请求全部锁定补丁。
		for(int i = 0; i < _frameworks.Length; i++)
		{
			var framework = _frameworks[i];
			var version = locked ? framework.Locked : framework.RequiredPatch;
			if(i > 0 && version == null)
				continue;

			var name = $"{framework.Definition.Package}-{framework.Minimum.ToString(2)}";
			if(version == null)
				packages.Add(name);
			else if(distribution.Format == "deb")
			{
				// 只锁定运行时补丁，发行版的软件包修订号可以不同。
				var patch = version.ToString().Replace(".", "[.]", StringComparison.Ordinal);
				setup += $"revision{i}=$(apt-cache madison {name} | awk '$3 ~ /^([0-9]+:)?{patch}([-+~]|$)/ {{ print $3; exit }}') && test -n \"$revision{i}\" && ";
				packages.Add($"{name}=\"$revision{i}\"");
			}
			else
				packages.Add($"'{name}-{version}-*'");
		}

		if(distribution.Format == "deb")
		{
			var feed = repository switch
			{
				"system" => "",
				_ when repository.StartsWith("ubuntu/", StringComparison.Ordinal) && number.Major >= 9 =>
					"apt-get update && apt-get install -y --no-install-recommends ca-certificates curl gnupg software-properties-common && add-apt-repository -y ppa:dotnet/backports && apt-get update && ",
				_ => $"apt-get update && apt-get install -y ca-certificates curl && curl -fsSL https://packages.microsoft.com/config/{repository}/packages-microsoft-prod.deb -o /tmp/microsoft.deb && dpkg -i /tmp/microsoft.deb && apt-get update && ",
			};

			return $"{feed}{setup}apt-get install -y --no-install-recommends {string.Join(' ', packages)} && ";
		}

		var configure = repository == "system" ? "" :
			$"rpm --import https://packages.microsoft.com/keys/microsoft.asc && rpm -U https://packages.microsoft.com/config/{repository}/packages-microsoft-prod.rpm && ";

		return $"{configure}dnf install -y {string.Join(' ', packages)} && ";
	}

	private string GetArchiveInstallCommand(Distribution distribution)
	{
		var libraries = distribution.Format == "deb" ?
			"apt-get install -y --no-install-recommends tar gzip" :
			"dnf install -y tar gzip";
		var directory = ShellUtility.QuoteArgument(this.Definition.Directory);
		var executable = ShellUtility.QuoteArgument(this.Definition.Executable);
		// 发行版工具可能依赖系统 Python。内置 Python 仅通过独立目录和 PATH 提供。
		var link = this.Python == null ? $"(test -e /usr/bin/{executable} || ln -s {directory}/bin/{executable} /usr/bin/{executable}) && " : "";
		return $"{libraries} && curl -fsSL --proto '=https' --proto-redir '=https' {ShellUtility.QuoteArgument(this.Release.Url)} -o /tmp/runtime.tar.gz && " +
			$"echo '{this.Release.Hash}  /tmp/runtime.tar.gz' | sha256sum -c - && " +
			$"mkdir -p /opt && mkdir {directory} && tar -xzf /tmp/runtime.tar.gz --strip-components=1 --no-same-owner -C {directory} && " +
			$"test -x {directory}/bin/{executable} && {link}";
	}
	#endregion
}
