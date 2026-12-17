using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

public sealed class BootstrapPackageBuilderTest : IDisposable
{
	private readonly string _root = Path.Combine(Path.GetTempPath(), "containerizer-bootstrap-tests-" + Guid.NewGuid().ToString("N"));
	public BootstrapPackageBuilderTest() => Directory.CreateDirectory(_root);
	public void Dispose() => Directory.Delete(_root, true);

	[Theory]
	[InlineData("rocky@9", "offline")]
	[InlineData("rocky@9", "online")]
	[InlineData("alinux@3", "offline")]
	[InlineData("alinux@4", "offline")]
	[InlineData("alinux@4", "online")]
	[InlineData("rhel@10", "offline")]
	[InlineData("amazon@2023", "online", "docker")]
	[InlineData("oracle@10", "offline")]
	[InlineData("tencentos@4", "online", "moby")]
	[InlineData("openeuler@24.03", "offline", "docker-engine")]
	[InlineData("anolis@8", "online")]
	[InlineData("anolis@23", "online")]
	[InlineData("fedora@45", "offline")]
	public async Task ImportedRpmCollectionPreservesRepositoryAndPackagePolicyAsync(string distribution, string mode, string engine = "docker-ce")
	{
		var manifest = this.CreateManifest(mode);
		manifest["distribution"] = distribution;
		var profile = $"{distribution}_x64";
		var imported = Path.Combine(_root, ".containerizer", "bootstrap", profile);
		var expected = CreateCollection(imported, profile, engine);
		File.Delete(Path.Combine(imported, "packages", "requirements.txt"));
		var runner = new CollectionRunner();
		var delivery = Path.Combine(_root, "delivery");
		var actual = await this.CreateBuilder(runner).BuildAsync(manifest, Path.Combine(_root, "work"), delivery, TestContext.Current.CancellationToken);

		Assert.Equal(mode, actual.Mode);
		Assert.Equal(expected.Requirements, actual.Requirements);
		Assert.Equal(expected.Packages.Select(package => package.Name), actual.Packages.Select(package => package.Name));
		Assert.Equal("packages/repodata", actual.Repository);
		Assert.Equal(File.ReadAllBytes(Path.Combine(imported, expected.Metadata)), File.ReadAllBytes(Path.Combine(delivery, actual.Metadata)));
		AssertRepositoryBytes(imported, delivery);
		Assert.All(actual.Packages, package =>
		{
			Assert.Equal(mode == "offline", File.Exists(Path.Combine(delivery, package.Path)));
			Assert.Equal(package.Hash, Files.Hash(Path.Combine(imported, package.Path)));
			if(mode == "offline")
				Assert.Equal(File.ReadAllBytes(Path.Combine(imported, package.Path)), File.ReadAllBytes(Path.Combine(delivery, package.Path)));
		});
		Assert.Empty(runner.Calls);
	}

	[Theory]
	[InlineData("offline")]
	[InlineData("online")]
	public async Task CollectedRpmRequirementsAndMetadataSurviveOnlineCacheReuseAsync(string mode)
	{
		var collected = Path.Combine(_root, "collected");
		var expected = CreateCollection(collected);
		var runner = new CollectionRunner(collected);
		var cacheRoot = Path.Combine(_root, "cache");
		var legacy = BuildStorage.GetBootstrapCache(_root, "rocky@9_x64", cacheRoot);
		Directory.CreateDirectory(legacy);
		File.WriteAllText(Path.Combine(legacy, "bootstrap.lock.json"), "{}");
		var delivery = Path.Combine(_root, "first");
		var actual = await this.CreateBuilder(runner).BuildAsync(this.CreateManifest("online"), Path.Combine(_root, "work"), delivery, TestContext.Current.CancellationToken);
		var dockerfile = File.ReadAllText(Path.Combine(_root, "work", "bootstrap", "Dockerfile"));
		Assert.Contains("RUN sh /collect.sh centos docker-ce docker-ce-cli containerd.io docker-compose-plugin ca-certificates tar gzip coreutils util-linux\n", dockerfile, StringComparison.Ordinal);
		var cache = Assert.Single(Directory.GetDirectories(legacy));
		var cached = Files.Load(Path.Combine(cache, "bootstrap.lock.json"), ProtocolJson.Default.BootstrapPlan);

		Assert.Equal(expected.Requirements, actual.Requirements);
		Assert.Equal(expected.Packages.Select(package => package.Name), actual.Packages.Select(package => package.Name));
		Assert.Equal(expected.Requirements, cached.Requirements);
		Assert.Equal("packages/repodata", cached.Repository);
		Assert.All(actual.Packages, package =>
		{
			Assert.False(File.Exists(Path.Combine(delivery, package.Path)));
			Assert.Equal(package.Hash, Files.Hash(Path.Combine(cache, package.Path)));
		});
		AssertRepositoryBytes(collected, delivery);
		AssertRepositoryBytes(collected, cache);
		Assert.Single(runner.Calls, arguments => arguments[0] == "build");
		Assert.Single(runner.Calls, arguments => arguments[0] == "cp");

		var reused = Path.Combine(_root, "reused");
		var unused = new CollectionRunner();
		var restored = await this.CreateBuilder(unused).BuildAsync(this.CreateManifest(mode), Path.Combine(_root, "unused"), reused, TestContext.Current.CancellationToken);

		Assert.Equal(mode, restored.Mode);
		Assert.Equal(expected.Requirements, restored.Requirements);
		AssertRepositoryBytes(collected, reused);
		Assert.All(restored.Packages, package => Assert.Equal(mode == "offline", File.Exists(Path.Combine(reused, package.Path))));
		Assert.Empty(unused.Calls);
	}

	[Theory]
	[InlineData("missing", 3)]
	[InlineData("profile", 4)]
	[InlineData("docker-ce", 4)]
	[InlineData("docker-compose-plugin", 4)]
	public async Task AlibabaCloudLinuxRequiresMatchingImportedEngineAndComposeAsync(string failure, int code)
	{
		var manifest = this.CreateManifest("offline");
		manifest["distribution"] = "alinux@4";
		var runner = new CollectionRunner();
		var imported = Path.Combine(_root, ".containerizer", "bootstrap", "alinux@4_x64");

		if(failure != "missing")
		{
			var plan = CreateCollection(imported, failure == "profile" ? "rocky@9_x64" : "alinux@4_x64");
			plan.Requirements.Remove(failure);
			Files.Save(Path.Combine(imported, "bootstrap.lock.json"), plan, ProtocolJson.Default.BootstrapPlan);
		}

		var exception = await Assert.ThrowsAsync<ContainerizationException>(() => this.CreateBuilder(runner).BuildAsync(manifest, Path.Combine(_root, "work"), Path.Combine(_root, "delivery"), TestContext.Current.CancellationToken));
		Assert.Equal(code, exception.Code);
		if(failure == "missing")
			Assert.Contains("bootstrap=existing", exception.Message, StringComparison.Ordinal);
		Assert.Empty(runner.Calls);
	}

	[Fact]
	public async Task CollectorRejectsAnIncompatibleResolverBeforeBuildingAsync()
	{
		var path = Directory.CreateDirectory(Path.Combine(_root, ".containerizer", "distributions"));
		File.WriteAllText(Path.Combine(path.FullName, "lab.profile"), "versions=42\nformat=rpm\nmanager=dnf\nimage=docker.io/rockylinux/rockylinux:9\n[release]\nID=local\nVERSION_ID=42\n[bootstrap]\ncollection=automatic\nrepository=centos\n");
		var manifest = this.CreateManifest("offline");
		manifest["distribution"] = "lab@42";
		var runner = new CollectionRunner(_root);
		var exception = await Assert.ThrowsAsync<ContainerizationException>(() => this.CreateBuilder(runner).BuildAsync(manifest, Path.Combine(_root, "work"), Path.Combine(_root, "delivery"), TestContext.Current.CancellationToken));

		Assert.Equal(3, exception.Code);
		Assert.DoesNotContain(runner.Calls, arguments => arguments[0] == "build");
	}

	[Theory]
	[InlineData("null-package")]
	[InlineData("null-requirements")]
	[InlineData("empty-requirements")]
	[InlineData("null-name")]
	[InlineData("empty-name")]
	[InlineData("option-name")]
	[InlineData("space-name")]
	[InlineData("unicode-name")]
	[InlineData("capability-name")]
	[InlineData("unknown-name")]
	[InlineData("case-name")]
	[InlineData("duplicate-name")]
	[InlineData("null-repository")]
	[InlineData("empty-repository")]
	[InlineData("absolute-repository")]
	[InlineData("escaping-repository")]
	[InlineData("missing-repository")]
	[InlineData("missing-repomd")]
	public async Task InvalidRpmRepositoryDeclarationsAreRejectedOnImportAsync(string failure)
	{
		var imported = Path.Combine(_root, ".containerizer", "bootstrap", "rocky@9_x64");
		var plan = CreateCollection(imported);

		switch(failure)
		{
			case "null-package":
				plan.Packages.Add(null);
				break;
			case "null-requirements":
				plan.Requirements = null;
				break;
			case "empty-requirements":
				plan.Requirements.Clear();
				break;
			case "null-name":
				plan.Requirements = [null];
				break;
			case "empty-name":
				plan.Requirements = [""];
				break;
			case "option-name":
				plan.Requirements = ["--allowerasing"];
				break;
			case "space-name":
				plan.Requirements = ["docker ce"];
				break;
			case "unicode-name":
				plan.Requirements = ["d\u00F6cker"];
				break;
			case "capability-name":
				plan.Requirements = ["coreutils >= 0"];
				break;
			case "unknown-name":
				plan.Requirements = ["missing-package"];
				break;
			case "case-name":
				plan.Requirements = ["Docker-ce"];
				break;
			case "duplicate-name":
				plan.Requirements.Add(plan.Requirements[0]);
				break;
			case "null-repository":
				plan.Repository = null;
				break;
			case "empty-repository":
				plan.Repository = "";
				break;
			case "absolute-repository":
				plan.Repository = "/packages/repodata";
				break;
			case "escaping-repository":
				plan.Repository = "../repodata";
				break;
			case "missing-repository":
				plan.Repository = "packages/missing";
				break;
			case "missing-repomd":
				File.Delete(Path.Combine(imported, plan.Repository, "repomd.xml"));
				break;
		}

		if(failure is "option-name" or "space-name" or "unicode-name" or "capability-name")
			plan.Packages[0].Name = plan.Requirements[0];

		Files.Save(Path.Combine(imported, "bootstrap.lock.json"), plan, ProtocolJson.Default.BootstrapPlan);
		var runner = new CollectionRunner();
		var exception = await Assert.ThrowsAsync<ContainerizationException>(() => this.CreateBuilder(runner).BuildAsync(this.CreateManifest("offline"), Path.Combine(_root, "work"), Path.Combine(_root, "delivery"), TestContext.Current.CancellationToken));

		Assert.Equal(4, exception.Code);
		Assert.Empty(runner.Calls);
	}

	[Theory]
	[InlineData("0root")]
	[InlineData("root.name")]
	[InlineData("root_name")]
	[InlineData("root+name")]
	[InlineData("root-name")]
	public async Task ValidRpmRequirementNamesPreserveExactIdentityAsync(string name)
	{
		var imported = Path.Combine(_root, ".containerizer", "bootstrap", "rocky@9_x64");
		var plan = CreateCollection(imported);
		plan.Packages[2].Name = name;
		plan.Requirements[2] = name;
		Files.Save(Path.Combine(imported, "bootstrap.lock.json"), plan, ProtocolJson.Default.BootstrapPlan);

		var actual = await this.CreateBuilder(new CollectionRunner()).BuildAsync(this.CreateManifest("offline"), Path.Combine(_root, "work"), Path.Combine(_root, "delivery"), TestContext.Current.CancellationToken);

		Assert.Equal(name, actual.Requirements[2]);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ImportedRpmPackagesStillRequireMatchingHashAndLengthAsync(bool length)
	{
		var imported = Path.Combine(_root, ".containerizer", "bootstrap", "rocky@9_x64");
		var plan = CreateCollection(imported);
		var package = plan.Packages[0];

		if(length)
			package.Length++;
		else
			package.Hash = new string('0', 64);

		Files.Save(Path.Combine(imported, "bootstrap.lock.json"), plan, ProtocolJson.Default.BootstrapPlan);
		var runner = new CollectionRunner();
		var exception = await Assert.ThrowsAsync<ContainerizationException>(() => this.CreateBuilder(runner).BuildAsync(this.CreateManifest("online"), Path.Combine(_root, "work"), Path.Combine(_root, "delivery"), TestContext.Current.CancellationToken));

		Assert.Equal(4, exception.Code);
		Assert.Empty(runner.Calls);
	}

	[Fact]
	public void DebCollectorResolvesPackagesAndUrlsFromTheSameRequirements()
	{
		var script = File.ReadAllLines(TemplateCatalog.Find("bootstrap-deb.sh"));
		var commands = script.Where(line => line.Contains("Dir::State::status=/dev/null", StringComparison.Ordinal)).ToArray();

		Assert.Equal(2, commands.Length);
		Assert.Contains("--download-only", commands[0], StringComparison.Ordinal);
		Assert.Contains("--print-uris", commands[1], StringComparison.Ordinal);
		Assert.All(commands, line => Assert.Contains("install \"$@\"", line, StringComparison.Ordinal));
	}

	[Fact]
	public void RpmCollectorRecordsRootRequirementsAndCreatesRepository()
	{
		var script = File.ReadAllText(TemplateCatalog.Find("bootstrap-rpm.sh"));

		Assert.Contains("dnf install -y dnf-plugins-core ca-certificates createrepo_c", script, StringComparison.Ordinal);
		Assert.Contains("printf '%s\\n' \"$@\" > /delivery/requirements.txt", script, StringComparison.Ordinal);
		Assert.Contains("dnf download --resolve --alldeps --destdir=/delivery \"$@\"", script, StringComparison.Ordinal);
		Assert.Contains("createrepo_c /delivery", script, StringComparison.Ordinal);
		Assert.True(script.IndexOf("requirements.txt", StringComparison.Ordinal) < script.IndexOf("dnf download", StringComparison.Ordinal));
		Assert.True(script.IndexOf("dnf download", StringComparison.Ordinal) < script.IndexOf("createrepo_c /delivery", StringComparison.Ordinal));
	}

	private BootstrapPackageBuilder CreateBuilder(CollectionRunner runner) => new(new ContainerEngine("podman", runner), Path.Combine(_root, "cache"));
	private ContainerManifest CreateManifest(string mode) => new()
	{
		["source"] = _root,
		["distribution"] = "rocky@9",
		["architecture"] = "x64",
		["bootstrap"] = mode,
	};

	private static BootstrapPlan CreateCollection(string directory, string profile = "rocky@9_x64", string engine = "docker-ce")
	{
		var plan = new BootstrapPlan { Profile = profile, EngineVersion = "1.0", ComposeVersion = "1.0", Metadata = "packages/metadata.tsv", Repository = "packages/repodata", Requirements = [engine, "docker-compose-plugin", "coreutils"] };
		Directory.CreateDirectory(Path.Combine(directory, "packages", "repodata", "nested"));
		File.WriteAllText(Path.Combine(directory, plan.Repository, "repomd.xml"), "<repomd>fixture</repomd>");
		File.WriteAllBytes(Path.Combine(directory, plan.Repository, "nested", "primary.xml.gz"), [0, 1, 2, 254, 255]);

		foreach(var name in new[] { engine, "docker-compose-plugin", "coreutils", "coreutils-single", "curl", "curl-minimal" })
		{
			var relative = $"packages/{name}.rpm";
			var path = Path.Combine(directory, relative);
			File.WriteAllText(path, $"opaque {name} RPM fixture");
			plan.Packages.Add(new() { Name = name, Version = "1.0", Architecture = "x86_64", Path = relative, Url = $"https://example.com/{name}.rpm", Hash = Files.Hash(path), Length = new FileInfo(path).Length, Dependencies = "fixture-dependency" });
		}

		File.WriteAllText(Path.Combine(directory, plan.Metadata), string.Join('\n', plan.Packages.Select(package => $"{Path.GetFileName(package.Path)}\t{package.Name}\t{package.Version}\t{package.Architecture}\t{package.Url}\t{package.Dependencies}")) + "\n");
		File.WriteAllLines(Path.Combine(directory, "packages", "requirements.txt"), plan.Requirements);
		Files.Save(Path.Combine(directory, "bootstrap.lock.json"), plan, ProtocolJson.Default.BootstrapPlan);
		return plan;
	}

	private static void AssertRepositoryBytes(string expected, string actual)
	{
		foreach(var relative in new[] { "packages/repodata/repomd.xml", "packages/repodata/nested/primary.xml.gz" })
			Assert.Equal(File.ReadAllBytes(Path.Combine(expected, relative)), File.ReadAllBytes(Path.Combine(actual, relative)));
	}

	private sealed class CollectionRunner(string collection = null) : IProcessRunner
	{
		public List<string[]> Calls { get; } = [];
		public Task<int> StreamAsync(string executable, IReadOnlyList<string> arguments, string directory, CancellationToken cancellation) => throw new NotSupportedException();
		public Task<ProcessResult> RunAsync(string executable, IReadOnlyList<string> arguments, string directory, CancellationToken cancellation, int timeoutSeconds = 900)
		{
			this.Calls.Add(arguments.ToArray());
			Assert.NotNull(collection);
			if(arguments[0] == "image" && arguments[1] == "inspect")
				return Task.FromResult(new ProcessResult(0, JsonSerializer.Serialize(new[] { new { Id = "sha256:" + new string('a', 64), Digest = "sha256:" + new string('b', 64), Os = "linux", Architecture = "amd64", RepoDigests = new[] { "docker.io/rockylinux/rockylinux@sha256:" + new string('b', 64) } } }), ""));

			if(arguments[0] == "run" && arguments[^1] == "/etc/os-release")
				return Task.FromResult(new ProcessResult(0, "ID=\"rocky\"\nVERSION_ID='9.8'\n", ""));

			if(arguments[0] == "cp")
				Files.CopyTree(Path.Combine(collection, "packages"), arguments[^1]);

			return Task.FromResult(new ProcessResult(0, "", ""));
		}
	}
}
