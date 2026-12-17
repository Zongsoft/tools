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
using System.Collections.Generic;

namespace Zongsoft.Tools.Containerizer.Protocol;

partial class ContainerBundlePlan
{
	#region 嵌套类型
	/// <summary>按依赖顺序排列服务，计算每个服务启动前必须成功的升迁次数。</summary>
	internal sealed class Schedule
	{
		#region 构造函数
		public Schedule(IEnumerable<ServicePlan> services, IReadOnlyList<Migration> migrations, int code)
		{
			var targets = services.ToDictionary(service => service.Id, StringComparer.Ordinal);
			var stages = new Dictionary<string, int>(StringComparer.Ordinal);
			var path = new List<string>();
			var completed = 0;

			this.Requirements = new ServicePlan[migrations.Count][];
			this.Groups = new List<ServicePlan>[migrations.Count + 1];
			for(int i = 0; i < this.Groups.Length; i++)
				this.Groups[i] = [];

			// 先收集全部提供者，允许服务和升迁前向引用。
			for(int i = 0; i < migrations.Count; i++)
				Register(i);

			foreach(var service in targets.Values)
				Visit(service);

			for(int i = completed; i < migrations.Count; i++)
				VisitMigration(i);

			void Register(int index)
			{
				var migration = migrations[index];
				if(migration.Dependencies == null || migration.Provides == null)
					throw new ContainerizationException(code, string.Format(Properties.Resources.Dependency_Invalid_Message, $"migration#{index + 1}"));

				foreach(var value in migration.Provides)
				{
					var dependency = ServicePlan.Dependency.Parse(value, code);
					if(!dependency.Initialized || !targets.TryGetValue(dependency.Name, out var service) || service.Kind != "infrastructure")
						throw new ContainerizationException(code, string.Format(Properties.Resources.Dependency_Invalid_Message, value));

					if(!this.Providers.TryAdd(dependency.Name, index))
						throw new ContainerizationException(code, string.Format(Properties.Resources.Dependency_Duplicate_Message, value));
				}
			}

			int Visit(ServicePlan service)
			{
				if(stages.TryGetValue(service.Id, out int stage))
					return stage;

				Enter(service.Id);
				foreach(var value in service.Dependencies)
				{
					var dependency = ServicePlan.Dependency.Parse(value, code);
					stage = Math.Max(stage, Require(dependency, service.Kind, out _));
				}

				path.RemoveAt(path.Count - 1);

				stages.Add(service.Id, stage);
				this.Services.Add(service.Id, service);
				if(service.Kind == "infrastructure")
					this.Groups[stage].Add(service);

				return stage;
			}

			int Require(ServicePlan.Dependency dependency, string kind, out ServicePlan target)
			{
				if(!targets.TryGetValue(dependency.Name, out target))
					throw new ContainerizationException(code, string.Format(Properties.Resources.NodeBuilder_6_Message, dependency.Name));
				if(dependency.Initialized && target.Kind != "infrastructure")
					throw new ContainerizationException(code, string.Format(Properties.Resources.Dependency_Invalid_Message, dependency));
				if(GetRank(target.Kind) > GetRank(kind))
					throw new ContainerizationException(code, Properties.Resources.NodeBuilder_9_Message);

				int stage = Visit(target);
				if(!dependency.Initialized)
					return stage;

				if(!this.Providers.TryGetValue(target.Id, out int index))
					throw new ContainerizationException(code, string.Format(Properties.Resources.Dependency_Missing_Message, dependency));

				VisitMigration(index);
				return index + 1;
			}

			void VisitMigration(int index)
			{
				if(index < completed)
					return;

				Enter($"migration#{index + 1}");
				if(index > 0)
					VisitMigration(index - 1);

				var migration = migrations[index];
				var requirements = new HashSet<ServicePlan>();

				if(migration.IsExplicit)
				{
					foreach(var value in migration.Dependencies)
					{
						Require(ServicePlan.Dependency.Parse(value, code), "infrastructure", out var target);
						requirements.Add(target);
					}

					// 即使没有显式列出，初始化的目标自身也必须健康。
					foreach(var value in migration.Provides)
					{
						var target = targets[ServicePlan.Dependency.Parse(value, code).Name];
						Visit(target);
						requirements.Add(target);
					}
				}
				else if(this.Providers.Count > 0)
				{
					// 传统升迁必须等待所有基础服务，包括没有下游的服务。
					foreach(var target in targets.Values.Where(item => item.Kind == "infrastructure"))
						Visit(target);
				}

				this.Requirements[index] = [.. requirements];
				path.RemoveAt(path.Count - 1);
				completed = index + 1;
			}

			void Enter(string id)
			{
				int start = path.IndexOf(id);
				if(start >= 0)
					throw new ContainerizationException(code, $"{Properties.Resources.NodeBuilder_8_Message} {string.Join(" → ", path.Skip(start).Append(id))}");

				path.Add(id);
			}

			static int GetRank(string kind) => kind == "infrastructure" ? 0 : kind == "application" ? 1 : 2;
		}
		#endregion

		#region 公共属性
		public OrderedDictionary<string, ServicePlan> Services { get; } = new(StringComparer.Ordinal);
		public Dictionary<string, int> Providers { get; } = new(StringComparer.Ordinal);
		public List<ServicePlan>[] Groups { get; }
		public ServicePlan[][] Requirements { get; }
		#endregion
	}
	#endregion
}
