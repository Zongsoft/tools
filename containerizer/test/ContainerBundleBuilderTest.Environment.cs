using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class ContainerBundleBuilderTest
{
	[Theory]
	[InlineData("api.tar.gz")]
	[InlineData("api.deb")]
	[InlineData("api.rpm")]
	public async Task ServiceEnvironmentSurvivesCompletionAndReplayAsync(string package)
	{
		this.CreateManifest("offline");
		PackageFixtures.Write(Path.Combine(_root, package), "api", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["api.service"] = """
				[Unit]
				Environment=IGNORED=outside
				[Service]
				WorkingDirectory=/opt/api
				ExecStart=/opt/api/server
				Environment="FOO=one" "BAR=two"
				Environment=STAGE=first STAGE=second NOTE=old
				Environment='NOTE=two words = value' EMPTY= TOKEN=a=b
				Environment="LITERAL=${NAME}" "PATH_TEXT=C:\\bin" "TITLE=\"hello\" 100%%"
				Environment=PROFILE=unit
				[Install]
				Environment=FOO=ignored
				""",
			["server"] = "#!/bin/sh\nexit 0\n",
		}, installPath: "/opt/api");

		var input = Path.Combine(_root, "input.container");
		File.WriteAllText(input, $"name=example\nversion=1.0\nsource=.\noutput=delivery\n[api]\npackage={package}\nenvironment!PROFILE=manifest\n");
		var builder = this.CreateBuilder(new BuildRunner());
		var draft = builder.Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		var manifest = ManifestFactory.Create(CreateContext(draft), make: true);
		var archive = await builder.BuildAsync(manifest, TestContext.Current.CancellationToken);
		var completed = ContainerManifest.Read(manifest.ManifestPath);
		Assert.True(completed.IsComplete);
		var component = Assert.Single(completed.Components);
		Assert.Equal("one", component["environment!FOO"]);
		Assert.Equal("two", component["environment!BAR"]);
		Assert.Equal("second", component["environment!STAGE"]);
		Assert.Equal("two words = value", component["environment!NOTE"]);
		Assert.Equal("manifest", component["environment!PROFILE"]);
		Assert.Null(component["environment!IGNORED"]);

		using var first = ContainerBundle.Open(archive);
		AssertEnvironment(first);

		var replay = ManifestFactory.Create(CreateContext(manifest.ManifestPath, "--output:replay"), make: true);
		using var second = ContainerBundle.Open(await builder.BuildAsync(replay, TestContext.Current.CancellationToken));
		AssertEnvironment(second);
		Assert.Equal(Assert.Single(first.Plan.Services).ConfigurationHash, Assert.Single(second.Plan.Services).ConfigurationHash);

		var planned = builder.Plan(ManifestFactory.Create(CreateContext(manifest.ManifestPath, "--output:planned"), planning: true));
		var source = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(planned), make: true)));
		Assert.Equal("${NAME}", source.Environment["LITERAL"]);
		Assert.Equal(@"C:\bin", source.Environment["PATH_TEXT"]);

		static void AssertEnvironment(ContainerBundle bundle)
		{
			using var compose = JsonDocument.Parse(File.ReadAllText(Path.Combine(bundle.Directory, "compose.yaml")));
			var environment = compose.RootElement.GetProperty("services").GetProperty("api").GetProperty("environment");
			Assert.Equal(10, environment.EnumerateObject().Count());
			Assert.Equal("one", environment.GetProperty("FOO").GetString());
			Assert.Equal("two", environment.GetProperty("BAR").GetString());
			Assert.Equal("second", environment.GetProperty("STAGE").GetString());
			Assert.Equal("two words = value", environment.GetProperty("NOTE").GetString());
			Assert.Equal("", environment.GetProperty("EMPTY").GetString());
			Assert.Equal("a=b", environment.GetProperty("TOKEN").GetString());
			Assert.Equal("$${NAME}", environment.GetProperty("LITERAL").GetString());
			Assert.Equal(@"C:\bin", environment.GetProperty("PATH_TEXT").GetString());
			Assert.Equal("\"hello\" 100%", environment.GetProperty("TITLE").GetString());
			Assert.Equal("manifest", environment.GetProperty("PROFILE").GetString());
		}
	}
}
