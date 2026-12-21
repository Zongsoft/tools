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

namespace Zongsoft.Tools.Packager;

partial class Scriptor
{
	internal sealed class Systemd(Package package) : IScriptor
	{
		private readonly Package _package = package ?? throw new ArgumentNullException(nameof(package));

		public void Script()
		{
			var source = _package.Options.Source;
			var scripts = _package.Options.Script;
			var installing = TextSource.Read(source, scripts.Installing, _package.Options);
			var installed = TextSource.Read(source, scripts.Installed, _package.Options);
			var uninstalling = TextSource.Read(source, scripts.Uninstalling, _package.Options);
			var uninstalled = TextSource.Read(source, scripts.Uninstalled, _package.Options);
			var host = _package.Host ??= ApplicationHost.Resolve(_package);
			var web = Web.Installation.CreateScripts(_package);

			if(host.Kind == ApplicationHost.HostKind.None)
			{
				ScriptWithoutService();
				return;
			}

			var serviceName = host.ServiceName;
			if(host.Kind == ApplicationHost.HostKind.Existing)
				_package.Entries.AddServiceFile(host.ServiceSource, serviceName);
			else
				_package.Entries.AddGeneratedContent(serviceName, GenerateDaemon(host, _package), Utility.Unix.Mode644);

			var servicePath = $"{_package.InstallPath}/{serviceName}";
			var serviceLink = $"/etc/systemd/system/{serviceName}";

			PrepareInstalling();
			var migrationPreparation = PrepareMigration();
			PrepareUninstalling();

			_package.Scripts = new(
				Combine(Migration.ContextScript(_package), this.ReadFiles(source, scripts.PreInstalling), installing, Migration.InvalidateScript(_package), this.ReadFiles(source, scripts.PostInstalling)),
				Combine(Migration.ContextScript(_package), Migration.InvalidateScript(_package), this.ReadFiles(source, scripts.PreInstalled), migrationPreparation, Migration.ApplyScript(_package), installed, web.Activate, this.ReadFiles(source, scripts.PostInstalled)),
				Combine(this.ReadFiles(source, scripts.PreUninstalling), web.Deactivate, uninstalling, this.ReadFiles(source, scripts.PostUninstalling)),
				Combine(this.ReadFiles(source, scripts.PreUninstalled), _package.Migration == null ? null : $"rm -f '/etc/systemd/system/{serviceName}.d/20-packager-migration.conf'", uninstalled, web.Cleanup, this.ReadFiles(source, scripts.PostUninstalled)), web.Delivered);

			void ScriptWithoutService()
			{
				if(string.IsNullOrWhiteSpace(installing))
					installing = ":";

				if(string.IsNullOrWhiteSpace(installed))
					installed = ":";

				if(string.IsNullOrWhiteSpace(uninstalling))
					uninstalling = ":";

				if(string.IsNullOrWhiteSpace(uninstalled))
					uninstalled = _package is Package.Tar ? ":" : $$"""
					rm -rf '{{_package.InstallPath}}'
					""";

				_package.Scripts = new(
					Combine(Migration.ContextScript(_package), this.ReadFiles(source, scripts.PreInstalling), installing, Migration.InvalidateScript(_package), this.ReadFiles(source, scripts.PostInstalling)),
					Combine(Migration.ContextScript(_package), Migration.InvalidateScript(_package), this.ReadFiles(source, scripts.PreInstalled), Migration.ApplyScript(_package), installed, web.Activate, this.ReadFiles(source, scripts.PostInstalled)),
					Combine(this.ReadFiles(source, scripts.PreUninstalling), web.Deactivate, uninstalling, this.ReadFiles(source, scripts.PostUninstalling)),
					Combine(this.ReadFiles(source, scripts.PreUninstalled), uninstalled, web.Cleanup, this.ReadFiles(source, scripts.PostUninstalled)), web.Delivered);
			}

			void PrepareInstalling()
			{
				if(string.IsNullOrWhiteSpace(installing))
					installing = $$"""
					if command -v systemctl >/dev/null 2>&1; then
						systemctl stop '{{serviceName}}' >/dev/null 2>&1 || true
					fi
					""";

				if(_package.Migration != null && string.IsNullOrWhiteSpace(scripts.Installing))
					installing = $$"""
					if command -v systemctl >/dev/null 2>&1 && [ -d /run/systemd/system ]; then
						if [ "$(systemctl show --property=LoadState --value '{{serviceName}}')" != not-found ]; then
							systemctl stop '{{serviceName}}'
						fi
					fi
					""";

				if(string.IsNullOrWhiteSpace(installed))
					installed = $$"""
					install -d /etc/systemd/system
					ln -sfn '{{servicePath}}' '{{serviceLink}}'
					if command -v systemctl >/dev/null 2>&1; then
						systemctl daemon-reload >/dev/null 2>&1 || true
						systemctl enable '{{serviceName}}' >/dev/null 2>&1 || true
						systemctl start '{{serviceName}}' >/dev/null 2>&1 || true
					fi
					""";
			}

			string PrepareMigration()
			{
				string migrationPreparation = null;
				if(_package.Migration != null)
				{
					migrationPreparation = $$"""
					install -d '/etc/systemd/system/{{serviceName}}.d'
					printf '[Service]\nExecStartPre=/bin/sh "%s/.migration/{{Path.GetFileName(_package.Migration.Script)}}" check "{{Migration.StateDirectory(_package)}}"\n' "$PACK_INSTALL_PATH" > '/etc/systemd/system/{{serviceName}}.d/20-packager-migration.conf'
					chmod 0644 '/etc/systemd/system/{{serviceName}}.d/20-packager-migration.conf'
					ln -sfn "$PACK_INSTALL_PATH/{{serviceName}}" '{{serviceLink}}'
					if command -v systemctl >/dev/null 2>&1 && [ -d /run/systemd/system ]; then
						systemctl daemon-reload
					fi
					""";

					if(string.IsNullOrWhiteSpace(scripts.Installed))
						installed = $$"""
						if command -v systemctl >/dev/null 2>&1 && [ -d /run/systemd/system ]; then
							systemctl enable '{{serviceName}}'
							systemctl start '{{serviceName}}'
						fi
						""";
				}

				return migrationPreparation;
			}

			void PrepareUninstalling()
			{
				if(string.IsNullOrWhiteSpace(uninstalling))
					uninstalling = $$"""
					if command -v systemctl >/dev/null 2>&1; then
						systemctl disable '{{serviceName}}' >/dev/null 2>&1 || true
						systemctl stop '{{serviceName}}' >/dev/null 2>&1 || true
					fi
					""";

				if(string.IsNullOrWhiteSpace(uninstalled))
					uninstalled = _package is Package.Tar ? $$"""
						rm -f '{{serviceLink}}'
						if command -v systemctl >/dev/null 2>&1; then
							systemctl daemon-reload >/dev/null 2>&1 || true
						fi
						""" : $$"""
						rm -f '{{serviceLink}}'
						if command -v systemctl >/dev/null 2>&1; then
							systemctl daemon-reload >/dev/null 2>&1 || true
						fi
						rm -rf '{{_package.InstallPath}}'
						""";
			}
		}

		string[] ReadFiles(string source, string paths)
		{
			if(string.IsNullOrWhiteSpace(paths))
				return [];

			return paths
				.Split([';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
				.Select(path => TextSource.Read(source, path, _package.Options, true))
				.Where(script => !string.IsNullOrWhiteSpace(script))
				.ToArray();
		}

		static string Combine(params object[] scripts)
		{
			if(scripts == null || scripts.Length == 0)
				return null;

			var items = scripts
				.SelectMany(script => script switch
				{
					null => [],
					string text => [text],
					string[] values => values,
					IEnumerable<string> values => values,
					_ => [script.ToString()],
				})
				.Where(script => !string.IsNullOrWhiteSpace(script))
				.Select(script => script.Trim())
				.ToArray();

			return items.Length == 0 ? null : string.Join(Environment.NewLine + Environment.NewLine, items);
		}

		static string GenerateDaemon(ApplicationHost application, Package package)
		{
			var environments = new List<string>();
			if(application.IsAutomatic)
				environments.Add("Environment=DOTNET_NOLOGO=true");

			foreach(var name in package.Options.Daemon.Environments)
			{
				if(!ApplicationDocument.IsEnvironmentName(name))
					throw ApplicationDocument.Invalid("service", "Environment=NAME=value");

				var value = package.Options[name];
				if(value == null)
					continue;

				if(!ApplicationDocument.IsEnvironmentValue(value))
					throw ApplicationDocument.Invalid("service", "Environment=NAME=value");

				// systemd 对整项去引号，并将 %% 还原成字面百分号。
				value = value.Replace("%", "%%");
				if(value.IndexOfAny([' ', '=', '\\', '\'', '"']) >= 0)
				{
					value = value.Replace("\\", "\\\\").Replace("\"", "\\\"");
					environments.Add($"Environment=\"{name}={value}\"");
				}
				else
					environments.Add($"Environment={name}={value}");
			}

			var environment = environments.Count == 0 ? "" : string.Join('\n', environments) + "\n\n";
			return $"""
			[Unit]
			Description={(string.IsNullOrEmpty(package.Title) ? package.Name : package.Title)}

			[Service]
			Type=simple
			WorkingDirectory={application.WorkingDirectory}
			ExecStartPre=mkdir -p {application.WorkingDirectory}/logs
			ExecStart={application.Command}
			Restart=on-failure
			RestartSec=10
			KillSignal={(application.IsAutomatic ? "SIGINT" : "SIGTERM")}
			SyslogIdentifier={package.PackageIdentity}
			DynamicUser=no
			PrivateTmp=no
			ReadWritePaths={package.InstallPath} {application.WorkingDirectory}/logs /tmp

			{environment}[Install]
			WantedBy=multi-user.target

			""".ReplaceLineEndings("\n");
		}
	}
}
