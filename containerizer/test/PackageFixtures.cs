using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Linq;
using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace Zongsoft.Tools.Containerizer.Tests;

internal static class PackageFixtures
{
	internal static void SetService(PackageReader.Descriptor package, string name, string unit)
	{
		package.Metadata[package.InstallPath.TrimEnd('/') + "/" + name] = unit;
		package.Application = Describe(package.InstallPath, name, unit);
	}

	internal static string Application(string root, string name, string unit)
	{
		var document = Describe(root, name, unit);
		return JsonSerializer.Serialize(new { version = 1, service = name, directory = document.Directory, command = document.Command });
	}

	private static ApplicationDocument Describe(string root, string name, string unit)
	{
		var lines = unit.Split('\n', StringSplitOptions.TrimEntries);
		var work = lines.First(line => line.StartsWith("WorkingDirectory=", StringComparison.Ordinal))[17..];
		var directory = ApplicationPath.Normalize(work);
		var command = lines.First(line => line.StartsWith("ExecStart=", StringComparison.Ordinal))[10..];
		root = ApplicationPath.Normalize(root).TrimEnd('/');

		return new()
		{
			Service = name,
			Directory = directory == root || directory == null || !directory.StartsWith(root + "/", StringComparison.Ordinal) ? "." : directory[(root.Length + 1)..],
			Command = command.Split(' ', StringSplitOptions.RemoveEmptyEntries),
		};
	}

	internal static string Write(string path, string name, Dictionary<string, string> entries, string architecture = "x64", Dictionary<string, byte[]> binaries = null, string installPath = null, Dictionary<string, byte[]> controls = null, string hardLink = null)
	{
		installPath ??= "/opt/" + name;
		var content = new Dictionary<string, byte[]>();
		foreach(var pair in entries)
			content.Add(pair.Key, Encoding.UTF8.GetBytes(pair.Value));

		if(!entries.ContainsKey(".application") && entries.TryGetValue(name + ".service", out var unit))
			content.Add(".application", Encoding.UTF8.GetBytes(Application(installPath, name + ".service", unit)));

		if(binaries != null)
		{
			foreach(var pair in binaries)
				content.Add(pair.Key, pair.Value);
		}

		using var output = File.Create(path);
		if(path.EndsWith(".tar.gz", StringComparison.Ordinal))
		{
			output.Write(Tar(content, new() { ["PackageName"] = name, ["Architecture"] = architecture, ["Version"] = "1.0.0", ["InstallPath"] = installPath }));
			File.WriteAllText(path[..^7] + ".sh", "#!/bin/sh\nexit 0\n");
		}
		else
		{
			var files = new Dictionary<string, byte[]>();
			foreach(var pair in content)
				files[pair.Key.StartsWith(".root/", StringComparison.Ordinal) ? pair.Key[6..] : installPath.Trim('/') + "/" + pair.Key] = pair.Value;

			if(path.EndsWith(".deb", StringComparison.Ordinal))
			{
				output.Write("!<arch>\n"u8);
				Ar(output, "debian-binary", "2.0\n"u8.ToArray());
				controls ??= [];
				controls.Add("control", Encoding.UTF8.GetBytes($"Package: {name}\nVersion: 1.0.0\nArchitecture: {(architecture == "x64" ? "amd64" : architecture)}\nInstallPath: {installPath}\n"));
				Ar(output, "control.tar.gz", Tar(controls));
				Ar(output, "data.tar.gz", Tar(files));
			}
			else
			{
				var lead = new byte[96];
				new byte[] { 0xed, 0xab, 0xee, 0xdb }.CopyTo(lead, 0);
				output.Write(lead);
				Header(output, []);
				Header(output, new() { [1000] = name, [1001] = "1.0.0", [1022] = architecture == "arm64" ? "aarch64" : "x86_64", [1125] = "gzip", [1000003] = installPath });
				using var gzip = new GZipStream(output, CompressionLevel.Optimal, true);

				foreach(var pair in files)
				{
					if(pair.Key == hardLink)
					{
						Cpio(gzip, pair.Key + ".link", [], 2);
						Cpio(gzip, pair.Key, pair.Value, 2);
					}
					else
						Cpio(gzip, pair.Key, pair.Value);
				}

				Cpio(gzip, "TRAILER!!!", []);
			}
		}

		return path;
	}

	private static byte[] Tar(Dictionary<string, byte[]> files, Dictionary<string, string> metadata = null)
	{
		using var output = new MemoryStream();
		using(var gzip = new GZipStream(output, CompressionLevel.Optimal, true))
		using(var writer = new TarWriter(gzip))
		{
			if(metadata != null)
				writer.WriteEntry(new PaxGlobalExtendedAttributesTarEntry(metadata));

			foreach(var pair in files)
			{
				using var content = new MemoryStream(pair.Value);
				writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, pair.Key) { DataStream = content });
			}
		}

		return output.ToArray();
	}

	private static void Ar(Stream output, string name, byte[] content)
	{
		var header = name.PadRight(16) + "0".PadRight(12) + "0".PadRight(6) + "0".PadRight(6) + "100644".PadRight(8) + content.Length.ToString(CultureInfo.InvariantCulture).PadRight(10) + "`\n";
		output.Write(Encoding.ASCII.GetBytes(header));
		output.Write(content);

		if(content.Length % 2 != 0)
			output.WriteByte(10);
	}

	private static void Header(Stream output, Dictionary<int, string> fields)
	{
		using var data = new MemoryStream();
		using var indices = new MemoryStream();

		foreach(var pair in fields)
		{
			var entry = new byte[16];
			BinaryPrimitives.WriteInt32BigEndian(entry, pair.Key);
			BinaryPrimitives.WriteInt32BigEndian(entry.AsSpan(4), 6);
			BinaryPrimitives.WriteInt32BigEndian(entry.AsSpan(8), (int)data.Length);
			BinaryPrimitives.WriteInt32BigEndian(entry.AsSpan(12), 1);
			indices.Write(entry);
			data.Write(Encoding.UTF8.GetBytes(pair.Value + '\0'));
		}

		var header = new byte[16];
		new byte[] { 0x8e, 0xad, 0xe8, 1 }.CopyTo(header, 0);
		BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(8), fields.Count);
		BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(12), (int)data.Length);
		output.Write(header);
		output.Write(indices.ToArray());
		output.Write(data.ToArray());
	}

	private static void Cpio(Stream output, string name, byte[] content, uint links = 1)
	{
		var bytes = Encoding.UTF8.GetBytes(name + '\0');
		var fields = new uint[] { links, 0x81a4, 0, 0, links, 0, (uint)content.Length, 0, 0, 0, 0, (uint)bytes.Length, 0 };
		var header = new StringBuilder("070701");

		foreach(var field in fields)
			header.Append(field.ToString("x8", CultureInfo.InvariantCulture));

		output.Write(Encoding.ASCII.GetBytes(header.ToString()));
		output.Write(bytes);
		output.Write(new byte[(4 - (110 + bytes.Length) % 4) % 4]);
		output.Write(content);
		output.Write(new byte[(4 - content.Length % 4) % 4]);
	}
}
