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
using System.Globalization;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Zongsoft.Tools.Migrator.Migration;

partial class MigrationProvider
{
	private sealed class Database(string name, params string[] aliases) : MigrationProvider(name, aliases)
	{
		#region 公共方法
		public override void Validate(IReadOnlyDictionary<string, string> parameters, string runtime = "linux-x64", bool resolved = false)
		{
			base.Validate(parameters, this.Name is "sqlite" or "duckdb" ?
				["Database", "CommandTimeout"] :
				["Server", "Port", "Database", "UserName", "Password", "Bootstrap", "Timeout", "CommandTimeout", "Secured", "TrustServerCertificate", "AllowPublicKeyRetrieval"], resolved);

			if(!parameters.Get("CommandTimeout").IsDeferred(resolved))
				parameters.Seconds("CommandTimeout", 300);

			if(this.Name is "sqlite" or "duckdb")
				return;

			this.Require(parameters, "Server");

			if(!parameters.TryGetValue("Password", out var password) || password == null || password.Contains('\0'))
				throw Invalid("Password");

			if(parameters.TryGetValue("Port", out var port) && !port.IsDeferred(resolved) && (!ushort.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number == 0))
				throw Invalid("Port");

			foreach(var key in new[] { "Secured", "TrustServerCertificate", "AllowPublicKeyRetrieval" })
			{
				if(parameters.TryGetValue(key, out var value) && !value.IsDeferred(resolved) && !bool.TryParse(value, out _))
					throw Invalid(key);
			}

			if(this.Name != "mssql" && parameters.ContainsKey("TrustServerCertificate"))
				throw Invalid("TrustServerCertificate");
			if(this.Name != "mysql" && parameters.ContainsKey("AllowPublicKeyRetrieval"))
				throw Invalid("AllowPublicKeyRetrieval");
		}

		public override void Prepare(MigrationPlan.Database database, string runtime = "linux-x64", bool resolved = false)
		{
			if(database == null || database.Provider != this.Name || !Identifier(database.Name) ||
				database.Settings == null || database.Options == null || database.Users == null)
				throw Invalid("Database");

			database.Settings = new(database.Settings, StringComparer.OrdinalIgnoreCase);
			database.Options = new(database.Options, StringComparer.OrdinalIgnoreCase);
			database.WindowsPath = runtime == "win-x64";

			var parameters = database.Settings;
			var options = database.Options;
			this.Validate(parameters, runtime, resolved);
			parameters.TryAdd("CommandTimeout", "300s");

			PrepareConnection();
			PrepareOptions();
			PrepareUsers();

			void PrepareConnection()
			{
				if(this.Name is not ("sqlite" or "duckdb"))
				{
					parameters.TryAdd("UserName", this.Name switch { "mssql" => "sa", "postgres" => "postgres", _ => "root" });
					parameters.TryAdd("Port", this.Name switch { "mssql" => "1433", "postgres" => "5432", "mysql" => "3306", _ => "6041" });
					if(!parameters["Port"].IsDeferred(resolved))
						parameters["Port"] = ushort.Parse(parameters["Port"], CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
					parameters.TryAdd("Timeout", "30s");
					parameters.TryAdd("Bootstrap", this.Name switch { "mssql" => "master", "postgres" => "postgres", "mysql" => "mysql", _ => "" });

					this.Require(parameters, "UserName");

					if(this.Name == "mssql")
					{
						parameters.TryAdd("Secured", "true");
						parameters.TryAdd("TrustServerCertificate", "false");
					}
					else if(this.Name == "mysql")
					{
						parameters.TryAdd("Secured", "false");
						parameters.TryAdd("AllowPublicKeyRetrieval", "true");
					}
					else if(this.Name == "tdengine")
						parameters.TryAdd("Secured", "false");
				}
			}

			void PrepareOptions()
			{
				string[] allowed = this.Name switch
				{
					"mysql" => ["CommandTimeout", "Charset", "Collation"],
					"postgres" => ["CommandTimeout", "Charset", "Collation", "CType", "Template", "Timezone", "ConnectionLimit"],
					"mssql" => ["CommandTimeout", "Collation"],
					"tdengine" => ["CommandTimeout", "Precision", "Keep", "Duration", "Replica"],
					"sqlite" => ["CommandTimeout", "Path", "Charset"],
					_ => ["CommandTimeout", "Path"],
				};

				foreach(var option in options)
				{
					if(!allowed.Contains(option.Key, StringComparer.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(option.Value) || option.Value.Contains('\0'))
						throw Invalid(option.Key);
				}

				options.TryAdd("CommandTimeout", parameters.Get("CommandTimeout"));
				if(!options["CommandTimeout"].IsDeferred(resolved))
					options.Seconds("CommandTimeout", 300);

				switch(this.Name)
				{
					case "mysql":
						PrepareMySql();
						break;
					case "postgres":
						PreparePostgres();
						break;
					case "tdengine":
						PrepareTimeSeries();
						break;
					case "sqlite":
						options.TryAdd("Charset", "UTF-8");
						if(!options["Charset"].IsDeferred(resolved))
						{
							options["Charset"] = options["Charset"].ToUpperInvariant() switch
							{
								"UTF-8" => "UTF-8",
								"UTF-16LE" => "UTF-16le",
								"UTF-16BE" => "UTF-16be",
								_ => throw Invalid("Charset"),
							};
						}

						goto case "duckdb";
					case "duckdb":
						if(database.Users.Count > 0 || !options.Get("Path").IsDeferred(resolved) && !MigrationRuntime.IsDatabasePath(options.Get("Path"), runtime))
							throw Invalid(database.Users.Count > 0 ? "Users" : "Path");

						break;
				}

				void PrepareMySql()
				{
					if(!options.ContainsKey("Charset") && !options.ContainsKey("Collation"))
					{
						options.Add("Charset", "utf8mb4");
						options.Add("Collation", "utf8mb4_0900_ai_ci");
					}
					else if(options.Get("Charset")?.Equals("utf8mb4", StringComparison.OrdinalIgnoreCase) == true)
						options.TryAdd("Collation", "utf8mb4_0900_ai_ci");

					foreach(var key in new[] { "Charset", "Collation" })
					{
						if(options.TryGetValue(key, out var value) && !value.IsDeferred(resolved) && !Regex.IsMatch(value, @"^[a-zA-Z0-9_]+$"))
							throw Invalid(key);
					}
				}

				void PreparePostgres()
				{
					options.TryAdd("Charset", "UTF8");
					options.TryAdd("Template", "template0");
					options.TryAdd("ConnectionLimit", "-1");

					if(!options["ConnectionLimit"].IsDeferred(resolved) &&
						(!int.TryParse(options["ConnectionLimit"], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var limit) || limit != -1 && limit <= 0))
						throw Invalid("ConnectionLimit");
				}

				void PrepareTimeSeries()
				{
					options.TryAdd("Precision", "ms");
					if(!options["Precision"].IsDeferred(resolved))
					{
						options["Precision"] = options["Precision"].ToLowerInvariant();
						if(options["Precision"] is not ("ms" or "us" or "ns"))
							throw Invalid("Precision");
					}

					options.TryAdd("Keep", "3650");
					var keep = options["Keep"].IsDeferred(resolved) ? (int?)null : Positive(options, "Keep");
					if(keep.HasValue)
						options.TryAdd("Duration", Math.Min(10, keep.Value).ToString(CultureInfo.InvariantCulture));

					if(options.TryGetValue("Duration", out var duration) && !duration.IsDeferred(resolved) && Positive(options, "Duration") > keep)
						throw Invalid("Duration");

					options.TryAdd("Replica", "1");
					if(!options["Replica"].IsDeferred(resolved) && options["Replica"] is not ("1" or "3"))
						throw Invalid("Replica");
				}
			}

			void PrepareUsers()
			{
				var users = new HashSet<string>(StringComparer.Ordinal);

				foreach(var user in database.Users)
				{
					if(user == null || !Identifier(user.Name) || user.Privileges == null || user.Roles == null || !users.Add(user.Name.IsDeferred(resolved) ? user.Name : user.Name.ToUpperInvariant()))
						throw Invalid("Users");

					if(string.IsNullOrWhiteSpace(user.Password) || user.Password.Contains('\0'))
						throw Invalid("Users.Password");

					if(!user.Permission.IsDeferred(resolved))
					{
						user.Permission = user.Permission?.ToLowerInvariant();
						if(user.Permission is not ("none" or "readonly" or "readwrite" or "admin"))
							throw Invalid("Permission");
					}

					if(this.Name == "mysql")
					{
						user.Host ??= "%";
						if(!Identifier(user.Host))
							throw Invalid("Host");
					}
					else if(user.Host != null)
						throw Invalid("Host");

					foreach(var role in user.Roles)
					{
						if(!Identifier(role))
							throw Invalid("Roles");
					}

					if(!user.Permission.IsDeferred(resolved) && !user.Privileges.Any(item => item.IsDeferred(resolved)))
						MigrationPrivileges.Validate(database, user);
				}
			}
		}
		#endregion

		#region 私有方法
		private static bool Identifier(string value) => !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl);
		private static InvalidDataException Invalid(string key) => new(string.Format(MigrationResources.ParameterValueInvalid_Message, key));
		private static int Positive(IReadOnlyDictionary<string, string> options, string key) =>
			int.TryParse(options.Get(key), NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : throw Invalid(key);
		#endregion
	}
}
