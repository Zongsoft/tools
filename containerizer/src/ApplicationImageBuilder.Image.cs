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
using System.Text;
using System.Text.Json;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

partial class ApplicationImageBuilder
{
	#region 私有方法
	private static StringBuilder PrepareImage(ServiceBuildContext source, string directory)
	{
		var filename = Path.GetFileName(source.Package.Path);
		var nativeInstall = source.Package.Format switch
		{
			"deb" => $"apt-get update && apt-get install -y --no-install-recommends {ShellUtility.QuoteArgument($"/input/{filename}")}",
			"rpm" => $"dnf install -y {ShellUtility.QuoteArgument($"/input/{filename}")}",
			_ => $"sh {ShellUtility.QuoteArgument($"/input/{filename[..^7]}.sh")}",
		};

		var root = Files.NormalizeLinuxPath(source.Plan.WorkingDirectory);
		var dockerfile = new StringBuilder()
			.AppendLine("FROM scratch AS installed")
			.AppendLine("ADD runtime.tar /")
			.AppendLine(File.ReadAllText(Path.Combine(directory, "runtime.env")))
			.AppendLine("ENV HOSTER_WEB_ACTIVATION=0")
			.AppendLine("COPY input/ /input/");

		if(source.Plan.User != null)
		{
			File.Copy(TemplateCatalog.Find("application-user.sh"), Path.Combine(directory, "application-user.sh"));
			dockerfile.AppendLine("COPY application-user.sh /input/.containerizer/application-user.sh")
				.AppendLine(Run(["sh", "/input/.containerizer/application-user.sh", "check", .. source.WritableDirectories]));
		}

		dockerfile.AppendLine($"RUN {nativeInstall}");

		dockerfile.Append("RUN rm -rf /input /tmp/* /var/tmp/* /var/log/* /var/cache/apt/* /var/lib/apt/lists/* /var/cache/dnf/* /var/lib/rpm /usr/lib/sysimage/rpm /var/lib/dpkg/info /etc/systemd/system /usr/lib/systemd/system; ")
			.AppendLine($"find {ShellUtility.QuoteArgument(root)} -type f \\( -name '*.log' -o -name '*.bak' -o -name '*.old' \\) -delete");

		return dockerfile;
	}

	private static void PrepareFinalImage(StringBuilder dockerfile, ServiceBuildContext source, string directory, string home)
	{
		var plan = source.Plan;

		if(plan.User != null)
		{
			var mode = home == null && plan.User != "0:0" ? "create" : "existing";
			dockerfile.AppendLine("COPY application-user.sh /input/.containerizer/application-user.sh")
				.AppendLine(Run(["sh", "/input/.containerizer/application-user.sh", mode, plan.User, .. source.WritableDirectories]))
				.AppendLine("RUN rm -rf /input");
		}

		dockerfile.AppendLine("FROM scratch AS final")
			.AppendLine("COPY --from=installed / /");

		if(!string.IsNullOrEmpty(source.Runtime?.Environment))
			dockerfile.AppendLine(source.Runtime.Environment);

		dockerfile.AppendLine($"WORKDIR {plan.WorkingDirectory}");

		if(plan.User != null)
		{
			home ??= plan.User == "0:0" ? "/root" : "/home/app";

			if(!Files.IsLinuxPath(home) || home.Any(character => char.IsControl(character) || character is '$' or '"'))
				throw new ContainerizationException(2, string.Format(Properties.Resources.ApplicationUser_Invalid_Message, plan.Id, "HOME"));

			dockerfile.AppendLine($"ENV HOME=\"{home}\"")
				.AppendLine($"USER {plan.User}");
		}

		if(plan.User != null || source.Runtime != null || source.Libraries?.Interpreter != null)
		{
			// 只按最终 PATH 查找普通可执行文件，避免 Shell 内建命令遮蔽同名程序。
			// 在最终身份下检查入口、工作目录和可写目录，不启动应用。
			const string CHECK = """
				set -eu
				fail() { echo "containerizer-user: missing or inaccessible: $1" >&2; exit 1; }
				test -x . && test -r . || fail "$PWD"
				case "$1" in
					/*) program=$1 ;;
					*)
						paths=$4:
						program=
						while [ -n "$paths" ]; do
							dir=${paths%%:*}
							paths=${paths#*:}
							candidate=${dir:-.}/$1
							if [ -f "$candidate" ] && [ -x "$candidate" ]; then
								program=$candidate
								break
							fi
						done
						;;
				esac
				test -f "$program" && test -x "$program" || fail "$1"
				for file in "$2" "$7"; do
					if [ -n "$file" ]; then test -f "$file" && test -r "$file" || fail "$file"; fi
				done
				if [ -n "$3" ]; then test "$program" -ef "$3" || fail "$1"; fi
				if [ -n "$5" ]; then test "$5/dotnet" -ef /usr/bin/dotnet || fail "$5"; fi
				if [ -n "$6" ]; then
					test -r "$program" || fail "$program"
					test -f "$6" && test -x "$6" || fail "$6"
				fi
				shift 7
				for dir do test -r "$dir" && test -w "$dir" && test -x "$dir" || fail "$dir"; done
				""";
			var runtime = source.Runtime;
			var entry = source.Entry;
			var executable = runtime != null && entry?.IsAppHost != true ? runtime.Executable : entry?.Program ?? "";
			var configuration = runtime?.Definition.Framework == null ? "" : entry.FrameworkConfiguration;
			var root = runtime?.Definition.Framework == null ? "" : source.Environment.GetValueOrDefault(
				"DOTNET_ROOT_" + source.Package.Architecture.ToUpperInvariant(), source.Environment.GetValueOrDefault("DOTNET_ROOT", ""));

			dockerfile.AppendLine(Run(["/bin/sh", "-c", CHECK.ReplaceLineEndings("\n"), "check", plan.Entrypoint[0], entry?.File ?? "", executable,
				source.SearchPath, root, source.Libraries?.Interpreter ?? "", configuration, .. source.WritableDirectories]));
		}

		dockerfile.AppendLine($"ENTRYPOINT {JsonSerializer.Serialize(plan.Entrypoint)}");
		Files.Write(Path.Combine(directory, "Dockerfile"), dockerfile.ToString(), true);
	}

	private static string Run(string[] arguments) => $"RUN {JsonSerializer.Serialize(arguments)}";
	#endregion
}
