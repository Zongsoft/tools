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
	private async Task RecoverAsync(Installation installation, string retry, CancellationToken cancellation)
	{
		var transaction = installation.Pending;
		if(transaction == null || !transaction.Failed && installation.Status is "ReadyToStart" or "Prepared")
			throw new ContainerizationException(7, Properties.Resources.Lifecycle_9_Message);

		using var bundle = ContainerBundle.Open(transaction.Assets);
		if(bundle.Id != transaction.Id)
			throw new ContainerizationException(4, Properties.Resources.Lifecycle_10_Message);

		if(retry != null)
		{
			var matches = bundle.Plan.Migrations.Where(item => item.Version == retry).ToArray();

			if(matches.Length != 1 ||
			   !installation.Migrations.TryGetValue(matches[0].Identity, out var result) ||
			   result.Status is not ("Started" or "Failed" or "Interrupted" or "Unknown"))
				throw new ContainerizationException(7, Properties.Resources.Lifecycle_11_Message);
		}

		Console.WriteLine(string.Format(Properties.Resources.Lifecycle_Recovery, installation.Name, transaction.Version, GetPhaseText(transaction.Phase)));

		await host.VerifyTargetAsync(bundle, installation, cancellation);
		await this.EnterMaintenanceAsync(installation, cancellation);

		transaction.Failed = false;
		store.Save(installation);

		await this.ContinueAsync(installation, bundle, false, true, retry, cancellation);
	}

	private async Task StartAsync(Installation installation, CancellationToken cancellation)
	{
		if(installation.Status == "Uninstalled")
			throw new ContainerizationException(7, Properties.Resources.Lifecycle_12_Message);

		if(installation.Pending != null)
		{
			if(installation.Pending.Failed || !installation.Pending.Completed.Contains("ReadyToStart"))
				throw new ContainerizationException(7, Properties.Resources.Lifecycle_13_Message);

			using var bundle = ContainerBundle.Open(installation.Pending.Assets);
			foreach(var migration in bundle.Plan.Migrations)
				await this.CheckMigrationAsync(installation, bundle, migration, cancellation);
			await this.ActivateAsync(installation, bundle, cancellation);
		}
		else
		{
			using var bundle = this.OpenCurrentBundle(installation);

			try
			{
				await this.WaitForInfrastructureHealthAsync(bundle, cancellation);

				foreach(var service in bundle.Schedule.Services.Values.Where(service => service.Kind != "infrastructure"))
				{
					await host.StartServiceAsync(bundle, service, cancellation);
					await host.WaitForHealthAsync(bundle, service, cancellation);
				}

				await host.RestoreRestartPoliciesAsync(bundle, cancellation);
				installation.IsInMaintenance = false;
				installation.Status = "Installed";

				store.Save(installation);
			}
			catch
			{
				await this.EnterMaintenanceAsync(installation, CancellationToken.None);
				throw;
			}
		}
	}

	private async Task ActivateAsync(Installation installation, ContainerBundle bundle, CancellationToken cancellation)
	{
		try
		{
			await this.WaitForInfrastructureHealthAsync(bundle, cancellation);

			string[] kinds = ["application", "ingress"];
			foreach(var kind in kinds)
			{
				await this.ExecutePhaseAsync(installation, kind == "application" ? "StartApplications" : "StartIngress", async () =>
				{
					foreach(var service in bundle.Schedule.Services.Values.Where(service => service.Kind == kind))
					{
						await host.StartServiceAsync(bundle, service, cancellation);
						await host.WaitForHealthAsync(bundle, service, cancellation);
					}
				});
			}

			await this.ExecutePhaseAsync(installation, "CheckHealth", async () =>
			{
				foreach(var service in bundle.Plan.Services)
					await host.WaitForHealthAsync(bundle, service, cancellation);
			});

			await host.RestoreRestartPoliciesAsync(bundle, cancellation);

			installation.Current = bundle.Id;
			installation.CurrentVersion = bundle.Plan.Version;
			installation.Status = "Installed";
			installation.IsInMaintenance = false;

			var transaction = installation.Pending;
			transaction.Phase = "CommitRelease";
			transaction.Events.Add(new() { Phase = "CommitRelease", Result = "Succeeded" });

			store.SaveHistory(installation);

			installation.Pending = null;
			installation.RestartPolicies.Clear();

			store.Save(installation);
		}
		catch(Exception exception)
		{
			await this.FailAsync(installation, exception);
			throw;
		}
	}

	private async Task RestartAsync(Installation installation, string component, CancellationToken cancellation)
	{
		if(installation.IsInMaintenance || installation.Pending != null || installation.Status != "Installed")
			throw new ContainerizationException(7, Properties.Resources.Lifecycle_14_Message);

		using var bundle = this.OpenCurrentBundle(installation);
		var ordered = bundle.Schedule.Services;
		var services = ordered.Values.Where(service => component == null ? service.Kind != "infrastructure" : service.Id == component).ToArray();

		if(services.Length == 0)
			throw new ContainerizationException(2, Properties.Resources.Lifecycle_15_Message);

		foreach(var service in services)
		{
			if(service.Kind == "infrastructure")
			{
				foreach(var value in service.Dependencies)
				{
					var dependency = ServicePlan.Dependency.Parse(value, 4);
					if(dependency.Initialized)
						await this.CheckMigrationAsync(installation, bundle, bundle.Plan.Migrations[bundle.Schedule.Providers[dependency.Name]], cancellation);
				}

				await this.WaitForDependenciesAsync(bundle, service, cancellation);
			}

			await host.RestartServiceAsync(bundle, service, cancellation);
		}
	}
	#endregion
}
