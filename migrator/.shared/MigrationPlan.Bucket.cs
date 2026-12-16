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
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Zongsoft.Tools.Migrator.Migration;

public sealed partial class MigrationPlan
{
	public sealed class Bucket
	{
		#region 公共属性
		public string Name { get; set; }
		public bool Public { get; set; }
		public string Access { get; set; }
		public EncryptionOptions Encryption { get; set; }
		public string Versioning { get; set; }
		public Dictionary<string, string> Tags { get; set; }
		#endregion

		#region 内部属性
		internal string DisplayName { get; set; }
		#endregion

		#region 公共方法
		public void Validate(bool resolved = false)
		{
			if(!this.Name.IsDeferred(resolved) && !IsValidName(this.Name))
				throw new InvalidDataException(MigrationResources.PlanInvalid_Message);

			if(this.Access != null && (!this.Access.IsDeferred() || this.Public || resolved))
				throw new InvalidDataException(MigrationResources.PlanInvalid_Message);

			if(!this.Versioning.IsDeferred(resolved) && this.Versioning is not (null or "enabled" or "suspended"))
				throw new InvalidDataException(MigrationResources.PlanInvalid_Message);

			if(this.Encryption != null)
			{
				var mode = this.Encryption.Mode;
				if(!mode.IsDeferred(resolved) && (mode is not ("sse-s3" or "sse-kms") || this.Encryption.Key != null && mode != "sse-kms"))
					throw new InvalidDataException(MigrationResources.PlanInvalid_Message);

				if(this.Encryption.Key != null && string.IsNullOrWhiteSpace(this.Encryption.Key))
					throw new InvalidDataException(MigrationResources.PlanInvalid_Message);
			}

			if(this.Tags == null)
				return;

			if(this.Tags.Count > 50)
				throw new InvalidDataException(MigrationResources.PlanInvalid_Message);

			foreach(var tag in this.Tags)
			{
				if(string.IsNullOrEmpty(tag.Key) || tag.Key.StartsWith("aws:", StringComparison.OrdinalIgnoreCase) ||
					tag.Key.Length > 128 && !tag.Key.IsDeferred(resolved) ||
					tag.Value == null || tag.Value.Length > 256 && !tag.Value.IsDeferred(resolved))
					throw new InvalidDataException(MigrationResources.PlanInvalid_Message);
			}
		}

		internal static bool IsValidName(string name) => name != null &&
			Regex.IsMatch(name, @"^[a-z0-9][a-z0-9.-]{1,61}[a-z0-9]\z") && !name.Contains("..") && !System.Net.IPAddress.TryParse(name, out _);
		#endregion

		#region 嵌套类型
		public sealed class EncryptionOptions
		{
			#region 公共属性
			public string Mode { get; set; }
			public string Key { get; set; }
			#endregion
		}
		#endregion
	}
}
