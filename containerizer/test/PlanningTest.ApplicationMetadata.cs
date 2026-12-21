using System.IO;
using System.Text;
using System.Formats.Tar;
using System.IO.Compression;
using System.Collections.Generic;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class PlanningTest
{
	[Theory]
	[InlineData("tar.gz", false)]
	[InlineData("tar.gz", true)]
	[InlineData("deb", false)]
	[InlineData("deb", true)]
	[InlineData("rpm", false)]
	[InlineData("rpm", true)]
	public void ApplicationMetadataUsesOnlyTheRootDocumentsAndSelectedService(string format, bool documentFirst)
	{
		var payload = new Dictionary<string, byte[]>
		{
			["templates/.application"] = [],
			["examples/.application"] = [0xff, 0xfe],
			["templates/.bindings"] = [0xff],
			["templates/other.service"] = [],
			["helper.service"] = [0xff],
			["templates/" + MAIN_UNIT] = new byte[BindingDocument.MaximumLength + 1],
			[".root/opt/another/.application"] = [0xff],
		};
		var path = this.WriteMetadataPackage(format, documentFirst, payload);
		this.Write("settings.txt", "local");
		var input = this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\n[api]\npackage={Path.GetFileName(path)}\nruntime=java\nfile!templates/.application=settings.txt\nfile!helper.service=settings.txt\n");
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		var draft = builder.Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		var app = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(draft), make: true)));

		Assert.Equal(MAIN_UNIT, app.Package.Application.Service);
		Assert.Equal(MAIN_COMMAND.Split(' '), app.Plan.Entrypoint);
		Assert.Equal("2310:2410", app.Plan.User);
		Assert.Equal(2, app.Configuration.Count);
		Assert.Equal(3, app.Package.Metadata.Count);
		Assert.Contains("/opt/company/server/" + MAIN_UNIT, app.Package.Metadata.Keys);
		Assert.Contains("/opt/company/server/templates/.application", app.Package.Entries.Keys);
		Assert.Contains("/opt/company/server/helper.service", app.Package.Entries.Keys);
	}

	[Theory]
	[InlineData("tar.gz", ".application")]
	[InlineData("deb", ".application")]
	[InlineData("rpm", ".application")]
	[InlineData("tar.gz", ".bindings")]
	[InlineData("deb", ".bindings")]
	[InlineData("rpm", ".bindings")]
	[InlineData("tar.gz", MAIN_UNIT)]
	[InlineData("deb", MAIN_UNIT)]
	[InlineData("rpm", MAIN_UNIT)]
	public void ApplicationMetadataRejectsEmptyRequiredFilesWithTheInstalledPath(string format, string file)
	{
		var path = this.WriteMetadataPackage(format, false, new() { [file] = [] });
		var error = Assert.Throws<ContainerizationException>(() => PackageReader.Read(path));
		Assert.Equal(2, error.Code);
		Assert.Contains("/opt/company/server/" + file, error.Message);
	}

	[Theory]
	[InlineData("tar.gz")]
	[InlineData("deb")]
	[InlineData("rpm")]
	public void ApplicationMetadataRejectsAnInvalidSelectedServiceRegardlessOfOrder(string format)
	{
		foreach(var first in new[] { false, true })
		{
			foreach(var bytes in new[] { new byte[BindingDocument.MaximumLength + 1], new byte[] { 0xff, 0xfe }, System.Array.Empty<byte>() })
			{
				var path = this.WriteMetadataPackage(format, first, new() { [MAIN_UNIT] = bytes });
				var error = Assert.Throws<ContainerizationException>(() => PackageReader.Read(path));
				Assert.Equal(2, error.Code);
				Assert.Contains("/opt/company/server/" + MAIN_UNIT, error.Message);
			}
		}
	}

	[Theory]
	[InlineData("tar.gz")]
	[InlineData("deb")]
	[InlineData("rpm")]
	public void ApplicationMetadataDoesNotPromoteNestedDocumentsOrAuxiliaryServices(string format)
	{
		var path = PackageFixtures.Write(Path.Combine(_root, "sample." + format), "sample", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["templates/.application"] = DescribeApplication("java"),
			[MAIN_UNIT] = MAIN_SERVICE,
		}, installPath: "/opt/company/server");
		var package = PackageReader.Read(path);
		Assert.Null(package.Application);
		Assert.Equal("/opt/company/server/.bindings", Assert.Single(package.Metadata).Key);
		var input = this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\n[api]\npackage={Path.GetFileName(path)}\nruntime=java\n");
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input), planning: true)));
		Assert.Equal(2, error.Code);
		Assert.Contains(".application", error.Message);
	}

	[Theory]
	[InlineData("tar.gz")]
	[InlineData("deb")]
	[InlineData("rpm")]
	public void ApplicationMetadataAllowsEmptyPayloadExtraction(string format)
	{
		var path = this.WriteMetadataPackage(format, true, new() { ["empty.txt"] = [] });
		var destination = Path.Combine(_root, "empty.txt");
		PackageReader.Extract(PackageReader.Read(path), new Dictionary<string, string> { ["/opt/company/server/empty.txt"] = destination });
		Assert.Empty(File.ReadAllBytes(destination));
	}

	[Fact]
	public void ExtractionRejectsChangedPayloadBeforeWriting()
	{
		var path = this.WriteMetadataPackage("rpm", true, new() { ["site.pem"] = [1] });
		var package = PackageReader.Read(path);
		var destination = Path.Combine(_root, "site.pem");
		File.AppendAllText(path, "changed");
		var error = Assert.Throws<ContainerizationException>(() => PackageReader.Extract(package, new Dictionary<string, string> { ["/opt/company/server/site.pem"] = destination }));
		Assert.Equal(2, error.Code);
		Assert.False(File.Exists(destination));
	}

	[Theory]
	[InlineData(null)]
	[InlineData("/opt/another")]
	public void ApplicationMetadataRejectsATarDocumentReadUnderAnotherRoot(string initialRoot)
	{
		var path = Path.Combine(_root, "sample.tar.gz");
		this.Write("sample.sh", "fixture");

		using(var output = File.Create(path))
		using(var gzip = new GZipStream(output, CompressionLevel.Fastest))
		using(var writer = new TarWriter(gzip))
		{
			if(initialRoot != null)
				WriteHeader(initialRoot);

			WriteFile(".application", DescribeApplication("java"));
			WriteHeader("/opt/company/server");
			WriteFile(".bindings", """{"version":1,"bindings":[],"sites":[]}""");
			WriteFile(MAIN_UNIT, MAIN_SERVICE);

			void WriteHeader(string root) => writer.WriteEntry(new PaxGlobalExtendedAttributesTarEntry(new Dictionary<string, string>
			{
				["PackageName"] = "sample",
				["Version"] = "1.0",
				["Architecture"] = "x64",
				["InstallPath"] = root,
			}));

			void WriteFile(string name, string text)
			{
				using var data = new MemoryStream(Encoding.UTF8.GetBytes(text));
				writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = data });
			}
		}

		var error = Assert.Throws<ContainerizationException>(() => PackageReader.Read(path));
		Assert.Equal(2, error.Code);
		Assert.Contains("InstallPath", error.Message);
	}

	private string WriteMetadataPackage(string format, bool documentFirst, Dictionary<string, byte[]> payload)
	{
		var files = new Dictionary<string, byte[]>();
		if(documentFirst)
			files.Add(".application", Encoding.UTF8.GetBytes(DescribeApplication("java")));

		files.Add(".bindings", """{"version":1,"bindings":[],"sites":[]}"""u8.ToArray());
		files.Add("bin/app.jar", "archive"u8.ToArray());
		files.Add(MAIN_UNIT, Encoding.UTF8.GetBytes(MAIN_SERVICE));

		foreach(var pair in payload)
			files[pair.Key] = pair.Value;

		if(!documentFirst)
			files.TryAdd(".application", Encoding.UTF8.GetBytes(DescribeApplication("java")));

		return PackageFixtures.Write(Path.Combine(_root, "sample." + format), "sample", new(), binaries: files, installPath: "/opt/company/server");
	}
}
