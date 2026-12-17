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
using System.Buffers.Binary;
using System.Collections.Generic;

using Zongsoft.Tools.Migrator.Migration;

namespace Zongsoft.Tools.Migrator;

/// <summary>Collects the complete native migrator publication for the target runtime.</summary>
public sealed class MigrationBundle : IDisposable
{
	#region 常量定义
	private const string RUNNER = "Zongsoft.Tools.Migrator.Executor";
	private const string LOADER = "ld-musl";
	private const string LIBRARY = ".library";
	internal const UnixFileMode MODE_600 = UnixFileMode.UserRead | UnixFileMode.UserWrite;
	private const UnixFileMode MODE_644 = MODE_600 | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
	internal const UnixFileMode MODE_755 = MODE_644 | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
	#endregion

	#region 成员字段
	private readonly List<Entry> _entries = [];
	private readonly string _temporary;
	#endregion

	#region 构造函数
	private MigrationBundle(MigrationPlan plan)
	{
		this.Runtime = plan.Runtime;
		this.Fingerprint = plan.Fingerprint();
		_temporary = Directory.CreateTempSubdirectory("zongsoft-migration-").FullName;
	}
	#endregion

	#region 公共属性
	/// <summary>获取生成文件的只读视图；文件只在本对象释放前有效。</summary>
	public IReadOnlyList<Entry> Entries => _entries;
	public string Runtime { get; }
	public string Fingerprint { get; }
	internal bool IsWindows => this.Runtime == "win-x64";
	#endregion

	#region 公共方法
	/// <summary>收集目标原生运行器并生成共用文件集，不连接外部服务。</summary>
	/// <param name="plan">包含已预处理 SQL 内容的执行计划。</param>
	/// <param name="defaultStateDirectory">安装时的默认状态目录；独立入口为空，必须由外部脚本传入。</param>
	/// <param name="runtimeDirectory">按 RID 组织的原生产物根目录；为空时使用程序目录或 NuGet 包 tools 目录下的 .migrator。</param>
	/// <returns>拥有临时文件的文件集，调用方使用完毕后必须释放。</returns>
	public static MigrationBundle Build(MigrationPlan plan, string defaultStateDirectory, string runtimeDirectory = null)
	{
		plan.Validate();
		var bundle = new MigrationBundle(plan);

		try
		{
			bundle.AddRuntime(runtimeDirectory ?? GetRuntimeDirectory());

			foreach(var script in plan.Steps.SelectMany(step => step.Scripts))
				bundle.AddText(script.Path, script.Content, MODE_644, false);

			bundle.AddText("migration.json", plan.Serialize(), MODE_600);
			bundle.AddText("id", bundle.Fingerprint, MODE_644);

			if(bundle.IsWindows)
				bundle.AddText("migrate.cmd", CreateWindowsEntry(), MODE_755, false);
			else
				bundle.AddText("migrate.sh", bundle.CreateUnixEntry(defaultStateDirectory), MODE_755, false);

			return bundle;
		}
		catch { bundle.Dispose(); throw; }
	}

	// Shell 的命令替换会丢弃末尾换行，先检查字节数再比较指纹。
	internal string GetUnixMarkerCheck(string path) =>
		$$"""[ -f "{{path}}" ] && [ "$(wc -c < "{{path}}")" -eq {{this.Fingerprint.Length}} ] && [ "$(cat "{{path}}")" = '{{this.Fingerprint}}' ]""";
	#endregion

	#region 私有方法
	private static string GetRuntimeDirectory()
	{
		var directory = Path.Combine(AppContext.BaseDirectory, ".migrator");
		return Directory.Exists(directory) ? directory : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", ".migrator"));
	}

	private void AddRuntime(string directory)
	{
		directory = Path.Combine(directory, this.Runtime);
		var runner = this.IsWindows ? RUNNER + ".exe" : RUNNER;
		Validate(directory, runner, this.Runtime);

		if(!this.IsWindows)
			Validate(directory, LOADER, this.Runtime);

		foreach(var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).OrderBy(path => path, StringComparer.Ordinal))
		{
			if(Path.GetExtension(path).ToLowerInvariant() is ".pdb" or ".dbg" or ".dwo" or ".lib" or ".exp")
				continue;

			var relative = Path.GetRelativePath(directory, path).Replace('\\', '/');
			this.AddFile(path, $"{LIBRARY}/{relative}", relative == runner || relative == LOADER ? MODE_755 : MODE_644);
		}

		static void Validate(string directory, string name, string runtime)
		{
			var executable = Path.Combine(directory, name);

			if(!File.Exists(executable))
				throw new FileNotFoundException(Properties.Resources.MigrationRuntimeMissing_Message, executable);

			using var stream = File.OpenRead(executable);
			using var reader = new BinaryReader(stream);
			var valid = false;

			if(runtime == "win-x64")
			{
				if(stream.Length >= 64 && reader.ReadUInt16() == 0x5A4D)
				{
					stream.Position = 60;
					var offset = reader.ReadInt32();

					if(offset >= 64 && offset <= stream.Length - 6)
					{
						stream.Position = offset;
						valid = reader.ReadUInt32() == 0x00004550 && reader.ReadUInt16() == 0x8664;
					}
				}
			}
			else
			{
				var header = reader.ReadBytes(20);
				valid = header.Length == 20 && header[0] == 0x7F && header[1] == 'E' && header[2] == 'L' && header[3] == 'F' &&
					header[4] == 2 && header[5] == 1 && BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(18)) == (runtime == "linux-x64" ? 62 : 183);
			}

			if(!valid)
				throw new InvalidDataException(string.Format(Properties.Resources.MigrationRuntimeInvalid_Message, name, runtime));
		}
	}

	private void AddFile(string path, string name, UnixFileMode mode)
	{
		var file = new FileInfo(path);
		_entries.Add(new(path, name, file.Length, new DateTimeOffset(file.LastWriteTimeUtc).ToUnixTimeSeconds(), mode));
	}

	private void AddText(string name, string text, UnixFileMode mode, bool normalize = true)
	{
		var path = Path.Combine(_temporary, Guid.NewGuid().ToString("N"));
		File.WriteAllText(path, normalize ? text.ReplaceLineEndings("\n") : text);
		this.AddFile(path, name, mode);
	}

	private string CreateUnixEntry(string state) => ($$"""
		#!/bin/sh
		set -eu
		BASE_DIR=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
		STATE_DIR=${2:-{{ShellUtility.QuoteArgument(state)}}}
		if [ -z "$STATE_DIR" ]; then exit 2; fi
		if [ "${1:-apply}" = check ]; then
			if {{this.GetUnixMarkerCheck("$STATE_DIR/ready")}} &&
				{{this.GetUnixMarkerCheck("$BASE_DIR/id")}}; then
				exit 0
			fi
			{{ShellUtility.GetErrorScript(nameof(Properties.Resources.MigrationNotCompleted))}}
			exit 1
		fi
		LIBRARY_DIR="$BASE_DIR/{{LIBRARY}}"
		export ICU_DATA="$LIBRARY_DIR"
		exec "$LIBRARY_DIR/{{LOADER}}" --library-path "$LIBRARY_DIR" "$LIBRARY_DIR/{{RUNNER}}" "${1:-apply}" "$BASE_DIR/migration.json" "$STATE_DIR"
		""" + "\n").ReplaceLineEndings("\n");

	private static string CreateWindowsEntry() => ($$"""
		@echo off
		setlocal DisableDelayedExpansion
		set "ACTION=%~1"
		if not defined ACTION set "ACTION=apply"
		if "%~2"=="" exit /b 2
		"%~dp0{{LIBRARY}}\{{RUNNER}}.exe" "%ACTION%" "%~dp0migration.json" "%~2"
		exit /b %errorlevel%
		""" + "\n").ReplaceLineEndings("\r\n");
	#endregion

	#region 释放资源
	public void Dispose()
	{
		if(Directory.Exists(_temporary))
			Directory.Delete(_temporary, true);
	}
	#endregion

	#region 嵌套类型
	public readonly record struct Entry(string Source, string EntryName, long FileSize, long ModifiedTime, UnixFileMode Mode)
	{
		public Stream OpenRead() => File.OpenRead(this.Source);
	}
	#endregion
}
