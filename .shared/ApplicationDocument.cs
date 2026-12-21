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
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;

#if PACKAGER
namespace Zongsoft.Tools.Packager;
#else
namespace Zongsoft.Tools.Containerizer;
#endif

/// <summary>安装根的应用交接文档，只记录主服务启动事实与应用显式声明的运行要求。</summary>
internal sealed partial class ApplicationDocument
{
	#region 常量定义
	public const string FileName = ".application";
	private const int FORMAT_VERSION = 1;
	#endregion

	#region 静态字段
	private static readonly JsonSerializerOptions _options = new()
	{
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
		AllowDuplicateProperties = false,
		UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
		MaxDepth = BindingDocument.MaximumDepth,
	};
	#endregion

	#region 构造函数
	public ApplicationDocument() { }

	public ApplicationDocument(string runtime, string[] libraries)
	{
		if(runtime != null)
			this.Runtime = runtime;

		if(libraries != null)
			this.Libraries = libraries;
	}
	#endregion

	#region 公共属性
	[JsonRequired]
	public int Version { get; init; } = FORMAT_VERSION;
	[JsonRequired]
	public string Service { get; init; }
	[JsonRequired]
	public string Directory { get; init; }
	[JsonRequired]
	public string[] Command { get; init; }
	public string Runtime
	{
		get => this.RequiredRuntime?.ToString();
		init => this.RequiredRuntime = TryParseRuntime(value, out var runtime) ? runtime : throw Invalid("runtime", value ?? "empty");
	}
	public string[] Libraries { get; init => field = NormalizeLibraries(value); }
	#endregion

	#region 内部属性
	internal RuntimeRequirement RequiredRuntime { get; private init; }
	#endregion

	#region 公共方法
	public static bool IsServiceName(string name) => !string.IsNullOrEmpty(name) &&
		!name.EndsWith("@.service", StringComparison.Ordinal) && Regex.IsMatch(name, @"\A[A-Za-z0-9][A-Za-z0-9._@-]*\.service\z");

	public byte[] Serialize()
	{
		this.Validate();
		var data = JsonSerializer.SerializeToUtf8Bytes(this, _options);
		return data.Length <= BindingDocument.MaximumLength ? data : throw Invalid(FileName, "size");
	}

	public static ApplicationDocument Deserialize(ReadOnlySpan<byte> data)
	{
		if(data.Length > BindingDocument.MaximumLength)
			throw Invalid(FileName, "size");

		try
		{
			var document = JsonSerializer.Deserialize<ApplicationDocument>(data, _options) ?? throw Invalid(FileName, "null");
			document.Validate();
			return document;
		}
		catch(JsonException exception)
		{
			throw Invalid(exception.Path ?? FileName, "JSON", exception);
		}
	}

	public static InvalidDataException Invalid(string field, string rule, Exception inner = null) =>
		new(string.Format(Properties.Resources.ApplicationInvalid_Message, field, rule), inner);
	#endregion

	#region 私有方法
	private static string[] ParseCommand(string text, string rule)
	{
		if(ApplicationCommand.TryParse(text, out var arguments, out var relativeProgram))
			return arguments;

		if(relativeProgram != null)
			throw new InvalidDataException(string.Format(Properties.Resources.ApplicationCommand_RelativeProgram, relativeProgram));

		throw Invalid("command", rule);
	}

	private void Validate()
	{
		if(this.Version != FORMAT_VERSION)
			throw Invalid("version", "unsupported");

		if(!IsRelative(this.Service) || !IsServiceName(Path.GetFileName(this.Service)))
			throw Invalid("service", "path");

		if(this.Directory != "." && !IsRelative(this.Directory))
			throw Invalid("directory", "path");

		if(this.Command == null || !this.Command.SequenceEqual(ParseCommand(string.Join(' ', this.Command), "argv"), StringComparer.Ordinal))
			throw Invalid("command", "argv");

		static bool IsRelative(string path) => !string.IsNullOrEmpty(path) && !path.StartsWith('/') && path == ApplicationPath.Normalize(path) &&
			ApplicationCommand.IsAbsolutePath("/" + path);
	}
	#endregion
}
