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

using System.Text.Json;

namespace Zongsoft.Tools.Migrator.Migration;

public sealed class MigrationExecutor(Func<string, Migrator> resolve = null)
{
	#region 成员字段
	private readonly Func<string, Migrator> _resolve = resolve ?? Migrator.Create;
	#endregion

	#region 公共方法
	public async Task ApplyAsync(MigrationPlan plan, MigrationContext context, CancellationToken cancellation = default)
	{
		var ready = Path.Combine(context.StateDirectory, "ready");
		var current = "validation";
		var phase = "validation";
		int? target = null;
		context.StepNumber = 0;

		try
		{
			plan.Validate();
		}
		catch(Exception ex)
		{
			using var validationLock = AcquireLock();
			File.Delete(ready);
			throw await FailureAsync(ex);
		}

		// 在获取状态锁前展开并验证整个计划，指纹始终来自原始模板。
		var execution = plan.ResolveParameters();
		var targets = execution.Databases;
		using var exclusive = AcquireLock();
		File.Delete(ready);

		try
		{
			context.Databases = targets;
			var databases = new Migrator.Database[targets.Count];

			for(var index = 0; index < targets.Count; index++)
				databases[index] = _resolve(targets[index].Provider) as Migrator.Database ?? throw new InvalidDataException(MigrationResources.PlanInvalid_Message);

			for(var index = 0; index < execution.Steps.Count; index++)
			{
				var step = execution.Steps[index];
				context.StepNumber = index + 1;
				current = context.StepNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);
				target = step.DatabaseIndex;

				foreach(var script in step.Scripts)
					context.GetScriptPath(script);
			}

			context.StepNumber = 0;
			phase = "databases";

			for(var index = 0; index < targets.Count; index++)
			{
				current = index.ToString(System.Globalization.CultureInfo.InvariantCulture);
				target = index;
				await databases[index].InitializeAsync(targets[index], context, cancellation);
			}

			phase = "users";
			for(var index = 0; index < targets.Count; index++)
			{
				current = index.ToString(System.Globalization.CultureInfo.InvariantCulture);
				target = index;
				await databases[index].CreateUsersAsync(targets[index], context, cancellation);
			}

			phase = "steps";
			for(var index = 0; index < execution.Steps.Count; index++)
			{
				var step = execution.Steps[index];
				context.StepNumber = index + 1;
				current = context.StepNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);
				target = step.DatabaseIndex;

				context.Log(string.Format(Properties.Resources.MigrationStarting, context.StepNumber));
				await (step.DatabaseIndex is int databaseIndex ? databases[databaseIndex] : _resolve(step.Provider)).MigrateAsync(step, context, cancellation);
			}

			context.StepNumber = 0;
			phase = "permissions";

			for(var index = 0; index < targets.Count; index++)
			{
				current = index.ToString(System.Globalization.CultureInfo.InvariantCulture);
				target = index;
				await databases[index].GrantAsync(targets[index], context, cancellation);
			}

			phase = "complete";
			target = null;

			await WriteStatusAsync("complete", null);
			await File.WriteAllTextAsync(ready + ".tmp", plan.Fingerprint(), cancellation);

			if(!OperatingSystem.IsWindows())
				File.SetUnixFileMode(ready + ".tmp", UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

			File.Move(ready + ".tmp", ready, true);
		}
		catch(Exception ex)
		{
			throw await FailureAsync(ex);
		}
		finally
		{
			context.Databases = plan.Databases;
		}

		FileStream AcquireLock()
		{
			Directory.CreateDirectory(context.StateDirectory);
			if(!OperatingSystem.IsWindows())
				File.SetUnixFileMode(context.StateDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);

			return new FileStream(Path.Combine(context.StateDirectory, "migration.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
		}

		async Task<MigrationException> FailureAsync(Exception exception)
		{
			// 驱动异常可能包含 SQL、连接字符串或密码。
			var error = exception is MigrationPrivilegeException privilege ?
				$"{privilege.Provider}/{privilege.Privilege} ({privilege.Reason})" : exception.GetType().Name;
			await WriteStatusAsync("failed", error);
			return new MigrationException(string.Format(Properties.Resources.MigrationFailed_Message, current, error));
		}

		async Task WriteStatusAsync(string status, string error)
		{
			await using var stream = File.Create(Path.Combine(context.StateDirectory, "status.json"));
			await using var writer = new Utf8JsonWriter(stream, new() { Indented = true });

			writer.WriteStartObject();
			writer.WriteString("name", plan.Name);
			writer.WriteString("version", plan.Version);
			writer.WriteString("status", status);
			writer.WriteString("phase", phase);

			if(context.StepNumber > 0)
				writer.WriteNumber("step", context.StepNumber);
			else
				writer.WriteNull("step");

			if(target is int databaseIndex)
				writer.WriteNumber("databaseIndex", databaseIndex);
			else
				writer.WriteNull("databaseIndex");

			writer.WriteString("error", error);
			writer.WriteString("time", DateTimeOffset.UtcNow);
			writer.WriteEndObject();

			await writer.FlushAsync();
		}
	}

	public static bool IsReady(MigrationPlan plan, string stateDirectory)
	{
		var path = Path.Combine(stateDirectory, "ready");
		return File.Exists(path) && File.ReadAllText(path) == plan.Fingerprint();
	}
	#endregion
}

public sealed class MigrationException(string message) : Exception(message);
