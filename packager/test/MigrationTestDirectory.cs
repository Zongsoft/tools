using System;
using System.IO;
using System.Text;

namespace Zongsoft.Tools.Packager.Tests;

internal sealed class MigrationTestDirectory : IDisposable
{
	#region 构造函数
	public MigrationTestDirectory()
	{
		this.Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ZongsoftMigrationTests", Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(this.Path);
	}
	#endregion

	#region 属性定义
	public string Path { get; }
	#endregion

	#region 辅助方法
	public string Write(string relative, string content) => this.WriteText(relative, content.Replace("\r\n", "\n").Replace("\n", "\r\n"));

	public string WriteProgram(string relative, string content = "#!/bin/sh\nexit 0\n") => this.WriteText(relative, content);

	private string WriteText(string relative, string content)
	{
		var path = System.IO.Path.GetFullPath(System.IO.Path.Combine(this.Path, relative));
		if(!path.StartsWith(this.Path + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
			throw new InvalidOperationException("Fixture path escapes its owned directory.");
		Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
		File.WriteAllText(path, content, new UTF8Encoding(false));
		return path;
	}

	public void Dispose()
	{
		if(Directory.Exists(this.Path))
			Directory.Delete(this.Path, true);
	}
	#endregion
}
