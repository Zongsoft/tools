using System;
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
	[InlineData("api.tar.gz", "/opt/zongsoft/server", "*")]
	[InlineData("api.deb", "/opt/acme/server/api", "config;cache")]
	[InlineData("api.rpm", "/opt/contoso/server/hosting", "config;cache")]
	public void PackageFileTargetsUseInstallPathAndSourcesUseFinalSource(string package, string root, string writable)
	{
		var source = Directory.CreateDirectory(Path.Combine(_root, "project")).FullName;
		var outside = this.Write("shared.crt", "certificate");
		var local = this.Write(Path.Combine("project", "site.json"), "literal ${unknown}");
		this.Write("project/.env", "config_file=./site.json");
		PackageFixtures.Write(Path.Combine(source, package), "api", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["api.service"] = $"[Service]\nWorkingDirectory={root}/bin\nExecStart={root}/bin/server\n",
			["bin/server"] = "#!/bin/sh\nexit 0\n",
			["config/site.json"] = "original",
		}, installPath: root);

		var input = this.Write("input.container", $$"""
			name=demo
			version=1.0
			output=plans
			[gateway]
			package={{package}}
			writable={{writable}}
			file!config/site.json=${config_file}
			file!./config/Site.json=./site.json
			file!bin/logs/level=site.json
			file!/etc/demo/ca.crt=../shared.crt
			file!other.crt={{outside.Replace('\\', '/')}}
			""");
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		var draft = builder.Plan(ManifestFactory.Create(CreateContext(input, "--source:" + source), planning: true));
		var manifest = ManifestFactory.Create(CreateContext(draft), make: true);
		var app = Assert.Single(ServicePlanner.Prepare(manifest));

		Assert.Equal(root + "/bin", app.Plan.WorkingDirectory);
		Assert.Equal("./site.json", app.Component["file!config/site.json"]);
		Assert.Equal(5, app.Configuration.Count);
		Assert.Equal(local, app.Configuration[root + "/config/site.json"].Source);
		Assert.Equal(local, app.Configuration[root + "/config/Site.json"].Source);
		Assert.Equal(local, app.Configuration[root + "/bin/logs/level"].Source);
		Assert.Equal(outside, app.Configuration["/etc/demo/ca.crt"].Source);
		Assert.Equal(outside, app.Configuration[root + "/other.crt"].Source);
	}

	[Theory]
	[InlineData("file!=local.txt")]
	[InlineData("file!./=local.txt")]
	[InlineData("file!/=local.txt")]
	[InlineData("file!..=local.txt")]
	[InlineData("file!../other=local.txt")]
	[InlineData("file!./../other=local.txt")]
	[InlineData("file!config/../other=local.txt")]
	[InlineData("file!config/./other=local.txt")]
	[InlineData("file!config//x=local.txt")]
	[InlineData("file!.//etc/hosts=local.txt")]
	[InlineData("file!config/=local.txt")]
	[InlineData("file!config\\x=local.txt")]
	[InlineData("file!C:/file=local.txt")]
	[InlineData("file!config/*=local.txt")]
	[InlineData("file!config/x=")]
	[InlineData("file!config/x=.")]
	[InlineData("file!config/x=missing")]
	[InlineData("file!config/x=local.txt\nfile!./config/x=local.txt")]
	[InlineData("file!config/x=local.txt\nfile!/opt/api/config/x=local.txt")]
	[InlineData("file!/opt/api/config=local.txt\nfile!config/x=local.txt")]
	[InlineData("file!config/x=local.txt\nfile!config=local.txt")]
	[InlineData("file!/opt/api=local.txt")]
	[InlineData("file!/opt=local.txt")]
	[InlineData("file!bin=local.txt")]
	[InlineData("file!bin/logs=local.txt")]
	[InlineData("writable=cache\nfile!cache=local.txt")]
	[InlineData("writable=cache/sub\nfile!cache=local.txt")]
	[InlineData("file!program/nested.json=local.txt")]
	[InlineData("file!.bindings=local.txt")]
	[InlineData("file!api.service=local.txt")]
	[InlineData("file!.application=local.txt")]
	[InlineData("data!/opt/api/data=shared")]
	public void InvalidPackageFilesFailBeforeWritingTheDraft(string declaration)
	{
		this.Write("local.txt", "external");
		var input = this.WriteUserPackage("api.tar.gz", "", declaration);
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		var error = Assert.Throws<ContainerizationException>(() => builder.Plan(ManifestFactory.Create(CreateContext(input), planning: true)));

		Assert.Equal(2, error.Code);
		Assert.False(File.Exists(Path.Combine(_root, "demo@1.0-x64.container")));
	}

	[Theory]
	[InlineData("config")]
	[InlineData(".version")]
	[InlineData("current")]
	[InlineData("current/settings.json")]
	[InlineData("hardlink")]
	[InlineData("empty")]
	[InlineData("pipe")]
	[InlineData("pipe/site.json")]
	public void PackageFileMountsRespectMetadataLinksAndImplicitDirectories(string target)
	{
		this.Write("site.json", "external");

		using(var file = File.Create(Path.Combine(_root, "api.tar.gz")))
		using(var gzip = new GZipStream(file, CompressionLevel.Fastest))
		using(var writer = new TarWriter(gzip))
		{
			writer.WriteEntry(new PaxGlobalExtendedAttributesTarEntry(new Dictionary<string, string>
			{
				["PackageName"] = "api",
				["Version"] = "1.0",
				["Architecture"] = "x64",
				["InstallPath"] = "/opt/api/",
			}));
			WriteFile(".bindings", """{"version":1,"bindings":[],"sites":[]}""");
			WriteFile(".application", """{"version":1,"service":"api.service","directory":".","command":["/opt/api/program"]}""");
			WriteFile("api.service", "[Service]\nWorkingDirectory=/opt/api\nExecStart=/opt/api/program\n");
			WriteFile("program", "#!/bin/sh\nexit 0\n");
			WriteFile(".version", "1.0");
			WriteFile("config/site.json", "packaged");
			writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "empty/"));
			writer.WriteEntry(new PaxTarEntry(TarEntryType.Fifo, "pipe"));
			writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "current") { LinkName = "config" });
			writer.WriteEntry(new PaxTarEntry(TarEntryType.HardLink, "hardlink") { LinkName = "config/site.json" });

			void WriteFile(string name, string text)
			{
				using var content = new MemoryStream(Encoding.UTF8.GetBytes(text));
				writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = content });
			}
		}

		this.Write("api.sh", "#!/bin/sh\nexit 0\n");
		var input = this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\n[api]\npackage=api.tar.gz\nfile!{target}=site.json\n");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);

		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));
		Assert.Equal(2, error.Code);
		Assert.Equal(string.Format(Properties.Resources.ServiceSource_FileConflict, "api", "/opt/api/" + target), error.Message);
	}

	[Fact]
	public void PackageFileSourcesMustBeReadableDuringPlanning()
	{
		var path = this.Write("locked", "external");
		using var locked = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
		var input = this.WriteUserPackage("api.tar.gz", "", "file!config/x=locked");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));

		Assert.Equal(2, error.Code);
		Assert.Contains(path, error.Message);
	}
}
