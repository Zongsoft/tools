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
using System.Net;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Zongsoft.Tools.Containerizer.Protocol;

internal sealed partial class ContainerBundle : IDisposable
{
	#region 成员字段
	private readonly bool _temporary;
	#endregion

	#region 构造函数
	private ContainerBundle(string directory, bool temporary)
	{
		_temporary = temporary;
		this.Directory = directory;
		this.Plan = Files.Load(Path.Combine(directory, ContainerBundlePlan.FileName), ProtocolJson.Default.ContainerBundlePlan);
		this.Id = Files.Hash(Path.Combine(directory, ContainerBundlePlan.FileName));
		this.Verify();
		this.Schedule = new(this.Plan.Services, this.Plan.Migrations, 4);
	}
	#endregion

	#region 公共属性
	public string Id { get; }
	public string Directory { get; }
	public ContainerBundlePlan Plan { get; }
	public ContainerBundlePlan.Schedule Schedule { get; }
	#endregion

	#region 公共方法
	public static ContainerBundle Open(string path)
	{
		path = Path.GetFullPath(path);
		Files.EnsureNoLinks(path);

		if(System.IO.Directory.Exists(path))
			return new(path, false);

		if(!File.Exists(path) || !path.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
			throw new ContainerizationException(2, Properties.Resources.Bundle_1_Message);

		var directory = Path.Combine(Path.GetTempPath(), $"containerizer-{Guid.NewGuid().ToString("N")}");
		Files.CreatePrivateDirectory(directory);

		try
		{
			Files.Extract(path, directory);
			return new(directory, true);
		}
		catch { System.IO.Directory.Delete(directory, true); throw; }
	}

	/// <summary>生成 Compose 项目名，保留原名称的摘要以区分规范化后同名的应用。</summary>
	/// <param name="name">已验证的应用名称。</param>
	/// <returns>供制作端写入和执行器核验的项目名称。</returns>
	internal static string GetProjectName(string name) => $"containerizer-{name.ToLowerInvariant().Replace('.', '-').Replace('_', '-')}-{Files.HashText(name)[..8]}";

	public static bool IsValidIdentity(string name) => !string.IsNullOrEmpty(name) && GetIdentityRegex().IsMatch(name) && !name.Contains("..", StringComparison.Ordinal);

	public static void ValidateIdentity(string name)
	{
		if(!IsValidIdentity(name))
			throw new ContainerizationException(2, Properties.Resources.Bundle_16_Message);
	}

	public static void ValidateLinuxPath(string path)
	{
		if(!Files.IsLinuxPath(path))
			throw new ContainerizationException(4, Properties.Resources.Bundle_17_Message);
	}
	#endregion

	#region 私有方法
	private void Verify()
	{
		if(this.Plan.Schema != ContainerBundlePlan.ProtocolVersion)
			throw new ContainerizationException(3, Properties.Resources.Bundle_2_Message);

		ValidateIdentity(this.Plan.Name);

		if(this.Plan.Project != GetProjectName(this.Plan.Name) ||
		   this.Plan.Architecture is not ("x64" or "arm64") ||
		   this.Plan.Services is not { Count: > 0 } || this.Plan.Files == null || this.Plan.Migrations == null ||
		   this.Plan.DataRoot != Installation.Paths.GetDataPath(this.Plan.Name))
			throw new ContainerizationException(4, Properties.Resources.Bundle_3_Message);

		var records = new Dictionary<string, ContainerBundlePlan.FileEntry>(StringComparer.OrdinalIgnoreCase);
		ValidateFiles();
		ValidateChecksums();
		this.ValidateBootstrap();
		ValidateServices();
		ValidateMigrations();

		void ValidateFiles()
		{
			foreach(var file in this.Plan.Files)
			{
				if(string.IsNullOrEmpty(file?.Path) || !records.TryAdd(file.Path, file) || !GetHashRegex().IsMatch(file.Hash ?? ""))
					throw new ContainerizationException(4, Properties.Resources.Bundle_4_Message);

				var path = Files.ResolveRelativePath(this.Directory, file.Path);
				if(!File.Exists(path) || new FileInfo(path).Length != file.Length || Files.Hash(path) != file.Hash)
					throw new ContainerizationException(4, string.Format(Properties.Resources.Bundle_5_Message, file.Path));
			}

			string[] requiredFiles = ["containerizer", "compose.yaml", "install.sh", "uninstall.sh"];
			foreach(var required in requiredFiles)
			{
				if(!records.ContainsKey(required))
					throw new ContainerizationException(4, string.Format(Properties.Resources.Bundle_6_Message, required));
			}
		}

		void ValidateChecksums()
		{
			var checksums = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			foreach(var line in File.ReadLines(Path.Combine(this.Directory, "checksums.sha256")))
			{
				if(line.Length < 67 || line[64] != ' ' || line[65] != ' ' || !checksums.TryAdd(line[66..], line[..64]))
					throw new ContainerizationException(4, Properties.Resources.Bundle_7_Message);
			}

			if(checksums.Count != records.Count + 1 ||
				checksums.GetValueOrDefault(ContainerBundlePlan.FileName) != this.Id ||
				records.Any(pair => checksums.GetValueOrDefault(pair.Key) != pair.Value.Hash))
				throw new ContainerizationException(4, Properties.Resources.Bundle_8_Message);

			foreach(var file in Files.EnumerateFiles(this.Directory))
			{
				var relative = Path.GetRelativePath(this.Directory, file).Replace('\\', '/');
				if(relative is not (ContainerBundlePlan.FileName or "checksums.sha256") && !records.ContainsKey(relative))
					throw new ContainerizationException(4, Properties.Resources.Bundle_9_Message);
			}
		}

		void ValidateServices()
		{
			var services = new Dictionary<string, ServicePlan>(StringComparer.Ordinal);
			foreach(var service in this.Plan.Services)
			{
				ValidateServiceStructure(service);
				ValidateIdentity(service.Id);

				if(!services.TryAdd(service.Id, service) || service.Kind is not ("application" or "infrastructure" or "ingress"))
					throw new ContainerizationException(4, Properties.Resources.Bundle_10_Message);
			}

			var ports = this.Plan.Services.SelectMany(service => service.Ports);
			var publications = ports.SelectMany(port => port.Bindings).Select(reference => (reference.Application, reference.Binding)).ToHashSet();

			foreach(var service in this.Plan.Services)
			{
				if(service.Image.Platform != (this.Plan.Architecture == "arm64" ? "linux/arm64" : "linux/amd64") ||
					!GetDigestRegex().IsMatch(service.Image.Id ?? "") || service.Image.Mode is not ("online" or "offline"))
					throw new ContainerizationException(4, Properties.Resources.Bundle_11_Message);
				if(service.Image.Reference == null || !service.Image.Reference.StartsWith($"containerizer/{this.Plan.Project}/{service.Id}:", StringComparison.Ordinal))
					throw new ContainerizationException(4, Properties.Resources.Bundle_11_Message);
				if(service.Image.Mode == "offline" && !records.ContainsKey(service.Image.Archive ?? ""))
					throw new ContainerizationException(4, Properties.Resources.Bundle_12_Message);
				if(service.Kind == "application" && service.Image.Mode != "offline")
					throw new ContainerizationException(4, Properties.Resources.Bundle_13_Message);

				foreach(var port in service.Ports)
				{
					if(port.Host is < 1 or > 65535 || port.Container is < 1 or > 65535 ||
					   !IPAddress.TryParse(port.Address, out _) || port.Protocol is not ("tcp" or "udp"))
						throw new ContainerizationException(4, Properties.Resources.Bundle_3_Message);
				}

				ValidateWeb(service, services);
				ValidateBindings(service, services, publications);

				foreach(var mount in service.Mounts)
				{
					ValidateLinuxPath(mount.Target);

					if(mount.IsConfiguration)
						Files.ResolveRelativePath(this.Directory, mount.Source);
					else
						ValidateLinuxPath(mount.Source);
				}
			}

			ServicePlan.Mount.ValidateShares(this.Plan.Services, this.Plan.DataRoot, 4);

			if(ServicePlan.PortMapping.Conflicts(ports))
				throw new ContainerizationException(4, Properties.Resources.Bundle_3_Message);
		}

		void ValidateMigrations()
		{
			Version previous = null;
			foreach(var migration in this.Plan.Migrations)
			{
				if(migration?.Archive == null || migration.Script == null || !Version.TryParse(migration.Version, out var version) || version <= previous ||
				   !records.TryGetValue(migration.Archive, out var archive) ||
				   !records.TryGetValue(migration.Script, out var script))
					throw new ContainerizationException(4, Properties.Resources.Bundle_14_Message);
				if(Files.HashText($"{archive.Hash}{script.Hash}") != migration.Identity)
					throw new ContainerizationException(4, Properties.Resources.Bundle_15_Message);

				previous = version;
			}
		}
	}

	private void ValidateBootstrap()
	{
		var plan = this.Plan.Bootstrap;
		if(plan?.Mode is not ("offline" or "online" or "existing") || plan.Packages == null || plan.Requirements == null || plan.Packages.Contains(null))
			throw new ContainerizationException(4, Properties.Resources.BootstrapBuilder_5_Message);

		var target = this.Plan.Target;
		if(this.Plan.Distribution == null)
		{
			if(target != null || plan.Mode != "existing" || plan.Profile != null)
				throw new ContainerizationException(4, Properties.Resources.BootstrapBuilder_5_Message);
		}
		else if(string.IsNullOrWhiteSpace(this.Plan.Distribution) || plan.Profile != $"{this.Plan.Distribution}_{this.Plan.Architecture}" || !IsValid(target))
			throw new ContainerizationException(4, Properties.Resources.BootstrapBuilder_5_Message);

		if(plan.Mode == "existing")
		{
			if(plan.Packages.Count != 0 || plan.Requirements.Count != 0 || plan.Repository != null)
				throw new ContainerizationException(4, Properties.Resources.BootstrapBuilder_5_Message);
		}
		else if(plan.Packages.Count == 0)
			throw new ContainerizationException(4, Properties.Resources.BootstrapBuilder_4_Message);
		else if(target.Manager == "dnf")
			plan.ValidateRepository(this.Directory);

		static bool IsValid(ContainerBundlePlan.TargetSystem target) =>
			target?.Manager is "apt" or "dnf" && !string.IsNullOrWhiteSpace(target.Image) &&
			target.Release != null && target.Release.ContainsKey("ID") && target.Release.ContainsKey("VERSION_ID") &&
			target.Release.All(pair => !string.IsNullOrWhiteSpace(pair.Value));
	}

	[GeneratedRegex(@"\A[a-f0-9]{64}\z")]
	private static partial Regex GetHashRegex();

	[GeneratedRegex(@"\Asha256:[a-f0-9]{64}\z")]
	private static partial Regex GetDigestRegex();

	[GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9_.-]*\z")]
	private static partial Regex GetIdentityRegex();
	#endregion

	#region 释放资源
	public void Dispose()
	{
		if(_temporary && System.IO.Directory.Exists(this.Directory))
			System.IO.Directory.Delete(this.Directory, true);
	}
	#endregion
}
