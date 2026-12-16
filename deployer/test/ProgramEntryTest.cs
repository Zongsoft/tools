using System.Reflection;

namespace Zongsoft.Tools.Deployer.Tests;

public sealed class ProgramEntryTest
{
	[Fact]
	public async Task Main_SpacedEqualsOption_RepeatedCallsAndCommandOverwriteTakePrecedenceAsync()
	{
		using var fixture = new DeploymentFixture();
		fixture.Write("source/file.txt", "source content");
		var manifest = fixture.Manifest("file.txt").Replace('\\', '/');
		var target = fixture.Write("target with spaces/file.txt", "original content");
		var previousDirectory = Environment.CurrentDirectory;
		var previousOverwrite = Environment.GetEnvironmentVariable("overwrite");

		try
		{
			Environment.CurrentDirectory = fixture.Root;
			Environment.SetEnvironmentVariable("overwrite", "alway");
			var output = "--output=" + Path.GetDirectoryName(target).Replace('\\', '/');

			Assert.Equal(1, await RunAsync([output, fixture.Manifest("unknown:input", "source/invalid.deploy").Replace('\\', '/')]));
			Assert.Equal(0, await RunAsync([output, "missing.deploy"]));
			Assert.Equal(0, await RunAsync(["--overwrite=never", output, manifest]));
			Assert.Equal("original content", File.ReadAllText(target));
			Assert.Equal(0, await RunAsync([output, "--overwrite=alway", manifest]));
			Assert.Equal("source content", File.ReadAllText(target));
		}
		finally
		{
			Environment.SetEnvironmentVariable("overwrite", previousOverwrite);
			Environment.CurrentDirectory = previousDirectory;
		}
	}

	[Theory]
	[InlineData("dry-run")]
	[InlineData("offline")]
	[InlineData("explain")]
	[InlineData("locked")]
	[InlineData("prune")]
	[InlineData("prerelease")]
	[InlineData("expansion")]
	[InlineData("ignoreDeploymentFile")]
	public async Task Main_InvalidSwitchFailsBeforePlanningOrWritingAsync(string name)
	{
		using var fixture = new DeploymentFixture();
		fixture.Write("source/file.txt", "replacement");
		fixture.Write("source/.env", "flag=typo\n");
		var retained = fixture.Write("target/retained.txt", "original");
		var source = Path.GetDirectoryName(fixture.Manifest("file.txt\ndelete:retained.txt")).Replace('\\', '/');

		var code = await RunAsync(["--source:" + source, "--output:../target", "--report:../report.json", "--" + name + "=${flag}"]);

		Assert.Equal(1, code);
		var plan = DeploymentPlan.Load(Path.Combine(fixture.Root, "report.json"));
		Assert.False(plan.Succeeded);
		Assert.Empty(plan.Operations);
		Assert.False(File.Exists(Path.Combine(fixture.OutputDirectory, "file.txt")));
		Assert.Equal("original", File.ReadAllText(retained));
	}

	[Fact]
	public async Task Main_BareAndResolvedSwitchesOverrideProfileAsync()
	{
		using var fixture = new DeploymentFixture();
		fixture.Write("source/file.txt", "content");
		fixture.Write("source/.env", "dry_run=false\npreview=ON\n");
		var source = Path.GetDirectoryName(fixture.Manifest("file.txt")).Replace('\\', '/');
		var output = Path.Combine(fixture.OutputDirectory, "file.txt");
		string[] arguments = ["--source:" + source, "--output:../target", "--offline"];

		Assert.Equal(0, await RunAsync([.. arguments, "--dry-run"]));
		Assert.False(File.Exists(output));
		Assert.Equal(0, await RunAsync([.. arguments, "--dry-run=${preview}"]));
		Assert.False(File.Exists(output));
		Assert.Equal(0, await RunAsync([.. arguments, "--dry-run:off"]));
		Assert.Equal("content", File.ReadAllText(output));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Main_MissingRequiredInputsFailBeforeAnyWriteOrDeleteAsync(bool dryRun)
	{
		using var fixture = new DeploymentFixture();
		fixture.Write("source/valid.txt", "replacement");
		var existing = fixture.Write("target/existing.txt", "original");
		var retained = fixture.Write("target/retained.txt", "preserved");
		var manifest = fixture.Manifest("""
			valid.txt = new/file.txt
			path:valid.txt = existing.txt
			delete:retained.txt
			path(required):missing.txt
			path(required):child.deploy
			path(required):*.plugin
			""");

		var source = Path.GetDirectoryName(manifest).Replace('\\', '/');
		var exitCode = await RunAsync([$"--source:{source}", "--output:../target", "--offline", "--NuGet_Packages:../packages", "--verbosity:quiet",
			"--overwrite:alway", $"--dry-run:{dryRun}", "--report:../result.json", "--lockFile:../lock.json"]);

		Assert.Equal(1, exitCode);
		var plan = DeploymentPlan.Load(Path.Combine(fixture.Root, "result.json"));
		Assert.False(plan.Succeeded);
		Assert.Equal(["Copy", "Copy", "Delete"], plan.Operations.Select(operation => operation.Kind));
		Assert.All(plan.Operations, operation => Assert.Equal("Planned", operation.Status));
		Assert.Equal(3, plan.Diagnostics.Count);
		Assert.All(plan.Diagnostics, (message, index) => Assert.StartsWith($"{manifest}:{index + 4}", message));
		Assert.Contains("missing.txt", plan.Diagnostics[0]);
		Assert.Contains("child.deploy", plan.Diagnostics[1]);
		Assert.Contains("*.plugin", plan.Diagnostics[2]);
		Assert.False(Directory.Exists(Path.Combine(fixture.OutputDirectory, "new")));
		Assert.Equal("original", File.ReadAllText(existing));
		Assert.Equal("preserved", File.ReadAllText(retained));
		Assert.False(File.Exists(Path.Combine(fixture.Root, "lock.json")));
	}

	[Theory]
	[InlineData(null, ".deploy")]
	[InlineData("absent.deploy", "absent.deploy")]
	[InlineData("sub", "sub/.deploy")]
	public async Task Main_MissingEntryManifestRemainsOptionalAsync(string argument, string missing)
	{
		using var fixture = new DeploymentFixture();
		fixture.Write("source/sub/unrelated.txt", "data");
		var source = Path.Combine(fixture.Root, "source");
		string[] arguments = [$"--source:{source.Replace('\\', '/')}", "--output:../new-target", "--offline",
			"--NuGet_Packages:../packages", "--report:../result.json"];

		var exitCode = await RunAsync(argument == null ? arguments : [.. arguments, argument]);

		Assert.Equal(0, exitCode);
		var plan = DeploymentPlan.Load(Path.Combine(fixture.Root, "result.json"));
		Assert.True(plan.Succeeded);
		Assert.Empty(plan.Operations);
		Assert.Contains(Path.GetFullPath(missing, source), Assert.Single(plan.Diagnostics));
		Assert.False(Directory.Exists(Path.Combine(fixture.Root, "new-target")));
	}

	private static Task<int> RunAsync(string[] arguments)
	{
		var type = typeof(Deployer).Assembly.GetType("Zongsoft.Tools.Deployer.Program", true);
		var main = type.GetMethod("Main", BindingFlags.Public | BindingFlags.Static);
		return Assert.IsType<Task<int>>(main.Invoke(null, [arguments]));
	}
}
