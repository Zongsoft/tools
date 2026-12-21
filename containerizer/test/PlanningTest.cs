using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Zongsoft.Components;
using Zongsoft.Configuration;
using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

public sealed partial class PlanningTest : IDisposable
{
	private readonly string _root = Path.Combine(Path.GetTempPath(), "containerizer-planning-" + Guid.NewGuid().ToString("N"));
	public PlanningTest() => Directory.CreateDirectory(_root);
	public void Dispose() => Directory.Delete(_root, true);

	[Fact]
	public void PlanRetainsReferencesWarnsForMissingValuesAndNeverRunsEngine()
	{
		this.Write(".settings", "[redis]\ntag=8.4\nsettings=storage=temporary;password=${cache_password}\n");
		var manifest = this.Create("redis", "rustfs");
		var path = new ContainerBundleBuilder(new RejectRunner()).Plan(manifest);
		var draft = ContainerManifest.Read(path);

		Assert.Equal("plan", draft["stage"]);
		Assert.False(draft.IsComplete);
		Assert.Equal("${cache_password}", draft.Components[0].Settings["password"]);
		Assert.Equal("temporary", draft.Components[0].Settings["storage"]);
		Assert.Equal("${rustfs:access_key}", draft.Components[1].Settings["access-key"]);
		Assert.Null(draft.Components[0]["digest"]);
		Assert.Empty(Directory.GetFiles(_root, "*.tar.gz"));
		Assert.Equal("[redis]\ntag=8.4\nsettings=storage=temporary;password=${cache_password}\n", File.ReadAllText(Path.Combine(_root, ".settings")));
	}

	[Theory]
	[InlineData("worker", "docker.io/library/worker", "latest")]
	[InlineData("team/worker:dev", "docker.io/team/worker", "dev")]
	[InlineData("localhost:5000/team/worker", "localhost:5000/team/worker", "latest")]
	[InlineData("registry.example.org:5000/team/worker:1.2", "registry.example.org:5000/team/worker", "1.2")]
	public void PlansImageApplicationsWithoutResolvingTagsOrOverridingStartup(string image, string repository, string tag)
	{
		this.Write("config.txt", "literal");
		this.Write(".env", "worker_image=" + image);
		var input = this.Write("input.container", "name=example\nsource=.\noutput=plans\nversion=1.0\ndistribution=debian\n[worker]\nimage=${worker_image}\nfile!/etc/worker/config.txt=./config.txt\nenvironment!PROFILE=dev\n");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var path = new ContainerBundleBuilder(new RejectRunner()).Plan(manifest);
		var draft = Assert.Single(ContainerManifest.Read(path).Components);

		Assert.Equal(image, draft["image"]);
		Assert.Null(draft["digest"]);
		Assert.Null(draft["tag"]);
		var source = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(path))));
		Assert.Equal("application", source.Plan.Kind);
		Assert.Equal(repository, source.Plan.Image.Repository);
		Assert.Equal(tag, source.Plan.Image.SourceTag);
		Assert.Null(source.Plan.Entrypoint);
		Assert.Null(source.Plan.Command);
		Assert.Null(source.Plan.User);
		Assert.Null(source.Plan.WorkingDirectory);
		Assert.Null(source.Plan.Health.Test);
		Assert.Empty(source.Plan.Ports);
		Assert.Equal("dev", source.Environment["PROFILE"]);
		Assert.Equal(Path.Combine(_root, "config.txt"), source.Configuration["/etc/worker/config.txt"].Source);
	}

	[Theory]
	[InlineData("image=")]
	[InlineData("image=worker\npackage=missing.deb")]
	[InlineData("image=worker\npackage=")]
	[InlineData("image=worker\ntag=dev")]
	[InlineData("image=worker\ntemplate=redis")]
	[InlineData("image=worker\nruntime=java")]
	[InlineData("image=worker\nruntime-id=temurin@21")]
	[InlineData("image=worker\npublish!http=auto")]
	[InlineData("image=worker\nprobe-host!app=test")]
	[InlineData("image=worker\nhealth=bad")]
	[InlineData("image=worker\nfile!relative=config.txt")]
	[InlineData("image=worker\nfile!/data/../config=config.txt")]
	[InlineData("image=worker\nfile!/data=config.txt\nfile!/data/file=config.txt")]
	[InlineData("image=worker\nfile!/etc/missing=missing.txt")]
	[InlineData("image=--help")]
	[InlineData("image=https://registry.example.org/worker")]
	[InlineData("image=worker:")]
	[InlineData("image=worker@sha256:invalid")]
	[InlineData("image=sha256:123")]
	public void RejectsInvalidImageApplicationsBeforeWritingDraft(string declaration)
	{
		this.Write("config.txt", "sample");
		var input = this.Write("input.container", $"name=example\nsource=.\noutput=plans\nversion=1.0\ndistribution=debian\n[worker]\n{declaration}\n");
		var failure = Assert.Throws<ContainerizationException>(() =>
		{
			var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
			new ContainerBundleBuilder(new RejectRunner()).Plan(manifest);
		});

		Assert.Equal(2, failure.Code);
		Assert.False(File.Exists(Path.Combine(_root, "plans", "example@1.0-x64.container")));
	}

	[Theory]
	[InlineData("redis", "", "2.4-LTS")]
	[InlineData("redis", "tag=reviewed", "reviewed")]
	[InlineData("redis@latest", "tag=reviewed", "latest")]
	public void ServiceTagPrecedenceSurvivesPlanReplay(string argument, string setting, string expected)
	{
		this.Write("cache.template", "version=1\nimage=example.com/team/cache\nTag=2.4-LTS\n");
		this.Write(".settings", $"[redis]\ntemplate=cache.template\n{setting}\n");
		var path = new ContainerBundleBuilder(new RejectRunner()).Plan(this.Create(argument, "--tag:delivery"));
		var draft = ContainerManifest.Read(path);

		Assert.Equal("delivery", draft["tag"]);
		Assert.Equal(expected, Assert.Single(draft.Components)["tag"]);

		this.Write("cache.template", "version=1\nimage=example.com/team/cache\ntag=changed\n");
		this.Write(".settings", "[redis]\ntag=changed\n");
		var replay = ManifestFactory.Create(CreateContext(path), make: true);
		Assert.Equal(expected, Assert.Single(ServicePlanner.Prepare(replay)).Component["tag"]);
	}

	[Theory]
	[InlineData("", "", "latest")]
	[InlineData("tag=2.4", "", "2.4")]
	[InlineData("tag=2.4", "tag=explicit", "explicit")]
	public void ManifestServiceTagIgnoresOutputSettings(string template, string declaration, string expected)
	{
		this.Write(".settings", "[cache]\ntag=ignored\n");
		this.Write("cache.template", $"version=1\nimage=example.com/team/cache\n{template}\n");
		var input = this.Write("input.container", $"name=example\nversion=1.0\nsource=.\noutput=.\n[cache]\ntemplate=cache.template\n{declaration}\n");
		var manifest = ManifestFactory.Create(CreateContext(input));
		Assert.Equal(expected, Assert.Single(ServicePlanner.Prepare(manifest)).Component["tag"]);
	}

	[Theory]
	[InlineData("")]
	[InlineData("bad tag")]
	[InlineData("repository:tag")]
	[InlineData("${version}")]
	public void RejectsInvalidTemplateTagsEvenWhenOverridden(string tag)
	{
		this.Write("cache.template", $"version=1\nimage=example.com/team/cache\nTag={tag}\n");
		this.Write(".settings", "[redis]\ntemplate=cache.template\n");
		var manifest = this.Create("redis@stable");
		var failure = Assert.Throws<ContainerizationException>(() => new ContainerBundleBuilder(new RejectRunner()).Plan(manifest));
		Assert.Equal(2, failure.Code);
		Assert.Contains("cache.template(3,1)", failure.Message, StringComparison.Ordinal);
		Assert.False(File.Exists(manifest.ManifestPath));

		var direct = ManifestFactory.Create(CreateContext("redis@stable", "--source:" + _root, "--name:example", "--version:1.0"));
		Assert.Equal(2, Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(direct)).Code);
	}

	[Theory]
	[InlineData("relative")]
	[InlineData("dot")]
	[InlineData("parent")]
	[InlineData("absolute")]
	[InlineData("variable")]
	public void DefaultTemplatePathsUseSourceAndSurvivePlanReplay(string form)
	{
		var sourceDirectory = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
		var output = Directory.CreateDirectory(Path.Combine(sourceDirectory, "output")).FullName;
		var templates = Directory.CreateDirectory(Path.Combine(form == "parent" ? _root : sourceDirectory, "custom templates")).FullName;
		var template = Path.Combine(templates, "metrics.template");
		var configuration = Path.Combine(templates, "metrics.yaml");

		File.WriteAllText(template, "version=1\nimage=docker.io/prom/prometheus\n[configuration]\n/etc/prometheus/prometheus.yml=metrics.yaml\n");
		File.WriteAllText(configuration, "# ${literal}\nscrape_configs: []\n");
		File.WriteAllText(Path.Combine(sourceDirectory, ".env"), "templates=custom templates\n");

		var input = form switch
		{
			"dot" => "./custom templates/metrics.template",
			"parent" => "../custom templates/metrics.template",
			"absolute" => template.Replace('\\', '/'),
			"variable" => "${templates}/metrics.template",
			_ => "custom templates/metrics.template",
		};

		var defaults = $"[prometheus]\ntag=default-tag\ntemplate={input}\n[otel]\ntemplate=missing.template\n";
		var settings = Path.Combine(output, ".settings");
		File.WriteAllText(settings, defaults);

		var manifest = ManifestFactory.Create(CreateContext("prometheus@explicit-tag", "--source:" + sourceDirectory, "--output:output", "--name:example", "--version:1.0", "--distribution:debian"), planning: true);
		var path = new ContainerBundleBuilder(new RejectRunner()).Plan(manifest);
		var draft = Assert.Single(ContainerManifest.Read(path).Components);
		Assert.Equal(Path.GetRelativePath(sourceDirectory, template).Replace('\\', '/'), draft["template"]);
		Assert.Equal("explicit-tag", draft["tag"]);
		Assert.Equal(defaults, File.ReadAllText(settings));

		File.WriteAllText(settings, "invalid defaults must not be read on replay");
		var make = ManifestFactory.Create(CreateContext(path), make: true);
		var service = Assert.Single(ServicePlanner.Prepare(make));
		Assert.Equal("prometheus", service.Plan.Id);
		Assert.Equal("docker.io/prom/prometheus", service.Plan.Image.Repository);
		Assert.Equal(Files.Hash(template), service.Plan.TemplateHash);
		Assert.Equal(configuration, service.Configuration["/etc/prometheus/prometheus.yml"].Source);
		Assert.Equal("# ${literal}\nscrape_configs: []\n", File.ReadAllText(configuration));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void DefaultTemplateCanSelectAnotherBuiltInForPlanAndDirectBuild(bool planning)
	{
		this.Write(".settings", "[redis]\ntemplate=VALKEY\n");
		var manifest = ManifestFactory.Create(CreateContext("redis", "--source:" + _root, "--name:example", "--version:1.0", "--distribution:debian"), planning);
		var source = Assert.Single(ServicePlanner.Prepare(manifest));
		Assert.Equal("valkey", source.Plan.Template);
		Assert.Equal("docker.io/valkey/valkey", source.Plan.Image.Repository);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void InvalidDefaultTemplatesNeverFallBackToBuiltIn(bool exists)
	{
		var template = Path.Combine(_root, "invalid.template");
		this.Write(".settings", "[prometheus]\ntemplate=invalid.template\n");

		if(exists)
			File.WriteAllText(template, "version=1\nimage=docker.io/prom/prometheus\ninvalid=true\n");

		var manifest = this.Create("prometheus");
		var exception = Assert.Throws<ContainerizationException>(() => new ContainerBundleBuilder(new RejectRunner()).Plan(manifest));
		Assert.Equal(2, exception.Code);
		Assert.Contains(template, exception.Message, StringComparison.Ordinal);
		Assert.False(File.Exists(manifest.ManifestPath));
	}

	[Fact]
	public void EmptyEvaluatedDefaultTemplateIsRejected()
	{
		this.Write(".env", "template_path=\n");
		this.Write(".settings", "[prometheus]\ntemplate=${template_path}\n");
		Assert.Equal(2, Assert.Throws<ContainerizationException>(() => this.Create("prometheus")).Code);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void DefaultTemplateCannotReplaceManagedNginx(bool explicitIngress)
	{
		this.Write(".settings", "[nginx]\ntemplate=redis\n");
		var document = WebFixtures.CreateDocument(new WebFixtures.Site("api", ["http://0.0.0.0:80"]));
		var package = WebFixtures.WritePackage(Path.Combine(_root, "web.tar.gz"), "example.web", document, WebFixtures.Template(document));
		var components = explicitIngress ? new[] { package, "nginx" } : [package];
		Assert.Equal(2, Assert.Throws<ContainerizationException>(() => this.Create(components)).Code);
	}

	[Fact]
	public void DefaultTemplateAppliesToAutomaticIngressButNotApplicationPackages()
	{
		this.Write(".env", "ingress_template=nginx\n");
		this.Write(".settings", "[nginx]\ntag=reviewed\ntemplate=${ingress_template}\n[example.web]\ntemplate=missing.template\n");

		var document = WebFixtures.CreateDocument(new WebFixtures.Site("api", ["http://0.0.0.0:80"]));
		var package = WebFixtures.WritePackage(Path.Combine(_root, "web.tar.gz"), "example.web", document, WebFixtures.Template(document));
		var manifest = this.Create(package);

		Assert.Null(manifest.Components[0]["template"]);
		Assert.Equal("nginx", manifest.Components[1]["template"]);
		Assert.Equal("reviewed", manifest.Components[1]["tag"]);
		Assert.Equal(2, ServicePlanner.Prepare(manifest).Count);
	}

	[Theory]
	[InlineData(null, null, "existing")]
	[InlineData(null, "existing", "existing")]
	[InlineData("debian", null, "offline")]
	[InlineData("debian", "EXISTING", "existing")]
	[InlineData("debian", "online", "online")]
	[InlineData("debian", "offline", "offline")]
	public void BootstrapUsesTheTargetDistributionAndSurvivesPlanReplay(string distribution, string mode, string expected)
	{
		var arguments = new List<string> { "redis", "--source:" + _root, "--name:example", "--upstream:rocky", "--imaging:online" };
		if(distribution != null)
			arguments.Add("--distribution:" + distribution);
		if(mode != null)
			arguments.Add("--bootstrap:" + mode);

		var manifest = ManifestFactory.Create(CreateContext([.. arguments]), planning: true);
		var path = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache")).Plan(manifest);
		var draft = ContainerManifest.Read(path);
		var make = ManifestFactory.Create(CreateContext(path), make: true);

		Assert.Equal(expected, draft["bootstrap"]);
		Assert.Equal(expected, make["bootstrap"]);
		Assert.Equal(distribution == null ? null : "debian@13", make["distribution"]);
		Assert.Equal("rocky@9", make["upstream"]);
		Assert.Equal("online", make["imaging"]);
	}

	[Theory]
	[InlineData(null, "offline")]
	[InlineData("online", "online")]
	[InlineData("offline", "offline")]
	public void ImagingOptionIsRecordedWithoutAnEngineAndPreservedForMake(string option, string expected)
	{
		var arguments = new List<string> { "redis", "--source:" + _root, "--name:example", "--version:1.0", "--distribution:debian" };
		if(option != null)
			arguments.Add("--imaging:" + option);

		var manifest = ManifestFactory.Create(CreateContext([.. arguments]), planning: true);
		var path = new ContainerBundleBuilder(new RejectRunner()).Plan(manifest);
		var make = ManifestFactory.Create(CreateContext(path), make: true);

		Assert.Equal(expected, make["imaging"]);
		Assert.Equal("offline", make["bootstrap"]);
		Assert.False(make.Root.ContainsKey("mode"));
	}

	[Theory]
	[InlineData(null, true)]
	[InlineData("--refresh:disabled", false)]
	[InlineData("--refresh=${rebuild}", false)]
	[InlineData("--refresh", true)]
	public void RefreshUsesTheSourceProfileAndCommandPrecedence(string option, bool expected)
	{
		File.WriteAllText(Path.Combine(_root, ".env"), "refresh=on\nrebuild=off\n");
		string[] arguments = ["redis", "--source:" + _root, "--name:example", "--version:1.0", "--distribution:debian"];
		var context = CreateContext(option == null ? arguments : [.. arguments, option]);
		var manifest = ManifestFactory.Create(context, planning: true);

		Assert.Equal(expected, context.Options.Switch("refresh", manifest.Evaluator.GetOption));
		Assert.False(manifest.Root.ContainsKey("refresh"));
	}

	[Fact]
	public async Task InvalidRefreshFailsBeforeWritingThePlanAsync()
	{
		File.WriteAllText(Path.Combine(_root, ".env"), "rebuild=typo\n");
		var context = CreateContext("redis", "--source:" + _root, "--name:example", "--version:1.0", "--distribution:debian", "--refresh:${rebuild}");
		var exception = await Assert.ThrowsAsync<CommandOptionValueException>(async () => await ((ICommand)new PlanCommand()).ExecuteAsync(context, TestContext.Current.CancellationToken));

		Assert.Equal("refresh", exception.OptionName);
		Assert.Empty(Directory.GetFiles(_root, "*.container"));
	}

	[Fact]
	public void RefreshIsAnExecutionOptionAndIsNeverWrittenToTheManifest()
	{
		var manifest = this.Create("redis", "--refresh");
		var path = new ContainerBundleBuilder(new RejectRunner(), refresh: true).Plan(manifest);
		var context = CreateContext(path, "--refresh");

		Assert.True(context.Options.Switch("refresh"));
		Assert.False(CreateContext(path).Options.Switch("refresh"));
		Assert.False(CreateContext(path, "--refresh:false").Options.Switch("refresh"));
		Assert.False(ManifestFactory.Create(context, make: true).Root.ContainsKey("refresh"));
		Assert.DoesNotContain("refresh", File.ReadAllText(path));
	}

	[Fact]
	public void NacosModeIsAServiceSettingIndependentOfImaging()
	{
		var manifest = this.Create("nacos");
		manifest.Components[0]["settings"] = "mode=standalone";
		manifest.Components[0]["imaging"] = "online";

		var path = new ContainerBundleBuilder(new RejectRunner()).Plan(manifest);
		var component = Assert.Single(ContainerManifest.Read(path).Components);

		Assert.Equal("standalone", component.Settings["mode"]);
		Assert.Equal("online", component["imaging"]);
		Assert.False(component.Values.ContainsKey("mode"));
	}

	[Theory]
	[InlineData("x64")]
	[InlineData("arm64")]
	public void PlanRecordsTheTargetOnceAndMakeInheritsIt(string architecture)
	{
		var manifest = this.Create("redis");
		manifest["architecture"] = architecture;
		var path = new ContainerBundleBuilder(new RejectRunner()).Plan(manifest);
		var draft = ContainerManifest.Read(path);

		Assert.Equal(architecture, draft["architecture"]);
		Assert.Equal("debian@13", draft["distribution"]);

		var component = Assert.Single(draft.Components);
		Assert.False(component.Values.ContainsKey("platform"));
		Assert.False(component.Values.ContainsKey("architecture"));

		var make = ManifestFactory.Create(CreateContext(path), make: true);
		Assert.Equal(architecture, make["architecture"]);
		Assert.Single(ServicePlanner.Prepare(make));
	}

	[Theory]
	[InlineData(true, "architecture", "arm64", true)]
	[InlineData(false, "architecture", "arm64", true)]
	[InlineData(false, "distribution", "ubuntu@22.04", false)]
	public void ImageIdentityUsesTheRootTarget(bool planning, string key, string value, bool invalidated)
	{
		var manifest = this.Create("redis");
		ServicePlanner.Prepare(manifest);
		var component = manifest.Components[0];
		component["digest"] = "sha256:" + new string('a', 64);
		component["timestamp"] = "2026-09-15T05:30:05Z";
		component["size"] = "123456";

		var path = manifest.Prepare(_root, planning);
		Assert.Equal(component["digest"], Assert.Single(ContainerManifest.Read(path).Components)["digest"]);

		File.WriteAllText(path, File.ReadAllText(path).Replace(key + "=" + manifest[key], key + "=" + value, StringComparison.Ordinal));
		var make = ManifestFactory.Create(CreateContext(path), make: true);
		Assert.Equal(value, make[key]);
		var replay = Assert.Single(make.Components);

		foreach(var field in new[] { "digest", "timestamp", "size", "identity" })
			Assert.Equal(invalidated ? null : component[field], replay[field]);

		Assert.Single(ServicePlanner.Prepare(make));
		Assert.False(replay.Values.ContainsKey("platform"));
		Assert.False(replay.Values.ContainsKey("architecture"));
	}

	[Fact]
	public void MakeUsesEditedDraftAndResolvesValuesAfterSplittingSettings()
	{
		this.Write(".settings", "[redis]\ntag=8.4\nsettings=password=shared;storage=persistent\n");
		var path = new ContainerBundleBuilder(new RejectRunner()).Plan(this.Create("redis"));
		var text = File.ReadAllText(path);
		text = text.Replace("password=shared", "password=${test_password}", StringComparison.Ordinal);
		File.WriteAllText(path, text);
		this.Write(".settings", "intentionally invalid and must not be read");
		var manifest = ManifestFactory.Create(CreateContext(path));
		manifest.Evaluator.SetVariable("test_password", "a;b=c\"d${literal}");
		manifest.Evaluator.SetVariable("literal", "value");
		var source = Assert.Single(ServicePlanner.Prepare(manifest));

		Assert.Contains("a;b=c\"dvalue", source.Plan.Command);
		Assert.Contains("a;b=c\"dvalue", source.Plan.Health.Test);
		Assert.Equal("a;b=c\"dvalue", manifest.Components[0].Settings["password"]);
	}

	[Fact]
	public void EmptyCollectionUsesTemplateDefaultsAndEmptyPasswordSuppressesBinding()
	{
		var path = this.Write("draft.container", "name=example\nversion=1.0\ndistribution=debian\nstage=plan\n[redis]\nsettings=\n");
		this.Write(".settings", "[redis]\nsettings=password=shared;storage=temporary\n");
		var manifest = ManifestFactory.Create(CreateContext(path));
		var source = Assert.Single(ServicePlanner.Prepare(manifest));
		Assert.Equal("persistent", source.Settings["storage"]);
		Assert.Equal("both", source.Settings["persistence"]);
		Assert.Equal("", source.Settings["password"]);
		Assert.DoesNotContain("--requirepass", source.Plan.Command);

		var mysql = this.Create("mysql");
		mysql.Components[0]["settings"] = "root-password=";
		mysql.Evaluator.SetVariable("mysql:root_password", "must-not-be-used");
		Assert.Contains("root-password", TemplateCatalog.Read(mysql.Components[0], mysql).MissingSettings);
	}

	[Theory]
	[InlineData("redis")]
	[InlineData("valkey")]
	public void CacheTemplatesDeclareTheDataAccountIndependentlyOfTheEntrypointUser(string name)
	{
		var manifest = this.Create(name);
		var source = TemplateCatalog.Read(manifest.Components[0], manifest);
		Assert.Equal(name, Assert.Single(source.Plan.Mounts).User);
		Assert.Null(source.Plan.User);
	}

	[Theory]
	[InlineData(null, 9001)]
	[InlineData("none", 0)]
	[InlineData("127.0.0.1:19001", 19001)]
	public void RustfsConsoleDefaultsToLoopbackAndAllowsAnExplicitOverride(string value, int host)
	{
		var manifest = this.Create("rustfs");
		if(value != null)
			manifest.Components[0]["settings"] = $"console-port={value}";

		var source = TemplateCatalog.Read(manifest.Components[0], manifest);
		var console = Assert.Single(source.Plan.Ports, port => port.Name == "console-port");

		Assert.Equal(9001, console.Container);
		Assert.Equal(host, console.Host);
		Assert.Equal("127.0.0.1", console.Address);
		Assert.Equal(value ?? "127.0.0.1:9001", source.Settings["console-port"]);
	}

	[Theory]
	[InlineData("emqx", "dashboard-port", 18083)]
	[InlineData("emqx", "websocket-port", 8083)]
	[InlineData("nats", "monitoring-port", 8222)]
	[InlineData("clickhouse", "native-port", 9000)]
	[InlineData("otel", "http-port", 4318)]
	[InlineData("nacos", "console-port", 8080)]
	[InlineData("nacos", "grpc-port", 9848)]
	public void SecondaryTemplatePortsAreOptionalAndUseTheCommonPortSettings(string name, string setting, int target)
	{
		var manifest = this.Create(name);
		var source = TemplateCatalog.Read(manifest.Components[0], manifest);
		Assert.Equal(0, Assert.Single(source.Plan.Ports, port => port.Name == setting).Host);

		manifest.Components[0]["settings"] = $"{setting}=127.0.0.1:19001";
		source = TemplateCatalog.Read(manifest.Components[0], manifest);
		var port = Assert.Single(source.Plan.Ports, port => port.Name == setting);

		Assert.Equal(19001, port.Host);
		Assert.Equal(target, port.Container);
	}

	[Theory]
	[InlineData(null, 6060)]
	[InlineData("none", 0)]
	[InlineData("127.0.0.1:16060", 16060)]
	public void TdengineSharesRestAndWebsocketAndPublishesExplorer(string value, int host)
	{
		var manifest = this.Create("tdengine");
		if(value != null)
			manifest.Components[0]["settings"] = $"console-port={value}";

		var source = TemplateCatalog.Read(manifest.Components[0], manifest);
		Assert.Equal(2, source.Plan.Ports.Count);
		var adapter = Assert.Single(source.Plan.Ports, port => port.Container == 6041);
		Assert.Equal(6041, adapter.Host);
		var console = Assert.Single(source.Plan.Ports, port => port.Container == 6060);
		Assert.Equal(host, console.Host);
		Assert.Equal("127.0.0.1", console.Address);
	}

	[Theory]
	[InlineData("none", "temporary", "", "no")]
	[InlineData("rdb", "persistent", "3600 1 300 100 60 10000", "no")]
	[InlineData("aof", "temporary", "", "yes")]
	[InlineData("both", "persistent", "3600 1 300 100 60 10000", "yes")]
	public void CacheSettingsGenerateMatchingCommandsMountsAndPorts(string persistence, string storage, string snapshot, string append)
	{
		var manifest = this.Create("redis");
		manifest.Components[0]["settings"] = $"persistence={persistence};storage={storage};port=none";
		var source = Assert.Single(ServicePlanner.Prepare(manifest));
		var command = source.Plan.Command;

		Assert.Equal(snapshot, command[Array.IndexOf(command, "--save") + 1]);
		Assert.Equal(append, command[Array.IndexOf(command, "--appendonly") + 1]);
		Assert.Equal(storage == "temporary", Assert.Single(source.Plan.Mounts).Temporary);
		Assert.Equal(6379, Assert.Single(source.Plan.Ports).Container);

		source.Plan.Image.Reference = "example";
		source.Plan.Image.Platform = "linux/amd64";
		ComposeWriter.Write(new ContainerBundlePlan { Project = "example" }, [source], _root);
		using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(_root, "compose.yaml")));
		var service = json.RootElement.GetProperty("services").GetProperty("redis");

		Assert.False(service.TryGetProperty("ports", out _));
		var volume = service.GetProperty("volumes")[0];

		Assert.Equal(storage == "temporary" ? "volume" : "bind", volume.GetProperty("type").GetString());
		Assert.Equal(storage != "temporary", volume.TryGetProperty("source", out _));

		if(storage == "persistent")
			Assert.Equal("/var/lib/containerizer/data/example/redis", volume.GetProperty("source").GetString());
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void CustomDataMountsCollapseOnlyWhenThereIsOne(bool multiple)
	{
		var data = multiple ? "files=/files\nlogs=/logs\n" : "files=/files\n";
		this.Write("custom.template", $"version=1\nimage=docker.io/library/redis\n[data]\n{data}");
		var manifest = this.Create("redis");
		manifest.Components[0]["template"] = "custom.template";
		var source = TemplateCatalog.Read(manifest.Components[0], manifest);

		if(multiple)
		{
			Assert.Equal(2, source.Plan.Mounts.Count);
			Assert.Contains(source.Plan.Mounts, mount => mount.Source == "/var/lib/containerizer/data/example/redis/files" && mount.Target == "/files");
			Assert.Contains(source.Plan.Mounts, mount => mount.Source == "/var/lib/containerizer/data/example/redis/logs" && mount.Target == "/logs");
		}
		else
		{
			var mount = Assert.Single(source.Plan.Mounts);
			Assert.Equal("/var/lib/containerizer/data/example/redis", mount.Source);
			Assert.Equal("/files", mount.Target);
		}
	}

	[Fact]
	public void ReplanningCompleteManifestKeepsDigestAndEscapesLiteralVariableShapes()
	{
		var manifest = this.Create("redis");
		ServicePlanner.Prepare(manifest);
		manifest.Components[0]["settings"] = ServiceSettings.Format(new Dictionary<string, string> { ["password"] = "${absent};${absent}" });
		manifest.Components[0]["digest"] = "sha256:" + new string('a', 64);
		manifest.Prepare(_root);

		var original = File.ReadAllBytes(manifest.ManifestPath);
		var clone = ManifestFactory.Create(CreateContext(manifest.ManifestPath, "--version:2.0"), planning: true);
		var path = new ContainerBundleBuilder(new RejectRunner()).Plan(clone);
		var remake = ManifestFactory.Create(CreateContext(path));
		var source = Assert.Single(ServicePlanner.Prepare(remake));

		Assert.Contains("${absent};${absent}", source.Plan.Command);
		Assert.Equal(manifest.Components[0]["digest"], remake.Components[0]["digest"]);
		Assert.Equal(original, File.ReadAllBytes(manifest.ManifestPath));

		File.WriteAllText(path, File.ReadAllText(path).Replace("tag=latest", "tag=new", StringComparison.Ordinal));
		Assert.Null(ContainerManifest.Read(path).Components[0]["digest"]);
	}

	[Theory]
	[InlineData("password=\"a;b=c\";storage=temporary", "a;b=c")]
	[InlineData("password='a;\"b';storage=temporary", "a;\"b")]
	[InlineData("password=;storage=temporary", "")]
	[InlineData("password;storage=temporary", "")]
	[InlineData("password='=abc==';storage=temporary", "=abc==")]
	[InlineData("password='a\\'b;=c\\\\';storage=temporary", "a'b;=c\\")]
	[InlineData("password=\"a\\\"b;=c\";storage=temporary", "a\"b;=c")]
	[InlineData("password='a\\tb';storage=temporary", "a\tb")]
	public void SettingsRoundTripEmptyAndQuotedValues(string input, string password)
	{
		var values = ServiceSettings.Parse(input);
		Assert.Equal(password, values["password"]);
		Assert.Equal(password, ServiceSettings.Parse(ServiceSettings.Format(values))["password"]);
		Assert.Equal("temporary", values["storage"]);
	}

	[Theory]
	[InlineData("127.0.0.1:6379")]
	[InlineData("persistent")]
	[InlineData("${redis_password}")]
	[InlineData("a=b")]
	[InlineData("=abc==")]
	[InlineData("")]
	[InlineData(null)]
	[InlineData("a;b")]
	[InlineData("a\"b")]
	[InlineData("'abc'")]
	[InlineData(" padded ")]
	[InlineData(" \t ")]
	[InlineData("a\tb")]
	[InlineData(@"C:\data\cache")]
	[InlineData("a;'b\"=c\\")]
	public void SettingsOutputUsesCoreSyntaxAndPreservesParameterBoundaries(string value)
	{
		var output = ServiceSettings.Format(new Dictionary<string, string> { ["password"] = value, ["storage"] = "temporary" });
		var settings = Settings.Parse(output);
		Assert.Equal(2, settings.Count);
		Assert.True(settings.ContainsKey("password"));
		Assert.Equal(value ?? string.Empty, settings["password"] ?? string.Empty);
		Assert.Equal("temporary", settings["storage"]);

		var parsed = ServiceSettings.Parse(output);
		Assert.Equal(2, parsed.Count);
		Assert.Equal(value ?? string.Empty, parsed["password"]);
		Assert.Equal("temporary", parsed["storage"]);
	}

	[Theory]
	[InlineData("password=first;PASSWORD=second")]
	[InlineData("password;password=second")]
	[InlineData("password=;PASSWORD=")]
	[InlineData("invalid name=value")]
	public void SettingsKeepServiceParameterValidation(string text)
	{
		Assert.Throws<ContainerizationException>(() => ServiceSettings.Parse(text));
	}

	[Theory]
	[InlineData("127.0.0.1:6380", "127.0.0.1", 6380)]
	[InlineData("6380", "127.0.0.1", 6380)]
	[InlineData("[::1]:6380", "::1", 6380)]
	public void HostPortSupportsNumbersAndExplicitAddresses(string value, string address, int port)
	{
		var manifest = this.Create("redis");
		manifest.Components[0]["settings"] = "port=" + value;
		var mapped = Assert.Single(Assert.Single(ServicePlanner.Prepare(manifest)).Plan.Ports);

		Assert.Equal(address, mapped.Address);
		Assert.Equal(port, mapped.Host);
		Assert.Equal(6379, mapped.Container);
	}

	[Fact]
	public void InvalidValuesAndUnknownParametersFailDuringPlan()
	{
		foreach(var settings in new[] { "storage=memory", "persistence=unknown", "typo=true", "port=0" })
		{
			var manifest = this.Create("redis");
			manifest.Components[0]["settings"] = settings;
			Assert.Throws<ContainerizationException>(() => new ContainerBundleBuilder(new RejectRunner()).Plan(manifest));
		}
	}

	[Fact]
	public void RequiredBindingsWarnForEmptyVariablesAndAcceptExplicitEnvironment()
	{
		var manifest = this.Create("mysql");
		manifest.Evaluator.SetVariable("mysql:root_password", "");
		Assert.Contains("root-password", TemplateCatalog.Read(manifest.Components[0], manifest).MissingSettings);

		manifest.Components[0]["environment!MYSQL_ROOT_PASSWORD"] = "explicit";
		var source = TemplateCatalog.Read(manifest.Components[0], manifest);
		Assert.Empty(source.MissingSettings);
		Assert.Equal("explicit", source.Settings["root-password"]);

		manifest.Components[0]["settings"] = "root-password=different";
		Assert.Throws<ContainerizationException>(() => TemplateCatalog.Read(manifest.Components[0], manifest));
	}

	[Fact]
	public void SettingsRejectMultilineValuesBeforeManifestPublication()
	{
		Assert.Empty(ServiceSettings.Parse("  "));
		Assert.Throws<ContainerizationException>(() => ServiceSettings.Parse("password=\"a\nb\""));
		Assert.Throws<ContainerizationException>(() => ServiceSettings.Parse("password='a\\nb'"));
		Assert.Throws<ContainerizationException>(() => ServiceSettings.Parse("password='a\\rb'"));
		Assert.Throws<ContainerizationException>(() => ServiceSettings.Format(new Dictionary<string, string> { ["password"] = "a\nb" }));
	}

	[Fact]
	public void EnvironmentOverridesUnmanagedDefaultsAndTemplateNamesAreCaseInsensitive()
	{
		var source = new ServiceBuildContext(new() { Name = "example" });
		source.Environment["LANG"] = "old";
		ServiceOptions.ApplyEnvironment(new ContainerManifest.Component { ["environment!LANG"] = "new" }, source);
		Assert.Equal("new", source.Environment["LANG"]);

		var manifest = this.Create("Redis");
		var cache = TemplateCatalog.Read(manifest.Components[0], manifest);
		Assert.Equal("both", cache.Settings["persistence"]);
		Assert.Contains("--appendonly", cache.Plan.Command);
	}

	private ContainerManifest Create(params string[] components) => ManifestFactory.Create(CreateContext([.. components, "--source:" + _root, "--name:example", "--version:1.0", "--distribution:debian"]), planning: true);
	private static CommandContext CreateContext(params string[] arguments) => new(new CommandExecutor(), CommandLine.Parse(Utility.FormatCommand("containerize", arguments.Select(argument => argument.Replace('\\', '/')).ToArray()))[0], new ContainerizeCommand(), null);
	private string Write(string name, string content)
	{
		var path = Path.Combine(_root, name);
		File.WriteAllText(path, content);
		return path;
	}

	private sealed class RejectRunner : IProcessRunner
	{
		public Task<int> StreamAsync(string executable, IReadOnlyList<string> arguments, string directory, CancellationToken cancellation) => throw new InvalidOperationException("Plan must not start a streaming process.");
		public Task<ProcessResult> RunAsync(string executable, IReadOnlyList<string> arguments, string directory, CancellationToken cancellation, int timeoutSeconds = 900) => throw new InvalidOperationException("plan must not invoke an engine");
	}
}
