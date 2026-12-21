using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;

namespace Zongsoft.Tools.Packager.Tests;

partial class PackageArtifactTest
{
	#region 应用快照
	[Theory]
	[InlineData("tar")]
	[InlineData("deb")]
	[InlineData("rpm")]
	public void ApplicationSnapshotKeepsValidatedFilesUntilEncodingEnds(string format)
	{
		using var directory = new MigrationTestDirectory();
		var service = directory.Write("source/worker.service", "\uFEFF[Service]\nWorkingDirectory=/opt/zongsoft/web\nExecStart=dotnet app.dll --first\n");
		var metadata = directory.Write("source/app.runtimeconfig.json", """{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}""");
		var assembly = directory.Write("source/app.dll", "assembly");
		var source = Path.GetDirectoryName(service);
		var package = CreatePackage(format, source);
		package.Options["daemon"] = "worker.service";
		package.Options["runtime"] = "dotnet";
		package.Entries.Load(source, ["app.dll", "app.runtimeconfig.json"]);
		package.Scriptor.Script();

		var original = File.ReadAllBytes(service);
		var configuration = File.ReadAllBytes(metadata);
		var prefix = format == "tar" ? "" : "opt/zongsoft/web/";
		var unit = Find("worker.service");

		// 在文档生成与编码器读取之间替换等长内容，大小和修改时间均不能用于判断内容相同。
		using(package.Entries.PrepareDocuments())
		{
			Replace(service, "--first", "--other");
			Replace(metadata, "10.0.0", "11.0.0");
			Replace(assembly, "assembly", "modified");

			var captured = Find("worker.service");
			Assert.Equal(unit.Source, captured.Source);
			Assert.Equal(unit.Mode, captured.Mode);
			Assert.Equal(unit.ModifiedTime, captured.ModifiedTime);
			Assert.Equal(original, Read(captured));
			Assert.Equal(configuration, Read(Find("app.runtimeconfig.json")));
			Assert.Equal("assembly"u8.ToArray(), Read(Find("app.dll")));
			using var document = JsonDocument.Parse(Read(Find(".application")));
			Assert.Equal("--first", document.RootElement.GetProperty("command")[2].GetString());
		}

		// 同一包对象再次制包时须使用新的源内容。
		var output = Path.Combine(directory.Path, "output");
		package.Pack(output, false);
		var path = Path.Combine(output, package.FileName);
		var entries = ReadArchive(path, format);
		var content = Assert.Single(entries, item => item.Name == prefix + "worker.service").Content;
		Assert.Equal(File.ReadAllBytes(service), content);
		Assert.Equal(File.ReadAllBytes(metadata), Assert.Single(entries, item => item.Name == prefix + "app.runtimeconfig.json").Content);
		Assert.Equal(File.ReadAllBytes(assembly), Assert.Single(entries, item => item.Name == prefix + "app.dll").Content);
		using var next = JsonDocument.Parse(Assert.Single(entries, item => item.Name == prefix + ".application").Content);
		Assert.Equal("--other", next.RootElement.GetProperty("command")[2].GetString());

		if(format == "rpm")
			AssertRpmDigest(path, "/" + prefix, "worker.service", content);

		Package.Entry Find(string name) => Assert.Single(package.Entries, item => item.EntryName == prefix + name);

		static byte[] Read(Package.Entry entry)
		{
			using var input = entry.OpenRead();
			Assert.False(input.CanWrite);
			var bytes = new byte[(int)entry.Size];
			input.ReadExactly(bytes);
			return bytes;
		}

		static void Replace(string path, string before, string after)
		{
			var time = File.GetLastWriteTimeUtc(path);
			var value = Encoding.UTF8.GetString(File.ReadAllBytes(path));
			File.WriteAllBytes(path, Encoding.UTF8.GetBytes(value.Replace(before, after, StringComparison.Ordinal)));
			File.SetLastWriteTimeUtc(path, time);
		}
	}

	[Theory]
	[InlineData("tar", false, null, null, "bin/app.dll")]
	[InlineData("rpm", false, "provided", null, "bin/app.dll")]
	[InlineData("deb", true, null, "dotnet exec bin/app.dll", "bin/app.dll")]
	[InlineData("rpm", true, "provided", "python3 bin/worker", "bin/worker")]
	[InlineData("tar", false, null, "java -jar bin/worker.jar", "bin/worker.jar")]
	[InlineData("deb", false, "provided", "node /srv/share/main.js", "/srv/share/main.js")]
	public void ApplicationSnapshotKeepsSelectedEntriesWithoutBuiltInRuntime(string format, bool existing, string runtime, string command, string target)
	{
		using var directory = new MigrationTestDirectory();
		var name = command == null ? "zongsoft.web.dll" : "payload";
		var file = directory.Write("source/" + name, "original");
		var source = Path.GetDirectoryName(file);
		var package = CreatePackage(format, source);
		package.Options["daemon"] = existing ? "worker.service" : "worker";

		if(runtime != null)
			package.Options["runtime"] = runtime;

		if(existing)
			directory.Write("source/worker.service", $"[Service]\nWorkingDirectory=/opt/zongsoft/web\nExecStart={command}\n");
		else if(command != null)
			package.Options["daemon-command"] = command;

		package.Entries.Load(source, [name + ":" + target, name + ":copy.bin"]);
		package.Scriptor.Script();
		var timestamp = File.GetLastWriteTimeUtc(file);
		var selected = Path.GetFileName(target);

		using(package.Entries.PrepareDocuments())
		{
			// 自动生成的 DLL 命令和显式解释器命令都只固定所用的安装条目。
			File.WriteAllBytes(file, "modified"u8.ToArray());
			File.SetLastWriteTimeUtc(file, timestamp);
			Assert.Equal("original", Read(selected));
			Assert.Equal("modified", Read("copy.bin"));
			Assert.Equal("original", Read(selected));
		}

		Assert.Equal("modified", Read(selected));

		string Read(string filename)
		{
			var entry = Assert.Single(package.Entries, item => Path.GetFileName(item.EntryName) == filename);
			using var reader = new StreamReader(entry.OpenRead());
			return reader.ReadToEnd();
		}
	}

	[Theory]
	[InlineData("tar")]
	[InlineData("deb")]
	[InlineData("rpm")]
	public void ApplicationSnapshotStreamsLargeProgramsAndPreservesAliases(string format)
	{
		using var directory = new MigrationTestDirectory();
		var file = directory.Write("source/worker.bin", "");

		using(var output = File.Create(file))
		{
			output.Write("#!/bin/sh\nexit 0\n"u8);
			output.SetLength(8 * 1024 * 1024);
		}

		if(!OperatingSystem.IsWindows())
			File.SetUnixFileMode(file, Utility.Unix.Mode644);

		var source = Path.GetDirectoryName(file);
		var package = CreatePackage(format, source);
		package.Options["daemon"] = "worker";
		package.Options["daemon-command"] = "./worker";
		package.Entries.Load(source, ["worker.bin:worker", "worker.bin:copy.bin"]);
		package.Scriptor.Script();
		var baseline = GetTemporaryBuffers();
		var before = GC.GetAllocatedBytesForCurrentThread();

		using(package.Entries.PrepareDocuments())
		{
			Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 4 * 1024 * 1024);
			var program = Assert.Single(package.Entries, entry => Path.GetFileName(entry.EntryName) == "worker");
			var alias = Assert.Single(package.Entries, entry => Path.GetFileName(entry.EntryName) == "copy.bin");
			Assert.Equal(Utility.Unix.Mode755, program.Mode);
			Assert.Equal(Utility.Unix.Mode644, alias.Mode);
			byte[] hash;

			using(var original = File.OpenRead(file))
				hash = SHA256.HashData(original);

			File.Delete(file);
			using var first = program.OpenRead();
			using var second = program.OpenRead();
			Assert.False(first.CanWrite);
			Assert.Equal((int)'#', first.ReadByte());
			Assert.Equal(hash, SHA256.HashData(second));
			Assert.Equal(1, first.Position);
		}

		Assert.Equal(baseline, GetTemporaryBuffers());
	}

	[Theory]
	[InlineData("tar", true)]
	[InlineData("tar", false)]
	[InlineData("deb", true)]
	[InlineData("deb", false)]
	[InlineData("rpm", true)]
	[InlineData("rpm", false)]
	public void ApplicationSnapshotDisposesBuffersOnValidationAndEncodingFailures(string format, bool validation)
	{
		using var directory = new MigrationTestDirectory();
		var file = directory.Write("source/app.dll", "");

		using(var stream = File.OpenWrite(file))
			stream.SetLength(2 * 1024 * 1024);

		var other = directory.Write("source/other.txt", "payload");
		var metadata = directory.Write("source/app.runtimeconfig.json", """{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}""");
		var source = Path.GetDirectoryName(file);
		var package = CreatePackage(format, source);
		package.Options["daemon"] = "worker";
		package.Options["daemon-command"] = "dotnet app.dll";
		package.Options["runtime"] = "dotnet";
		package.Entries.Load(source, ["app.dll", "app.runtimeconfig.json", "other.txt"]);
		package.Scriptor.Script();
		var baseline = GetTemporaryBuffers();
		var previous = directory.Write("output/" + package.FileName, "previous");
		var output = Path.GetDirectoryName(previous);

		if(validation)
		{
			File.AppendAllText(metadata, " ");
			Assert.Throws<InvalidDataException>(() => package.Pack(output, true));
		}
		else
		{
			File.Delete(other);
			Assert.Throws<FileNotFoundException>(() => package.Pack(output, true));
		}

		Assert.Equal("previous", File.ReadAllText(previous));
		Assert.Equal(baseline, GetTemporaryBuffers());
	}
	#endregion
}
