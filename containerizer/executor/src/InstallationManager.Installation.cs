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
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Execution;

partial class InstallationManager
{
	#region 私有方法
	private async Task InstallAsync(ContainerBundle input, ExecutorArguments arguments, CancellationToken cancellation)
	{
		var installation = store.Load(input.Plan.Name, false);

		if(arguments.Command == "upgrade" && installation == null)
			throw new ContainerizationException(2, Properties.Resources.Lifecycle_3_Message);
		if(installation?.Pending != null && installation.Pending.Id != input.Id)
			throw new ContainerizationException(7, Properties.Resources.Lifecycle_4_Message);
		if(installation?.Pending?.Failed == true)
			throw new ContainerizationException(7, Properties.Resources.Lifecycle_5_Message);

		await host.VerifyTargetAsync(input, installation, cancellation);

		using(var current = installation?.Current == null ? null : this.OpenCurrentBundle(installation))
		{
			if(current != null)
				ValidateUpgrade(current.Plan, input.Plan);

			await host.InstallExecutorAsync(input, cancellation);

			if(current != null && installation.Current == input.Id && installation.Pending == null && installation.Status == "Installed" && !installation.IsInMaintenance)
			{
				await host.PrepareImagesAsync(current, cancellation);

				foreach(var service in current.Plan.Services)
					await host.WaitForHealthAsync(current, service, cancellation);

				return;
			}
		}

		var wasInMaintenance = installation?.IsInMaintenance == true;

		using(var registrationLock = store.AcquireHostLock())
		{
			installation ??= new() { Name = input.Plan.Name, DataRoot = input.Plan.DataRoot };
			var assets = store.StageBundle(input);

			if(!installation.Releases.Contains(input.Id))
				installation.Releases.Add(input.Id);

			installation.Pending ??= new()
			{
				Id = input.Id,
				Version = input.Plan.Version,
				Assets = assets,
				IsReinstall = installation.Status == "Uninstalled"
			};

			installation.PurgeResourcesCompleted = false;
			store.Save(installation);
		}

		using var bundle = ContainerBundle.Open(installation.Pending.Assets);
		await this.ContinueAsync(installation, bundle, arguments.Command == "prepare", arguments.NoStart || wasInMaintenance, null, cancellation);
	}

	private async Task ContinueAsync(Installation installation, ContainerBundle bundle, bool prepareOnly, bool suppressStart, string retryMigrationVersion, CancellationToken cancellation)
	{
		var requiresMaintenance = false;

		try
		{
			await this.ExecutePhaseAsync(installation, "PrepareBootstrap", () => host.PrepareBootstrapAsync(bundle, installation, cancellation));
			await this.ExecutePhaseAsync(installation, "PrepareImages", () => host.PrepareImagesAsync(bundle, cancellation));

			if(prepareOnly)
			{
				installation.Status = "Prepared";
				store.Save(installation);
				return;
			}

			await host.PrepareDirectoriesAsync(bundle, installation, cancellation);

			// The persistent maintenance barrier precedes every stop or migration.
			requiresMaintenance = true;

			await this.EnterMaintenanceAsync(installation, cancellation);

			await this.PrepareInfrastructureAsync(installation, bundle, retryMigrationVersion, cancellation);
			await this.ExecutePhaseAsync(installation, "ReadyToStart", () => Task.CompletedTask);

			installation.Status = "ReadyToStart";
			store.Save(installation);
		}
		catch(Exception exception)
		{
			await this.FailAsync(installation, exception, requiresMaintenance);
			throw;
		}

		// 激活阶段自行记录失败并进入维护，避免重复停机。
		if(!suppressStart)
			await this.ActivateAsync(installation, bundle, cancellation);
	}

	private async Task PrepareInfrastructureAsync(Installation installation, ContainerBundle bundle, string retry, CancellationToken cancellation)
	{
		var migrations = bundle.Plan.Migrations;
		var schedule = bundle.Schedule;
		var install = installation.Current == null || installation.Pending.IsReinstall;

		// 保持普通升迁的全量健康检查和事务阶段不变。
		await StartAsync(schedule.Groups[0]);
		if(!migrations.Any(migration => migration.IsExplicit))
		{
			await CheckAsync();
			await this.ExecutePhaseAsync(installation, "ApplyMigration", async () =>
			{
				foreach(var migration in migrations)
					await this.ApplyMigrationAsync(installation, bundle, migration, retry, cancellation);
			});
			return;
		}

		if(!install)
			await CheckAsync();

		for(int index = 0; index < migrations.Count; index++)
		{
			var migration = migrations[index];
			await CheckAsync(migration.IsExplicit ? schedule.Requirements[index] : null);
			await this.ExecutePhaseAsync(installation, "ApplyMigration", () => this.ApplyMigrationAsync(installation, bundle, migration, retry, cancellation));

			var group = schedule.Groups[index + 1];
			if(install && group.Count > 0)
				await StartAsync(group);
		}

		await CheckAsync();

		Task CheckAsync(IEnumerable<ServicePlan> services = null) => this.ExecutePhaseAsync(installation, "CheckLocalInfrastructure",
			() => this.WaitForInfrastructureHealthAsync(bundle, cancellation, services));
		Task StartAsync(List<ServicePlan> services) => this.ExecutePhaseAsync(installation, "StartInfrastructure", async () =>
		{
			if(!install)
				return;

			foreach(var service in services)
				await this.StartServiceAsync(installation, bundle, service, cancellation);
		});
	}

	private async Task StartServiceAsync(Installation installation, ContainerBundle bundle, ServicePlan service, CancellationToken cancellation)
	{
		await this.WaitForDependenciesAsync(installation, bundle, service, cancellation);
		await host.StartServiceAsync(bundle, service, cancellation);

		if(service.Kind != "infrastructure")
			await host.WaitForHealthAsync(bundle, service, cancellation);
	}

	private async Task WaitForDependenciesAsync(Installation installation, ContainerBundle bundle, ServicePlan service, CancellationToken cancellation)
	{
		if(service.Kind == "ingress" || service.Dependencies.Count == 0)
			return;

		var dependencies = service.Dependencies.Select(value => ServicePlan.Dependency.Parse(value, 4)).ToArray();

		// 安装事务已经执行或复核过升迁，单独启动、重启当前发行时须重新核对初始化标记。
		if(installation.Pending == null)
		{
			foreach(var index in dependencies.Where(item => item.Initialized).Select(item => bundle.Schedule.Providers[item.Name]).Distinct())
				await this.CheckMigrationAsync(installation, bundle, bundle.Plan.Migrations[index], cancellation);
		}

		// 每次启动前重新确认直接依赖，避免沿用其他服务启动时的健康状态。
		foreach(var dependency in dependencies.Select(item => item.Name).Distinct(StringComparer.Ordinal))
			await host.WaitForHealthAsync(bundle, bundle.Schedule.Services[dependency], cancellation);
	}

	private async Task WaitForInfrastructureHealthAsync(ContainerBundle bundle, CancellationToken cancellation, IEnumerable<ServicePlan> services = null)
	{
		foreach(var service in services ?? bundle.Schedule.Services.Values.Where(service => service.Kind == "infrastructure"))
			await host.WaitForHealthAsync(bundle, service, cancellation);
	}
	#endregion
}
