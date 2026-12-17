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
using System.Text.RegularExpressions;
using System.Collections.Generic;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

partial class WebIngress
{
	private static void ValidateFiles(ContainerManifest manifest, ServiceBuildContext ingress, IEnumerable<ServiceBuildContext> applications)
	{
		ingress.ApplyFiles(manifest);

		foreach(var application in applications.Where(application => application.Package.Web.Hoster == ingress.Plan.Id))
		{
			RenderTemplate(application, path =>
			{
				var owned = FindOwnedFile(application, path);

				if(owned == null && !ingress.Configuration.ContainsKey(ServiceBuildContext.NormalizeTarget(path, application.Plan.Id)))
					throw WebPackage.CreateException(application.Plan.Id, path);

				return owned == null ? path : GetResourceTarget(application, owned);
			});
		}
	}

	internal static void Render(IReadOnlyList<ServiceBuildContext> sources, string workspace)
	{
		foreach(var ingress in sources.Where(source => source.Plan.Template == "nginx" && source.Plan.Web.Count > 0))
		{
			var directory = Path.Combine(workspace, "web", ingress.Plan.Id);
			Files.CreatePrivateDirectory(directory);
			var main = new StringBuilder("events {}\nhttp {\n\tinclude /etc/nginx/mime.types;\n");

			foreach(var application in sources.Where(source => source.Package?.Web?.Hoster == ingress.Plan.Id).OrderBy(source => source.Plan.Id, StringComparer.Ordinal))
			{
				var extraction = new Dictionary<string, string>(StringComparer.Ordinal);
				var text = RenderTemplate(application, path =>
				{
					var owned = FindOwnedFile(application, path);
					if(owned == null)
						return path;

					if(!extraction.TryGetValue(owned, out var local))
					{
						local = Path.Combine(directory, Files.HashText(application.Plan.Id + "/" + owned));
						extraction.Add(owned, local);
						ingress.AddFile(GetResourceTarget(application, owned), local);
					}

					return GetResourceTarget(application, owned);
				});

				var component = application.Component;

				if(extraction.Count > 0)
				{
					PackageReader.Read(component["package"], extraction);
					if(extraction.Values.Any(path => !File.Exists(path)))
						throw WebPackage.CreateException(application.Plan.Id, "file");
				}

				var target = $"/etc/nginx/containerizer/{application.Plan.Id}.conf";
				var file = Path.Combine(directory, "sites", application.Plan.Id + ".conf");
				Files.Write(file, text);
				ingress.AddFile(target, file, $"sites/{application.Plan.Id}.conf");
				main.Append("\tinclude ").Append(target).Append(";\n");
			}

			main.Append("}\n");
			var configuration = Path.Combine(directory, "nginx.conf");
			Files.Write(configuration, main.ToString());
			ingress.AddFile("/etc/nginx/nginx.conf", configuration, "nginx.conf");
		}
	}

	private static string FindOwnedFile(ServiceBuildContext application, string path)
	{
		var target = path.StartsWith("./", StringComparison.Ordinal) ? application.Package.Web.Root + "/" + path[2..] : path;
		ServiceBuildContext.NormalizeTarget(target, application.Plan.Id);

		if(application.Package.Entries.TryGetValue(target, out var regular))
		{
			if(!regular || application.Package.Links.Any(link => target.StartsWith(link + "/", StringComparison.Ordinal)))
				throw WebPackage.CreateException(application.Plan.Id, path);

			return target;
		}

		if(path.StartsWith("./", StringComparison.Ordinal))
			throw WebPackage.CreateException(application.Plan.Id, path);

		return null;
	}

	private static string GetResourceTarget(ServiceBuildContext application, string path) => $"/etc/nginx/containerizer-files/{application.Plan.Id}/{Files.HashText(path)}/{path[(path.LastIndexOf('/') + 1)..]}";

	private static string RenderTemplate(ServiceBuildContext application, Func<string, string> file)
	{
		var referenced = new HashSet<(string Binding, string Endpoint)>();
		var result = GetMarkerRegex().Replace(application.Package.Web.Template, match =>
		{
			if(match.Groups[1].Success)
			{
				var binding = application.Plan.Bindings.SingleOrDefault(binding => binding.Id == match.Groups[1].Value);
				var connections = binding?.Connections.Where(connection => connection.Endpoint == match.Groups[2].Value).ToArray();
				if(connections == null || connections.Length == 0 || connections.Select(connection => (connection.Host, connection.Port)).Distinct().Count() != 1)
					throw WebPackage.CreateException(application.Plan.Id, "template/binding");

				referenced.Add((binding.Id, match.Groups[2].Value));
				return connections[0].Host + ":" + connections[0].Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
			}

			string path;

			try { path = new UTF8Encoding(false, true).GetString(Convert.FromBase64String(match.Groups[3].Value)); }
			catch(Exception exception) when(exception is FormatException or DecoderFallbackException)
			{
				throw WebPackage.CreateException(application.Plan.Id, "template/file");
			}

			return file(path).Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
		});
		if(result.Contains("{{zongsoft:", StringComparison.Ordinal) ||
			application.Plan.Bindings.Any(binding => binding.Connections.Any(connection => !referenced.Contains((binding.Id, connection.Endpoint)))))
			throw WebPackage.CreateException(application.Plan.Id, "template");

		return result.Replace("_ssl_trusted_certificate /etc/pki/tls/certs/ca-bundle.crt;", "_ssl_trusted_certificate /etc/ssl/certs/ca-certificates.crt;", StringComparison.Ordinal);
	}

	[GeneratedRegex(@"\{\{zongsoft:(?:binding:([^:}]+):([^}]+)|file:([^}]+))\}\}")]
	private static partial Regex GetMarkerRegex();
}
