using System;
using System.IO;
using System.Collections.Generic;

using Zongsoft.Components;
using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class PlanningTest
{
	private const string LOADER = "/lib64/ld-linux-x86-64.so.2";

	[Theory]
	[InlineData("tar.gz", false)]
	[InlineData("deb", true)]
	[InlineData("rpm", false)]
	[InlineData("tar.gz", true)]
	public void StaticEntriesNeedNeitherRuntimeNorSharedLibraries(string format, bool pie)
	{
		var messages = new List<string>();
		var manifest = this.NativeApplication(format, ElfFixtures.Create(pie: pie));
		var app = Assert.Single(ServicePlanner.Prepare(manifest, value => messages.Add(CommandOutletContent.GetFullText(value))));
		var recipe = RuntimePlan.GetRecipe(app.Component.ResolveUpstream(manifest), app.Runtime, app.Libraries);

		Assert.Null(app.Runtime);
		Assert.Null(app.Component["libraries"]);
		Assert.Empty(app.Libraries.Identity);
		Assert.False(app.Libraries.RequiresVerification);
		Assert.Contains(messages, message => message.Contains("/opt/demo/entry", StringComparison.Ordinal));
		Assert.DoesNotContain("libgcc", recipe);
		Assert.DoesNotContain("libstdc++", recipe);
	}

	[Theory]
	[InlineData("deb", "debian@13", "libicu76", "libssl3t64", "libstdc++6")]
	[InlineData("tar.gz", "debian@12", "libicu72", "libssl3", "libstdc++6")]
	[InlineData("deb", "ubuntu@22.04", "libicu70", "libssl3", "libstdc++6")]
	[InlineData("deb", "ubuntu@24.04", "libicu74", "libssl3t64", "libstdc++6")]
	[InlineData("deb", "ubuntu@26.04", "libicu78", "libssl3t64", "libstdc++6")]
	[InlineData("rpm", "rocky@9", "libicu", "openssl-libs", "libstdc++")]
	[InlineData("rpm", "rocky@10", "libicu", "openssl-libs", "libstdc++")]
	public void AutomaticAndExplicitLibrariesUseTheUpstreamPackageNames(string format, string upstream, string icu, string ssl, string cpp)
	{
		var manifest = this.NativeApplication(format, ElfFixtures.Create("libstdc++.so.6", loader: LOADER),
			$"upstream={upstream}\nlibraries=ICU;cpp;openssl;openssl@3;libstdc++;icu;OpenSSL");
		var app = Assert.Single(ServicePlanner.Prepare(manifest));

		Assert.Equal("icu;libstdc++;openssl@3", app.Component["libraries"]);
		Assert.Equal(3, app.Libraries.Packages.Split(' ').Length);
		Assert.Contains(cpp, app.Libraries.Packages.Split(' '));
		Assert.Contains(ssl, app.Libraries.Packages.Split(' '));
		Assert.Contains(icu, app.Libraries.Packages.Split(' '));
	}

	[Theory]
	[InlineData("tar.gz", "x64", "libgcc_s.so.1", "libgcc-s1")]
	[InlineData("deb", "arm64", "libatomic.so.1", "libatomic1")]
	[InlineData("rpm", "arm64", "libstdc++.so.6", "libstdc++")]
	[InlineData("rpm", "x64", "libc.so.6", "")]
	[InlineData("deb", "x64", "libzstd.so.1", "libzstd1")]
	[InlineData("tar.gz", "x64", "libcrypto.so.3", "libssl3t64")]
	[InlineData("tar.gz", "x64", "libunknown.so.1", "")]
	public void ElfArchitectureAndDirectDependenciesSurvivePlanReplay(string format, string architecture, string soname, string packages)
	{
		bool arm = architecture == "arm64";
		var file = ElfFixtures.Create(soname, loader: arm ? "/lib/ld-linux-aarch64.so.1" : LOADER, arm: arm);
		var manifest = this.NativeApplication(format, file, architecture: architecture);
		var draft = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache")).Plan(manifest);
		var app = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(draft), make: true)));

		Assert.Equal(packages, app.Libraries.Packages);
		Assert.Null(app.Component["runtime"]);
		Assert.Null(app.Component["libraries"]);
	}

	[Theory]
	[InlineData("java", "java -jar app.jar", "libstdc++6 libunwind8 zlib1g")]
	[InlineData("node", "node app.js", "libatomic1 libstdc++6 libunwind8")]
	[InlineData("provided", "java -jar app.jar", "libstdc++6 libunwind8")]
	[InlineData("dotnet", "dotnet api.dll", "libstdc++6 libunwind8")]
	public void ManagedRuntimesShareLibraryMapping(string runtime, string entry, string expected)
	{
		var input = this.WriteRuntimePackage("api.tar.gz", entry, $"runtime={runtime}\nlibraries=libunwind;stdc++");
		var manifest = ManifestFactory.Create(CreateContext(input));
		var app = Assert.Single(ServicePlanner.Prepare(manifest));

		Assert.Equal(expected, app.Libraries.Packages);
	}

	[Theory]
	[InlineData("")]
	[InlineData("openssl@1.1")]
	[InlineData("openssl@3;openssl@1.1")]
	[InlineData("libgcc@1")]
	[InlineData("libgcc;;zlib")]
	[InlineData("libgcc;")]
	[InlineData("node")]
	[InlineData("cpp@1;stdc++@2")]
	[InlineData("nonsense")]
	[InlineData("libgcc $(id)")]
	[InlineData("libstdc++6")]
	[InlineData("icu@*")]
	public void RejectsUnknownLibrariesOrIncompatibleVersions(string value)
	{
		var manifest = this.NativeApplication("deb", ElfFixtures.Create(), $"libraries={value}");
		Assert.Equal(2, Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest)).Code);
	}

	[Fact]
	public void OnlyPackageApplicationsCanDeclareLibraries()
	{
		var input = this.Write("image.container", "name=demo\nversion=1.0\nsource=.\n[api]\nimage=example/app:1\nhealth=none\nlibraries=libgcc\n");
		Assert.Equal(2, Assert.Throws<ContainerizationException>(() => ManifestFactory.Create(CreateContext(input))).Code);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void RejectsWrongArchitectureAndTruncatedElf(bool truncated)
	{
		var bytes = ElfFixtures.Create(arm: true);
		var manifest = this.NativeApplication("rpm", truncated ? bytes[..88] : bytes);
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));

		Assert.Equal(2, error.Code);
		Assert.Contains("ELF", error.Message);
	}

	[Theory]
	[InlineData("$ORIGIN/lib", false)]
	[InlineData("${ORIGIN}/lib", true)]
	[InlineData("/opt/demo/lib", false)]
	public void PrivateLibrariesAreResolvedBeforeSystemPackages(string path, bool rpath)
	{
		var file = ElfFixtures.Create("libstdc++.so.6", path, "CXXABI_1.3", loader: LOADER, rpath: rpath);
		var lib = ElfFixtures.Create("libgcc_s.so.1", provides: "CXXABI_1.3");
		var manifest = this.NativeApplication("tar.gz", file, other: new() { ["lib/libstdc++.so.6"] = lib });

		Assert.Equal("libgcc-s1", Assert.Single(ServicePlanner.Prepare(manifest)).Libraries.Packages);
	}

	[Theory]
	[InlineData("/other:/opt/demo/lib", "lib/")]
	[InlineData("/other;/opt/demo/lib", "lib/")]
	[InlineData("/other:lib;/elsewhere", "lib/")]
	[InlineData("/other;;/elsewhere", "")]
	[InlineData("/other:;/elsewhere", "")]
	[InlineData(";/other", "")]
	[InlineData("/other;", "")]
	public void LibraryPathSeparatorsAndEmptyDirectoriesApplyToPlanningAndFinalVerification(string search, string directory)
	{
		var entry = ElfFixtures.Create("libstdc++.so.6", requires: "GLIBCXX_3.4.32", loader: LOADER);
		var library = ElfFixtures.Create(provides: "GLIBCXX_3.4.32");
		var file = directory + "libstdc++.so.6";
		var manifest = this.NativeApplication("tar.gz", entry, $"environment!LD_LIBRARY_PATH={search}", other: new() { [file] = library });
		var app = Assert.Single(ServicePlanner.Prepare(manifest));

		Assert.Equal(search, app.Environment["LD_LIBRARY_PATH"]);
		Assert.Empty(app.Libraries.Packages);

		var archive = Path.Combine(_root, "filesystem.tar");
		ElfFixtures.Export(archive, new()
		{
			["opt/demo/entry"] = entry,
			["opt/demo/" + file] = library,
			[LOADER[1..]] = ElfFixtures.Create(),
			["lib64/libstdc++.so.6"] = ElfFixtures.Create(provides: "GLIBCXX_3.4.28"),
		});
		app.Libraries.Verify(archive, TestContext.Current.CancellationToken);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void ElfSearchPathsKeepSemicolonsInDirectoryNames(bool rpath)
	{
		var entry = ElfFixtures.Create("libstdc++.so.6", "/other;/opt/demo/lib", loader: LOADER, rpath: rpath);
		var manifest = this.NativeApplication("deb", entry, other: new() { ["lib/libstdc++.so.6"] = ElfFixtures.Create() });

		Assert.Equal("libstdc++6", Assert.Single(ServicePlanner.Prepare(manifest)).Libraries.Packages);
	}

	[Theory]
	[InlineData("loader", "ld-linux")]
	[InlineData("missing", "libcustom.so")]
	[InlineData("abi", "GLIBC_2.38")]
	[InlineData("architecture", "arm64")]
	[InlineData("cycle", "libcustom.so")]
	[InlineData("explicit", "libatomic.so.1")]
	[InlineData("musl", "ld-musl")]
	[InlineData("glibc", null)]
	[InlineData("musl-ok", null)]
	public void FinalFilesystemChecksLoaderLinksAndTransitiveVersions(string scenario, string expected)
	{
		var loader = scenario.StartsWith("musl", StringComparison.Ordinal) ? "/lib/ld-musl-x86_64.so.1" : LOADER;
		var app = ElfFixtures.Create("libcustom.so", "$ORIGIN/lib", loader: loader);
		var manifest = this.NativeApplication("deb", app, scenario == "explicit" ? "libraries=libatomic" : "");
		var plan = Assert.Single(ServicePlanner.Prepare(manifest)).Libraries;
		var archive = Path.Combine(_root, "filesystem.tar");
		var files = new Dictionary<string, byte[]>
		{
			["opt/demo/entry"] = app,
			["usr/lib64/libc.so.6"] = ElfFixtures.Create(provides: scenario == "abi" ? "GLIBC_2.35" : "GLIBC_2.38"),
		};
		var links = new Dictionary<string, string> { ["lib64"] = "usr/lib64", ["opt/demo/lib/libcustom.so"] = "libcustom.so.1" };

		if(scenario is not ("loader" or "musl"))
			files[loader == LOADER ? "usr/lib64/ld-linux-x86-64.so.2" : loader[1..]] = ElfFixtures.Create();

		if(scenario != "missing")
			files["opt/demo/lib/libcustom.so.1"] = ElfFixtures.Create("libc.so.6", requires: "GLIBC_2.38", arm: scenario == "architecture");

		if(scenario == "cycle")
			links["opt/demo/lib/libcustom.so"] = "../lib/libcustom.so";

		ElfFixtures.Export(archive, files, links);
		if(expected == null)
			plan.Verify(archive, TestContext.Current.CancellationToken);
		else
		{
			var error = Assert.Throws<ContainerizationException>(() => plan.Verify(archive, TestContext.Current.CancellationToken));
			Assert.Contains(expected, error.Message);
		}
	}

	[Theory]
	[InlineData(true, false, "")]
	[InlineData(false, false, "libgcc-s1")]
	[InlineData(false, true, "")]
	public void OnlyLegacyRPathIsInheritedByIndirectDependencies(bool rpath, bool environment, string packages)
	{
		var file = ElfFixtures.Create("libprivate.so", "$ORIGIN/lib", loader: LOADER, rpath: rpath);
		var settings = environment ? "environment!LD_LIBRARY_PATH=/opt/demo/lib" : "";
		var manifest = this.NativeApplication("tar.gz", file, settings, other: new()
		{
			["lib/libprivate.so"] = ElfFixtures.Create("libgcc_s.so.1"),
			["lib/libgcc_s.so.1"] = ElfFixtures.Create(),
		});

		Assert.Equal(packages, Assert.Single(ServicePlanner.Prepare(manifest)).Libraries.Packages);
	}

	[Fact]
	public void UnrelatedBinariesAreIgnoredAndLargeExecutablesUseTheSameChecks()
	{
		var file = ElfFixtures.Create("libz.so.1", loader: LOADER);
		Array.Resize(ref file, 5 * 1024 * 1024);
		var manifest = this.NativeApplication("rpm", file, other: new()
		{
			["tools/other"] = ElfFixtures.Create(arm: true),
			["tools/bad"] = "\u007fELF"u8.ToArray(),
		});

		Assert.Equal("zlib", Assert.Single(ServicePlanner.Prepare(manifest)).Libraries.Packages);
	}

	[Fact]
	public void PrivateLibrariesUseExpandedSearchPathsInPlanAndReplay()
	{
		this.Write(".env", "library_dirs=/opt/demo/empty;/opt/demo/lib\n");
		var file = ElfFixtures.Create("libstdc++.so.6", loader: LOADER);
		var manifest = this.NativeApplication("tar.gz", file, "environment!LD_LIBRARY_PATH=${library_dirs}",
			other: new() { ["lib/libstdc++.so.6"] = ElfFixtures.Create("libgcc_s.so.1") });
		Assert.Equal("libgcc-s1", Assert.Single(ServicePlanner.Prepare(manifest)).Libraries.Packages);
		var draft = new ContainerBundleBuilder(new RejectRunner()).Plan(manifest);
		Assert.Contains("${library_dirs}", File.ReadAllText(draft));
		var replay = ManifestFactory.Create(CreateContext(draft), make: true);
		Assert.Equal("libgcc-s1", Assert.Single(ServicePlanner.Prepare(replay)).Libraries.Packages);
	}

	private ContainerManifest NativeApplication(string format, byte[] file, string settings = "", string architecture = "x64", Dictionary<string, byte[]> other = null)
	{
		var package = $"demo.{format}";
		var binaries = other ?? [];
		binaries.Add("entry", file);
		PackageFixtures.Write(Path.Combine(_root, package), "demo", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["demo.service"] = "[Service]\nWorkingDirectory=/opt/demo\nExecStart=/opt/demo/entry --flag\n",
		}, architecture, binaries);
		var input = this.Write("native.container", $"name=demo\nversion=1.0\nsource=.\narchitecture={architecture}\n[demo]\npackage={package}\n{settings}\n");
		return ManifestFactory.Create(CreateContext(input), planning: true);
	}
}
