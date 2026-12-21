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
	[InlineData("tar.gz")]
	[InlineData("deb")]
	[InlineData("rpm")]
	public void MetadataScopeKeepsAuxiliaryFilesAsOrdinaryPayload(string format)
	{
		var path = this.WriteMetadataPackage(format, false, new()
		{
			[".version"] = "1.0"u8.ToArray(),
			["docs/.version"] = [0xff],
			["docs/.web/nginx/sample.conf"] = [0xff],
			["docs/.web/nginx/sample.conf.template"] = [],
			["docs/.web/images/logo.png"] = [0xff],
			[".root/opt/other/.web/nginx/sample.conf"] = [0xff],
			[".root/opt/other/.version"] = [0xff],
			["app.runtimeconfig.json"] = [0xff],
			["bin//server.runtimeconfig.json"] = new byte[BindingDocument.MaximumLength + 1],
		});

		this.Write("local.txt", "external");
		var input = this.Write("input.container", $$"""
			name=demo
			version=1.0
			source=.
			[api]
			package={{Path.GetFileName(path)}}
			runtime=java
			file!docs/.version=local.txt
			file!docs/.web/nginx/sample.conf=local.txt
			file!app.runtimeconfig.json=local.txt
			file!bin/server.runtimeconfig.json=local.txt
			""");
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		var draft = builder.Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		var app = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(draft), make: true)));

		Assert.Null(app.Package.Web);
		Assert.Equal(4, app.Package.Metadata.Count);
		Assert.Equal("1.0", app.Package.Metadata["/opt/company/server/.version"]);
		Assert.Equal(4, app.Configuration.Count);
		var destination = Path.Combine(_root, "extracted");
		PackageReader.Extract(app.Package, new Dictionary<string, string> { ["/opt/company/server/docs/.version"] = destination });
		Assert.Equal(new byte[] { 0xff }, File.ReadAllBytes(destination));
	}

	[Theory]
	[InlineData("tar.gz")]
	[InlineData("deb")]
	[InlineData("rpm")]
	public void MetadataScopeUsesOnlyTheDeclaredWebConfigurationPair(string format)
	{
		var document = WebFixtures.CreateDocument(new WebFixtures.Site("web", ["http://0.0.0.0:80"]));
		var template = WebFixtures.Template(document);
		var path = WebFixtures.WritePackage(Path.Combine(_root, "web." + format), "web", document, template, new()
		{
			["docs/.web/nginx/web.conf"] = "example",
			["docs/.web/nginx/web.conf.template"] = "example",
			[".web/nginx/example.conf.template"] = "example",
		});

		var package = PackageReader.Read(path);
		Assert.Equal(template, package.Web.Template);
		Assert.Contains("/opt/web/.web/nginx/web.conf", package.Metadata.Keys);
		Assert.Contains("/opt/web/.web/nginx/web.conf.template", package.Metadata.Keys);
		Assert.DoesNotContain("/opt/web/.web/nginx/example.conf.template", package.Metadata.Keys);
		Assert.DoesNotContain("/opt/web/docs/.web/nginx/web.conf", package.Metadata.Keys);
		Assert.DoesNotContain("/opt/web/docs/.web/nginx/web.conf.template", package.Metadata.Keys);
	}

	[Theory]
	[InlineData("tar.gz")]
	[InlineData("deb")]
	[InlineData("rpm")]
	public void MetadataScopeReadsOnlyTheSelectedFrameworkConfiguration(string format)
	{
		var configuration = """{"runtimeOptions":{"framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}""";
		var path = WritePackage(Encoding.UTF8.GetBytes(configuration));
		var input = this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\n[api]\npackage={Path.GetFileName(path)}\nruntime=dotnet\nfile!docs/api.runtimeconfig.json=local.txt\n");
		this.Write("local.txt", "external");
		var app = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input), planning: true)));

		Assert.NotNull(app.Runtime);
		Assert.Equal("/opt/api/docs/api.runtimeconfig.json", Assert.Single(app.Configuration).Key);
		Assert.Equal(3, app.Package.Metadata.Count);
		Assert.Equal(configuration, app.Package.ReadFrameworkConfiguration("/opt/api/bin/api.runtimeconfig.json"));
		Assert.Null(app.Package.ReadFrameworkConfiguration("/opt/api/missing.runtimeconfig.json"));

		foreach(var invalid in new[] { new byte[] { 0xff }, new byte[BindingDocument.MaximumLength + 1], System.Array.Empty<byte>() })
		{
			WritePackage(invalid);
			var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input), planning: true)));
			Assert.Equal(2, error.Code);
			Assert.Contains("/opt/api/bin/api.runtimeconfig.json", error.Message);
		}

		string WritePackage(byte[] content) => PackageFixtures.Write(Path.Combine(_root, "api." + format), "api", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["api.service"] = "[Service]\nWorkingDirectory=/opt/api/bin\nExecStart=dotnet api.dll\n",
			["bin/api.dll"] = "assembly",
		}, binaries: new()
		{
			["docs/api.runtimeconfig.json"] = [0xff],
			["bin//api.runtimeconfig.json"] = content,
		});
	}

	[Theory]
	[InlineData("dotnet")]
	[InlineData("provided")]
	public void MetadataScopeProtectsTheSelectedFrameworkConfigurationFromMounts(string runtime)
	{
		var input = this.WriteEntrypointPackage("api.deb", "dotnet api.dll", $"runtime={runtime}\nfile!bin/api.runtimeconfig.json=local.txt");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));

		Assert.Equal(2, error.Code);
		Assert.Contains("/opt/zongsoft/api/bin/api.runtimeconfig.json", error.Message);
	}

	[Theory]
	[InlineData("tar.gz")]
	[InlineData("deb")]
	[InlineData("rpm")]
	public void MetadataScopeValidatesTheRootVersionFile(string format)
	{
		foreach(var content in new[] { new byte[] { 0xff }, new byte[BindingDocument.MaximumLength + 1] })
		{
			var path = this.WriteMetadataPackage(format, true, new() { [".version"] = content });
			var error = Assert.Throws<ContainerizationException>(() => PackageReader.Read(path));
			Assert.Equal(2, error.Code);
			Assert.Contains("/opt/company/server/.version", error.Message);
		}
	}

	[Fact]
	public void MetadataScopeRejectsChangingThePackageNameAfterReadingTarEntries()
	{
		var path = Path.Combine(_root, "sample.tar.gz");
		this.Write("sample.sh", "fixture");

		using(var output = File.Create(path))
		using(var gzip = new GZipStream(output, CompressionLevel.Fastest))
		using(var writer = new TarWriter(gzip))
		{
			WriteHeader("sample");
			using var data = new MemoryStream("""{"version":1,"bindings":[],"sites":[]}"""u8.ToArray());
			writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, ".bindings") { DataStream = data });
			WriteHeader("other");

			void WriteHeader(string name) => writer.WriteEntry(new PaxGlobalExtendedAttributesTarEntry(new Dictionary<string, string>
			{
				["PackageName"] = name,
				["Version"] = "1.0",
				["Architecture"] = "x64",
				["InstallPath"] = "/opt/company/server",
			}));
		}

		var error = Assert.Throws<ContainerizationException>(() => PackageReader.Read(path));
		Assert.Equal(2, error.Code);
		Assert.Contains("PackageName", error.Message);
	}

	[Fact]
	public void MetadataScopeRejectsPackageReplacementBeforeReadingFrameworkConfiguration()
	{
		var path = this.WriteMetadataPackage("rpm", true, new() { ["app.runtimeconfig.json"] = "{}"u8.ToArray() });
		var package = PackageReader.Read(path);
		this.WriteMetadataPackage("rpm", true, new() { ["app.runtimeconfig.json"] = "replacement"u8.ToArray() });
		var error = Assert.Throws<ContainerizationException>(() => package.ReadFrameworkConfiguration("/opt/company/server/app.runtimeconfig.json"));

		Assert.Equal(2, error.Code);
		Assert.Contains(path, error.Message);
	}
}
