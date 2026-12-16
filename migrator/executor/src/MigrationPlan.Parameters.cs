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

using Zongsoft.Common;
using Zongsoft.Text.Templating;

namespace Zongsoft.Tools.Migrator.Migration;

partial class MigrationPlan
{
	#region 内部方法
	internal MigrationPlan ResolveParameters()
	{
		// 用计划自身的源生成契约创建执行副本，不将环境值写回原计划或参与指纹计算。
		var json = JsonSerializer.SerializeToUtf8Bytes(this, Serialization.Default.MigrationPlan);
		var plan = JsonSerializer.Deserialize(json, Serialization.Default.MigrationPlan);
		var evaluator = new TemplateEvaluator(new() { Sigil = '@' }) { Providers = { Variables.Environments() } };

		for(int i = 0; i < plan.Databases.Count; i++)
			ResolveDatabase(plan.Databases[i], $"Databases[{i}]");

		for(int i = 0; i < plan.Steps.Count; i++)
		{
			var step = plan.Steps[i];
			ResolveSettings(step.Settings, $"Steps[{i}].Settings");

			for(int j = 0; j < step.Buckets.Count; j++)
				ResolveBucket(step.Buckets[j], $"Steps[{i}].Buckets[{j}]");
		}

		try
		{
			plan.Validate(true);
		}
		catch(MigrationPrivilegeException ex)
		{
			throw new MigrationException(string.Format(MigrationResources.ParameterValueInvalid_Message, $"Privileges.{ex.Privilege} ({ex.Reason})"));
		}
		catch(InvalidDataException ex)
		{
			// 参数校验只报告参数名，不能附带运行时参数值。
			throw new MigrationException(ex.Message);
		}

		return plan;

		void ResolveDatabase(Database database, string path)
		{
			database.Name = Evaluate(database.Name, path + ".Name");
			ResolveSettings(database.Settings, path + ".Settings");
			ResolveSettings(database.Options, path + ".Options");

			for(int i = 0; i < database.Users.Count; i++)
			{
				var user = database.Users[i];
				var prefix = $"{path}.Users[{i}].";
				user.Name = Evaluate(user.Name, prefix + "Name");
				user.Password = Evaluate(user.Password, prefix + "Password");
				user.Host = Evaluate(user.Host, prefix + "Host");
				user.Permission = Evaluate(user.Permission, prefix + "Permission");
				user.Privileges = ResolveList(user.Privileges, prefix + "Privileges");
				user.Roles = ResolveList(user.Roles, prefix + "Roles");
			}
		}

		void ResolveBucket(Bucket bucket, string path)
		{
			bucket.DisplayName = bucket.Name;
			bucket.Name = Evaluate(bucket.Name, path + ".Name");
			bucket.Versioning = Evaluate(bucket.Versioning, path + ".Versioning")?.ToLowerInvariant();

			if(bucket.Access != null)
			{
				bucket.Public = Evaluate(bucket.Access, path + ".Access").ToLowerInvariant() switch
				{
					"public" => true,
					"private" => false,
					_ => throw new MigrationException(string.Format(MigrationResources.ParameterValueInvalid_Message, path + ".Access")),
				};
				bucket.Access = null;
			}

			if(bucket.Encryption != null)
			{
				bucket.Encryption.Mode = Evaluate(bucket.Encryption.Mode, path + ".Encryption.Mode").ToLowerInvariant();
				bucket.Encryption.Key = Evaluate(bucket.Encryption.Key, path + ".Encryption.Key");
			}

			if(bucket.Tags != null)
			{
				var tags = new Dictionary<string, string>(StringComparer.Ordinal);
				foreach(var tag in bucket.Tags)
				{
					if(!tags.TryAdd(Evaluate(tag.Key, path + ".Tags.Key"), Evaluate(tag.Value, path + ".Tags.Value")))
						throw new MigrationException(string.Format(MigrationResources.ParameterValueInvalid_Message, path + ".Tags"));
				}

				bucket.Tags = tags;
			}
		}

		void ResolveSettings(Dictionary<string, string> settings, string path)
		{
			foreach(var entry in settings)
			{
				if(entry.Value.IsDeferred())
					settings[entry.Key] = Evaluate(entry.Value, path + "." + entry.Key);
			}
		}

		string[] ResolveList(string[] values, string path) => values.SelectMany(value =>
			value.IsDeferred() ? MigrationUtility.Split(Evaluate(value, path)) : [value]).ToArray();

		string Evaluate(string value, string path)
		{
			if(!value.IsDeferred())
				return value;

			if(evaluator.TryEvaluate(value, out var result, out var error))
				return result;

			// 异常含原始模板，不转发异常链或已展开的内容。
			throw new MigrationException(string.Format(Properties.Resources.ParameterEvaluationFailed_Message, path, error.Code));
		}
	}
	#endregion
}
