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
using System.Linq;

using Zongsoft.Components;
using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer;

partial class ApplicationPlanner
{
	#region 私有方法
	private static void ConfigureUser(ServiceBuildContext source, ContainerManifest manifest, Action<CommandOutletContent> output, ApplicationDocument.ServiceDefinition unit = null)
	{
		var component = source.Component;
		var user = component["user"];
		var specified = component.Values.ContainsKey("user");

		if(unit != null)
		{
			if(unit.InvalidUserDirective != null)
				throw InvalidUser(component.Name, unit.InvalidUserDirective);

			var identity = unit.Group == null ? unit.User : $"{unit.User}:{unit.Group}";
			if(!specified)
				user = identity ?? "12001:12001";
			else if(identity != null)
				NormalizeIdentity(identity, "User/Group");
		}

		if(user == null && !specified && !component.Values.ContainsKey("user-id"))
			return;

		var requested = user;
		user = NormalizeIdentity(requested, "user");
		if(user == "0:0")
			output?.Invoke(Utility.FormatOutput(Properties.Resources.ApplicationUser_Root_Message, CommandOutletColor.DarkYellow, component.Name, requested));

		if(component.Values.ContainsKey("user-id"))
		{
			if(!manifest.IsComplete || ApplicationUser.IsNumeric(user) || !ApplicationUser.IsNumeric(component["user-id"]))
				throw InvalidUser(component.Name, "user-id");

			if(manifest.IsPlanning)
				component.Values.Remove("user-id");
		}

		source.Plan.User = user;

		if(!manifest.IsPlanning)
			component["user"] = user;

		if(unit != null)
			ConfigureDirectories(source, output);

		string NormalizeIdentity(string value, string field)
		{
			var parts = value?.Split(':');
			if(parts == null || parts.Length > 2 || !parts.All(IsNameOrId))
				throw InvalidUser(component.Name, field);

			var root = parts[0] is "0" or "root";
			if(parts.Length == 2 && root != (parts[1] is "0" or "root"))
				throw InvalidUser(component.Name, field);

			return root ? "0:0" : value;
		}

		static bool IsNameOrId(string value) => ApplicationUser.IsId(value) ||
			value.Length is > 0 and <= 32 && (char.IsAsciiLetter(value[0]) || value[0] == '_') &&
			value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.');
	}

	private static void ConfigureDirectories(ServiceBuildContext source, Action<CommandOutletContent> output)
	{
		var name = source.Component.Name;
		var work = source.Plan.WorkingDirectory;
		var root = source.Package.InstallPath?.TrimEnd('/');
		var declared = source.Component["writable"];

		if(!IsSafePath(root) || !IsSafePath(work) || !Within(work, root))
			throw InvalidUser(name, "InstallPath / WorkingDirectory");

		Add(work + "/logs");

		if(declared == "*")
		{
			if(root is "/bin" or "/boot" or "/dev" or "/etc" or "/home" or "/lib" or "/lib64" or "/opt" or "/proc" or
				"/root" or "/run" or "/sbin" or "/srv" or "/sys" or "/tmp" or "/usr" or "/usr/local" or "/var")
				throw InvalidUser(name, "writable");

			Add(root);
			output?.Invoke(Utility.FormatOutput(Properties.Resources.ApplicationUser_All_Message, CommandOutletColor.DarkYellow, name, root));
		}
		else if(source.Component.Values.ContainsKey("writable"))
		{
			foreach(var item in (declared ?? "").Split(';', StringSplitOptions.TrimEntries))
				Add(root + "/" + item);
		}

		void Add(string path)
		{
			if(!IsSafePath(path) || source.Package.IsNonDirectory(path) || source.Package.HasNonDirectoryParent(path) ||
				source.Package.Entries.Any(entry => entry.Value == PackageReader.EntryKind.Link && Within(entry.Key, path)))
				throw InvalidUser(name, "writable");

			if(!source.WritableDirectories.Contains(path))
				source.WritableDirectories.Add(path);
		}

		static bool Within(string path, string parent) => path == parent || path.StartsWith(parent + "/", StringComparison.Ordinal);
		static bool IsSafePath(string path) => Files.IsLinuxPath(path) && !path.EndsWith('/') && !path.Contains("//", StringComparison.Ordinal) &&
			!path.Any(character => char.IsControl(character) || character is '$' or '"' or '*' or '?' or '[' or ']');
	}

	private static ContainerizationException InvalidUser(string name, string field) =>
		new(2, string.Format(Properties.Resources.ApplicationUser_Invalid_Message, name, field));
	#endregion
}
