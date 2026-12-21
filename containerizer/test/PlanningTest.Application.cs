using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Formats.Tar;
using System.IO.Compression;
using System.Collections.Generic;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class PlanningTest
{
	private const string MAIN_UNIT = "units/worker@east.service";
	private const string MAIN_COMMAND = "java -jar ./app.jar --mode prod";
	private const string MAIN_SERVICE = "[Service]\nWorkingDirectory=/opt/company/server/bin\nExecStart=" + MAIN_COMMAND +
		"\nUser=2310\nGroup=2410\nEnvironment=SOURCE=unit\nEnvironment=KEY=value\nKillSignal=SIGINT\n";

	[Theory]
	[InlineData("tar.gz")]
	[InlineData("deb")]
	[InlineData("rpm")]
	public void ApplicationServiceUsesOneSetOfSettingsAcrossServiceSectionsAndReplay(string format)
	{
		const string SERVICE = "\uFEFF[Service]\r\nWorkingDirectory=/opt/company/server/./bin\r\nGroup=staff\r\nEnvironment=OLD=1\r\n" +
			"[Unit]\r\nUser=root\r\nEnvironmentFile=/etc/ignored\r\nKillSignal=SIGUSR1\r\n" +
			"[Service]\r\nExecStart=" + MAIN_COMMAND + "\r\nUser=worker\r\nDynamicUser=OFF\r\nKillSignal=SIGINT\r\n" +
			"Environment=\r\nEnvironment=\"LABEL=two words\" PERCENT=100%% KEY=first\r\nEnvironment=KEY=last EXTRA=yes\r\n" +
			"[Install]\r\nWorkingDirectory=/outside\r\nExecStart=ignored\r\nEnvironment=KEY=ignored\r\n";
		PackageFixtures.Write(Path.Combine(_root, "app." + format), "app", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			[".application"] = DescribeApplication("java"),
			[MAIN_UNIT] = SERVICE,
			["bin/app.jar"] = "archive",
		}, installPath: "/opt/company/server");

		var input = this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\n[api]\npackage=app.{format}\nruntime=java\nenvironment!EXTRA=manifest\n");
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		var draft = builder.Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		var source = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(draft), make: true)));

		Assert.Equal("/opt/company/server/bin", source.Plan.WorkingDirectory);
		Assert.Equal(MAIN_COMMAND.Split(' '), source.Plan.Entrypoint);
		Assert.Equal("worker:staff", source.Plan.User);
		Assert.Equal("SIGINT", source.Plan.StopSignal);
		Assert.Equal(4, source.Environment.Count);
		Assert.Equal("two words", source.Environment["LABEL"]);
		Assert.Equal("100%", source.Environment["PERCENT"]);
		Assert.Equal("last", source.Environment["KEY"]);
		Assert.Equal("manifest", source.Environment["EXTRA"]);
	}

	[Theory]
	[InlineData("tar.gz")]
	[InlineData("deb")]
	[InlineData("rpm")]
	public void ApplicationContractSelectsMainServiceAndCombinesRequirements(string format)
	{
		var input = this.WriteContract(format, DescribeApplication("jre@17", ["cpp", "openssl@3"]), "runtime=java\nlibraries=openssl;libgcc;stdc++\nenvironment!SOURCE=manifest");
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		var draft = builder.Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		var source = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(draft), make: true)));
		Assert.Equal("backend", source.Plan.Id);
		Assert.Equal("example", source.Package.Name);
		Assert.Equal(MAIN_UNIT, source.Package.Application.Service);
		Assert.Equal("/opt/company/server/bin", source.Plan.WorkingDirectory);
		Assert.Equal(MAIN_COMMAND.Split(' '), source.Plan.Entrypoint);
		Assert.Equal("2310:2410", source.Plan.User);
		Assert.Equal("manifest", source.Environment["SOURCE"]);
		Assert.Equal("value", source.Environment["KEY"]);
		Assert.Equal("SIGINT", source.Plan.StopSignal);
		Assert.Equal("java", source.Component["runtime"]);
		Assert.StartsWith("17.", source.Runtime.Release.Version, StringComparison.Ordinal);
		Assert.Equal("libgcc;libstdc++;openssl@3", source.Component["libraries"]);
		Assert.Contains("zlib", source.Libraries.Identity);
		Assert.Contains("openssl@3", source.Libraries.Identity);
	}

	[Theory]
	[InlineData("tar.gz")]
	[InlineData("deb")]
	[InlineData("rpm")]
	public void PackageSnapshotRejectsReplacedApplicationContractDuringPlanning(string format)
	{
		var input = this.WriteContract(format, DescribeApplication("java@17"), "runtime=java@17");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		this.WriteContract(format, DescribeApplication("java@21"), "runtime=java@17");

		var error = Assert.Throws<ContainerizationException>(() => builder.Plan(manifest));
		Assert.Equal(2, error.Code);
		Assert.Contains("example." + format, error.Message);
		Assert.False(File.Exists(manifest.ManifestPath));

		var fresh = ManifestFactory.Create(CreateContext(input), planning: true);
		Assert.Equal("java@21", Assert.Single(fresh.Components).Package.Application.Runtime);
		Assert.Equal(2, Assert.Throws<ContainerizationException>(() => builder.Plan(fresh)).Code);
	}

	[Theory]
	[InlineData("tar.gz")]
	[InlineData("deb")]
	[InlineData("rpm")]
	public void ApplicationContractNormalizesNamesBeforeMergingAndReplaying(string format)
	{
		var document = DescribeApplication("JrE@17", ["StDc++", "CPP", "OpenSSL@3", "libgcc"]);
		var input = this.WriteContract(format, document, "runtime=JRE\nlibraries=Cpp;LIBSTDC++;OPENSSL;zstd;ICU;glibc;LibAtomic;libunwind;ZLIB");
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var package = Assert.Single(manifest.Components).Package.Application;
		Assert.Equal("java@17", package.Runtime);
		Assert.Equal(["libgcc", "libstdc++", "openssl@3"], package.Libraries);

		var draft = builder.Plan(manifest);
		var source = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(draft), make: true)));
		Assert.Equal("java", source.Component["runtime"]);
		Assert.StartsWith("17.", source.Runtime.Release.Version, StringComparison.Ordinal);
		Assert.Equal("glibc;icu;libatomic;libgcc;libstdc++;libunwind;openssl@3;zlib;zstd", source.Component["libraries"]);
	}

	[Theory]
	[InlineData("openssl", "OPENSSL@3;openssl")]
	[InlineData("OPENSSL@3", "OpEnSsL;openssl@3")]
	public void ApplicationContractMaintainsTheExplicitAbiFromEitherSource(string required, string declared)
	{
		var input = this.WriteContract("deb", DescribeApplication("provided", [required]), $"runtime=provided\nlibraries={declared}\nupstream=debian@13");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var source = Assert.Single(ServicePlanner.Prepare(manifest));
		Assert.Equal("openssl@3", source.Component["libraries"]);
	}

	[Theory]
	[InlineData("java", null, null)]
	[InlineData("java", "jre", "provider=temurin")]
	[InlineData("java", "java", "aliases=custom")]
	[InlineData("libstdc++", null, null)]
	[InlineData("libstdc++", "cpp", "provides=libstdc++.so.6")]
	[InlineData("libstdc++", "libstdc++", "aliases=custom")]
	public void ApplicationContractRejectsMissingOrRenamedProfilesAndLocalAliases(string name, string replacement, string content)
	{
		var names = ApplicationDocument.RuntimeNames.ContainsKey(name) ? ApplicationDocument.RuntimeNames : ApplicationDocument.LibraryNames;
		foreach(var pair in names)
		{
			if(pair.Key == pair.Value && pair.Key != name)
				this.Write(pair.Key + ".profile", "key=value");
		}

		if(replacement != null)
			this.Write(replacement + ".profile", content);

		var error = Assert.Throws<ContainerizationException>(() => TemplateCatalog.LoadProfiles(_root, names, static key => new(3, key)));
		Assert.Equal(replacement ?? name, error.Message);
	}

	[Theory]
	[InlineData("java@21", "runtime=jre@21.0.8")]
	[InlineData("java@21.0.8", "runtime=java@21")]
	[InlineData("java@21.0.8", "runtime=java")]
	public void ApplicationContractSelectsTheNarrowerVersion(string requirement, string selection)
	{
		var input = this.WriteContract("deb", DescribeApplication(requirement), selection);
		var source = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input))));
		Assert.StartsWith("21.0.8", source.Runtime.Release.Version, StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("java@17", "")]
	[InlineData("java@17", "runtime=java@21")]
	[InlineData("java@21.0.8", "runtime=java@21.0.9")]
	[InlineData("node", "runtime=java")]
	[InlineData("provided", "runtime=java")]
	[InlineData("java", "runtime=provided")]
	[InlineData("provided", "")]
	[InlineData("java", "runtime=java\nlibraries=openssl@1.1")]
	[InlineData("java", "runtime=java\nfile!.application=other")]
	[InlineData("java", "runtime=java\nfile!units/worker@east.service=other")]
	public void ApplicationContractCannotBeBypassedByManifestSettings(string requirement, string settings)
	{
		var input = this.WriteContract("tar.gz", DescribeApplication(requirement, ["openssl@3"]), settings);
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		Assert.Equal(2, Assert.Throws<ContainerizationException>(() => builder.Plan(manifest)).Code);
		Assert.False(File.Exists(manifest.ManifestPath));
	}

	[Fact]
	public void ApplicationContractRejectsAnUnavailablePackageAbiWithoutManifestLibraries()
	{
		var input = this.WriteContract("deb", DescribeApplication("provided", ["openssl@1.1"]), "runtime=provided\nupstream=debian@13");
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input))));
		Assert.Contains("openssl@1.1", error.Message);
	}

	[Theory]
	[InlineData("tar.gz")]
	[InlineData("deb")]
	[InlineData("rpm")]
	public void ApplicationContractRejectsRelativeProgramsInBothTheUnitAndMetadata(string format)
	{
		var input = this.WriteRuntimePackage("api." + format, "./api --start", "runtime=provided");
		var error = Assert.Throws<ContainerizationException>(() => ManifestFactory.Create(CreateContext(input), planning: true));
		Assert.Equal(2, error.Code);
		Assert.Contains(".application", error.Message);
		Assert.Contains("./api", error.Message);
	}

	[Theory]
	[InlineData(null)]
	[InlineData("{}")]
	[InlineData("[]")]
	[InlineData("not-json")]
	[InlineData("""{"version":1,"service":"worker.service","directory":".","command":"java"}""")]
	[InlineData("""{"version":1,"service":"worker.service","directory":".","command":["java -jar","a.jar"]}""")]
	[InlineData("""{"version":1,"service":"worker.service","directory":".","command":["/bin/sh","-c","echo"]}""")]
	public void ApplicationContractIsMandatoryAndStrict(string document)
	{
		var input = this.WriteContract("rpm", document, "runtime=java");
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input))));
		Assert.Equal(2, error.Code);
		Assert.Contains(".application", error.Message);
	}

	[Theory]
	[InlineData("\"version\":1", "\"version\":2")]
	[InlineData("\"version\":1", "\"version\":1,\"version\":1")]
	[InlineData("\"version\":1", "\"version\":1,\"unknown\":true")]
	[InlineData("\"version\":1", "\"version\":1,\"requiredRuntime\":{\"name\":\"provided\"}")]
	[InlineData("\"version\":1", "\"version\":1,\"libraries\":null")]
	[InlineData("\"version\":1", "\"version\":1,\"libraries\":[\"cpp\",\"missing\"]")]
	[InlineData("\"version\":1", "\"version\":1,\"libraries\":[\"openssl@1.1\",\"openssl@3\"]")]
	[InlineData("\"java@17\"", "null")]
	[InlineData("\"java@17\"", "\"jre@\"")]
	[InlineData("units/worker@east.service", "/etc/worker.service")]
	[InlineData("units/worker@east.service", "../worker.service")]
	[InlineData("units/worker@east.service", "units//worker@east.service")]
	[InlineData("units/worker@east.service", "unknown.service")]
	[InlineData("\"bin\"", "\"../bin\"")]
	[InlineData("\"bin\"", "\"./bin\"")]
	[InlineData("\"bin\"", "\".\"")]
	[InlineData("\"prod\"", "\"test\"")]
	[InlineData("\"--mode\",\"prod\"", "\"prod\",\"--mode\"")]
	public void ApplicationContractRejectsTamperingAndUnknownFields(string original, string change)
	{
		var document = DescribeApplication("java@17");
		Assert.Contains(original, document);
		var input = this.WriteContract("tar.gz", document.Replace(original, change), "runtime=java");
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input))));
		Assert.Equal(2, error.Code);
		Assert.Contains(".application", error.Message);
	}

	[Theory]
	[InlineData("tar.gz")]
	[InlineData("deb")]
	[InlineData("rpm")]
	public void ApplicationContractRejectsOversizeAndInvalidUtf8(string format)
	{
		var path = Path.Combine(_root, "invalid." + format);
		foreach(var bytes in new[] { new byte[BindingDocument.MaximumLength + 1], new byte[] { 0xff, 0xfe } })
		{
			PackageFixtures.Write(path, "example", new() { [".bindings"] = """{"version":1,"bindings":[],"sites":[]}""" },
				binaries: new() { [".application"] = bytes });
			Assert.Equal(2, Assert.Throws<ContainerizationException>(() => PackageReader.Read(path)).Code);
		}
	}

	[Theory]
	[InlineData(".application", TarEntryType.SymbolicLink)]
	[InlineData(".application", TarEntryType.HardLink)]
	[InlineData("units/worker@east.service", TarEntryType.SymbolicLink)]
	[InlineData("bin", TarEntryType.SymbolicLink)]
	[InlineData("bin/app.jar", TarEntryType.SymbolicLink)]
	public void ApplicationContractRejectsLinks(string link, TarEntryType type)
	{
		var path = Path.Combine(_root, "example.tar.gz");

		using(var output = File.Create(path))
		using(var gzip = new GZipStream(output, CompressionLevel.Fastest))
		using(var writer = new TarWriter(gzip))
		{
			writer.WriteEntry(new PaxGlobalExtendedAttributesTarEntry(new Dictionary<string, string>
			{
				["PackageName"] = "example",
				["Version"] = "1.0",
				["Architecture"] = "x64",
				["InstallPath"] = "/opt/company/server",
			}));
			WriteFile(".bindings", """{"version":1,"bindings":[],"sites":[]}""");
			WriteFile(".application", DescribeApplication("java"));
			WriteFile(MAIN_UNIT, MAIN_SERVICE);
			WriteFile(".root/outside", "archive");
			writer.WriteEntry(new PaxTarEntry(type, link) { LinkName = "/outside" });

			void WriteFile(string name, string value)
			{
				if(link == name)
					return;

				using var data = new MemoryStream(Encoding.UTF8.GetBytes(value));
				writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = data });
			}
		}

		this.Write("example.sh", "fixture");
		var input = this.Write("input.container", "name=demo\nversion=1.0\nsource=.\n[backend]\npackage=example.tar.gz\nruntime=java\n");
		Assert.Equal(2, Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input)))).Code);
	}

	[Fact]
	public void ApplicationContractCannotBeSuppliedByTheDebianControlArchive()
	{
		var path = Path.Combine(_root, "example.deb");
		PackageFixtures.Write(path, "example", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			[MAIN_UNIT] = MAIN_SERVICE,
		}, installPath: "/opt/company/server", controls: new()
		{
			["opt/company/server/.application"] = Encoding.UTF8.GetBytes(DescribeApplication("java")),
		});

		var package = PackageReader.Read(path);
		Assert.Null(package.Application);
		Assert.DoesNotContain("/opt/company/server/.application", package.Entries.Keys);
	}

	private static string DescribeApplication(string runtime, string[] libraries = null)
	{
		var fields = new Dictionary<string, object>
		{
			["version"] = 1,
			["service"] = MAIN_UNIT,
			["directory"] = "bin",
			["command"] = MAIN_COMMAND.Split(' '),
			["runtime"] = runtime,
		};

		if(libraries != null)
			fields.Add("libraries", libraries);

		return JsonSerializer.Serialize(fields);
	}

	private string WriteContract(string format, string document, string settings)
	{
		var package = "example." + format;
		var entries = new Dictionary<string, string>
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["other.service"] = "[Service]\nUser=root\nExecStart=/bin/false\n",
			[MAIN_UNIT] = MAIN_SERVICE,
			["bin/app.jar"] = "application",
		};

		if(document != null)
			entries.Add(".application", document);

		PackageFixtures.Write(Path.Combine(_root, package), "example", entries, installPath: "/opt/company/server");
		this.Write("other", "external");
		return this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\n[backend]\npackage={package}\n{settings}\n");
	}
}
