using System.Globalization;

using Zongsoft.Text.Templating;

namespace Zongsoft.Tools.Deployer.Tests;

public class DeploymentTest
{
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Deploy_EmptyResolverPrefixCopiesExistingRelativeAndAbsoluteSourceAsync(bool absoluteSource)
	{
		using var fixture = new DeploymentFixture();
		fixture.Write("source/ordinary.txt", "ordinary source");
		var source = fixture.Write("source/default.txt", "default resolver source");
		var argument = absoluteSource ? source.Replace('\\', '/') : "default.txt";
		var deployer = fixture.CreateDeployer();

		var result = await deployer.DeployAsync((fixture.Manifest($"ordinary.txt\n:{argument}")).Replace('\\', '/'), (fixture.OutputDirectory).Replace('\\', '/'), TestContext.Current.CancellationToken);

		Assert.Equal(0, result.Failures);
		Assert.Equal(2, result.Successes);
		Assert.Equal(0, result.Skipped);
		Assert.True(deployer.Plan.Succeeded);
		Assert.Equal("ordinary source", File.ReadAllText(Path.Combine(fixture.OutputDirectory, "ordinary.txt")));
		Assert.Equal("default resolver source", File.ReadAllText(Path.Combine(fixture.OutputDirectory, "default.txt")));
		Assert.Equal(2, Directory.GetFiles(fixture.OutputDirectory).Length);
		Assert.Empty(deployer.Plan.Diagnostics);
	}

	[Theory]
	[InlineData("", false, false)]
	[InlineData("path:", false, false)]
	[InlineData("PATH:", false, false)]
	[InlineData("path:", true, false)]
	[InlineData("PATH:", true, false)]
	[InlineData("", false, true)]
	[InlineData("", true, true)]
	[InlineData("path:", true, true)]
	[InlineData("path(required):", true, false)]
	[InlineData("PATH(REQUIRED):", true, true)]
	[InlineData("PATH:", false, true)]
	public async Task Deploy_PathResolverSyntaxCopiesRelativeAbsoluteAndExpandedSourceAsync(string prefix, bool absoluteSource, bool expandVariable)
	{
		using var fixture = new DeploymentFixture();
		var source = fixture.Write("source/file.txt", "path resolver content");
		var argument = absoluteSource ? source.Replace('\\', '/') : "file.txt";

		if(expandVariable)
		{
			fixture.Variables["Input"] = (argument).Replace('\\', '/');
			argument = "${Input}";
		}

		var deployer = fixture.CreateDeployer();
		var result = await deployer.DeployAsync((fixture.Manifest(prefix + argument)).Replace('\\', '/'), (fixture.OutputDirectory).Replace('\\', '/'), TestContext.Current.CancellationToken);

		Assert.Equal(0, result.Failures);
		Assert.Equal(1, result.Successes);
		Assert.Equal(0, result.Skipped);
		Assert.Equal("path resolver content", File.ReadAllText(Path.Combine(fixture.OutputDirectory, "file.txt")));
		Assert.Equal(source, Assert.Single(deployer.Plan.Operations).Source);
		Assert.Empty(deployer.Plan.Diagnostics);
	}

	[Theory]
	[InlineData("en", "Warning: file not found; skipped: ")]
	[InlineData("zh-Hans", "警告：文件不存在，已跳过：")]
	public async Task Deploy_MissingManifestUsesLocalizedTemplateAndPathAsync(string culture, string expectedPrefix)
	{
		var originalCulture = CultureInfo.CurrentCulture;
		var originalUICulture = CultureInfo.CurrentUICulture;

		try
		{
			CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
			CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
			using var fixture = new DeploymentFixture();
			var manifest = Path.Combine(fixture.Root, "missing-localization.deploy");
			var deployer = fixture.CreateDeployer();

			var result = await deployer.DeployAsync((manifest).Replace('\\', '/'), (fixture.OutputDirectory).Replace('\\', '/'), TestContext.Current.CancellationToken);

			Assert.Equal(0, result.Failures);
			Assert.Equal(0, result.Successes);
			Assert.Equal(1, result.Skipped);
			Assert.True(deployer.Plan.Succeeded);
			Assert.Equal(expectedPrefix + manifest, Assert.Single(deployer.Plan.Diagnostics));
			Assert.Equal(expectedPrefix + manifest + Environment.NewLine, fixture.Log.ToString());
			Assert.Empty(Directory.GetFiles(fixture.OutputDirectory));
		}
		finally
		{
			CultureInfo.CurrentCulture = originalCulture;
			CultureInfo.CurrentUICulture = originalUICulture;
		}
	}

	[Fact]
	public async Task Deploy_ImportCycleFailsWithoutWritingAsync()
	{
		using var fixture = new DeploymentFixture();
		var manifest = fixture.Manifest("#@import child.deploy\nfile.txt");
		fixture.Manifest("#@import .deploy", "source/child.deploy");
		fixture.Write("source/file.txt", "source");
		using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
		cancellation.CancelAfter(TimeSpan.FromSeconds(10));
		var result = await fixture.CreateDeployer().DeployAsync((manifest).Replace('\\', '/'), (fixture.OutputDirectory).Replace('\\', '/'), cancellation.Token);
		Assert.True(result.Failures > 0);
		Assert.Equal(0, result.Successes);
		Assert.Empty(Directory.GetFiles(fixture.OutputDirectory));
		Assert.Contains("child.deploy", fixture.Log.ToString());
	}

	[Fact]
	public async Task Deploy_ImportMergesEntriesAndKeepsOptionalMissingImportAsync()
	{
		using var fixture = new DeploymentFixture();
		fixture.Write("source/imported.txt", "imported source");
		fixture.Write("source/local.txt", "local source");
		fixture.Manifest("[plugins]\nimported.txt", "source/child.deploy");
		var manifest = fixture.Manifest("#@import child.deploy\n#@import missing.deploy\n[plugins]\nlocal.txt");
		var result = await fixture.CreateDeployer().DeployAsync((manifest).Replace('\\', '/'), (fixture.OutputDirectory).Replace('\\', '/'), TestContext.Current.CancellationToken);
		Assert.Equal(0, result.Failures);
		Assert.Equal(2, result.Successes);
		Assert.Equal("imported source", File.ReadAllText(Path.Combine(fixture.OutputDirectory, "plugins", "imported.txt")));
		Assert.Equal("local source", File.ReadAllText(Path.Combine(fixture.OutputDirectory, "plugins", "local.txt")));
	}

	[Fact]
	public async Task Deploy_DryRunPlansCopyAndDeleteWithoutChangingTargetAsync()
	{
		using var fixture = new DeploymentFixture();
		fixture.Write("source/file.txt", "new content");
		fixture.Write("target/obsolete.txt", "original content");
		fixture.Variables["dry_run"] = "true";
		var deployer = fixture.CreateDeployer();
		var result = await deployer.DeployAsync((fixture.Manifest("file.txt\ndelete:obsolete.txt")).Replace('\\', '/'), (fixture.OutputDirectory).Replace('\\', '/'), TestContext.Current.CancellationToken);
		Assert.Equal(0, result.Failures);
		Assert.Equal(0, result.Successes);
		Assert.Equal(0, result.Deleted);
		Assert.False(File.Exists(Path.Combine(fixture.OutputDirectory, "file.txt")));
		Assert.Equal("original content", File.ReadAllText(Path.Combine(fixture.OutputDirectory, "obsolete.txt")));
		Assert.Equal(2, deployer.Plan.Operations.Count);
		Assert.Contains(deployer.Plan.Operations, operation => operation.Output == Path.Combine(fixture.OutputDirectory, "file.txt"));
		Assert.Contains(deployer.Plan.Operations, operation => operation.Output == Path.Combine(fixture.OutputDirectory, "obsolete.txt"));
	}

	[Fact]
	public async Task Deploy_LaterInvalidEntryPreventsEarlierCopyAsync()
	{
		using var fixture = new DeploymentFixture();
		fixture.Write("source/file.txt", "source");
		var result = await fixture.CreateDeployer().DeployAsync((fixture.Manifest("file.txt\nunknown:missing")).Replace('\\', '/'), (fixture.OutputDirectory).Replace('\\', '/'), TestContext.Current.CancellationToken);
		Assert.True(result.Failures > 0);
		Assert.Equal(0, result.Successes);
		Assert.Empty(Directory.GetFiles(fixture.OutputDirectory));
	}

	[Fact]
	public void CreateEvaluator_LoadsConfigurationFromOutputAndOptionsWin()
	{
		using var fixture = new DeploymentFixture();
		fixture.Write("source/appsettings.json", "{\"ApplicationName\":\"WrongApplication\"}");
		fixture.Write("target/appsettings.json", """
			{"ApplicationName":"TargetApplication","Database":{"Name":"database","Users":["first","second"],"Groups":["admin"]},"Items":[{"Name":"nested"}]}
			""");
		var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
		{
			["output"] = fixture.OutputDirectory.Replace('\\', '/'),
			["DATABASE_NAME"] = "option-database",
		};
		var variables = Deployer.CreateEvaluator(options, Path.Combine(fixture.Root, "source"));
		Assert.Equal("TargetApplication", variables.Evaluate("${application}"));
		Assert.Equal("option-database", variables.Evaluate("${Database_Name}"));
		Assert.Equal("first", variables.Evaluate("${Database_Users_0}"));
		Assert.Equal("second", variables.Evaluate("${Database_Users_1}"));
		Assert.Equal("admin", variables.Evaluate("${Database_Groups_0}"));
		Assert.Equal("nested", variables.Evaluate("${Items_0_Name}"));
		Assert.Equal("option-database-admin-nested", variables.Evaluate("${database_name}-${Database_Groups_0}-${Items_0_Name}"));
		using var exclusive = File.Open(Path.Combine(fixture.OutputDirectory, "appsettings.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
		Assert.True(exclusive.CanWrite);
	}

	[Fact]
	public void CreateEvaluator_OutputForwardMultiHop_UsesTargetAppSettings()
	{
		using var fixture = new DeploymentFixture();
		fixture.Write("source/appsettings.json", "{\"ApplicationName\":\"WrongApplication\"}");
		fixture.Write("target/appsettings.json", "{\"ApplicationName\":\"TargetApplication\",\"Nested\":\"${tool_label}\"}");
		var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
		{
			["output"] = "${tool_root}/${tool_stage}",
			["tool_root"] = "${tool_workspace}",
			["tool_stage"] = "target",
			["tool_workspace"] = fixture.Root.Replace('\\', '/'),
			["tool_label"] = "${application}-${tool_stage}",
		};

		var variables = Deployer.CreateEvaluator(options, Path.Combine(fixture.Root, "source"));

		Assert.Equal(fixture.OutputDirectory, Path.GetFullPath(variables.Evaluate("${output}")));
		Assert.Equal("TargetApplication", variables.Evaluate("${application}"));
		Assert.Equal("TargetApplication-target", variables.Evaluate("${Nested}"));
		Assert.Equal("TargetApplication-target", variables.Evaluate("${Nested}"));
	}

	[Fact]
	public void CreateEvaluator_NestedValuesResolveLazilyAndTrackMutations()
	{
		using var fixture = new DeploymentFixture();
		var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
		{
			["output"] = fixture.OutputDirectory.Replace('\\', '/'),
			["tool_value"] = "${tool_middle}/${tool_suffix}",
			["tool_middle"] = "${tool_leaf}",
			["tool_leaf"] = "first",
			["tool_suffix"] = "ready",
			["tool_unused"] = "${tool_missing}",
			["tool_cycle"] = "${tool_cycle}",
		};

		var variables = Deployer.CreateEvaluator(options, fixture.Root);

		Assert.Equal("first/ready", variables.Evaluate("${tool_value}"));
		((global::Zongsoft.Common.Variables)variables.Providers[0])["tool_leaf"] = "second";
		Assert.Equal("second/ready", variables.Evaluate("${tool_value}"));
		Assert.Equal("MissingVariable", Assert.Throws<TemplateEvaluationException>(() => variables.Evaluate("${tool_unused}")).Code);
		Assert.Equal("DepthExceeded", Assert.Throws<TemplateEvaluationException>(() => variables.Evaluate("${tool_cycle}")).Code);
	}

	[Fact]
	public async Task Deploy_DetailLogPreservesDiagnosticTextInWriterPlanAndReportAsync()
	{
		using var fixture = new DeploymentFixture();
		fixture.Variables["verbosity"] = "detail";
		var report = Path.Combine(fixture.Root, "warning-report.json");
		fixture.Variables["report"] = (report).Replace('\\', '/');
		var manifest = Path.Combine(fixture.Root, "token=synthetic-token", "password=synthetic-password", "missing.deploy");
		var deployer = fixture.CreateDeployer();

		var result = await deployer.DeployAsync((manifest).Replace('\\', '/'), (fixture.OutputDirectory).Replace('\\', '/'), TestContext.Current.CancellationToken);

		Assert.Equal(0, result.Failures);
		Assert.Equal(0, result.Successes);
		Assert.Equal(1, result.Skipped);
		var diagnostic = Assert.Single(deployer.Plan.Diagnostics);
		Assert.Contains(manifest, diagnostic, StringComparison.Ordinal);
		Assert.Equal(diagnostic + Environment.NewLine, fixture.Log.ToString());
		var saved = DeploymentPlan.Load(report);
		Assert.True(saved.Succeeded);
		Assert.Equal([diagnostic], saved.Diagnostics);
		Assert.DoesNotContain("\u001b", fixture.Log.ToString(), StringComparison.Ordinal);
		Assert.Empty(Directory.GetFiles(fixture.OutputDirectory));
	}

	[Fact]
	public async Task Deploy_DetailLogPreservesSyntheticSourcePathAsync()
	{
		using var fixture = new DeploymentFixture();
		fixture.Variables["verbosity"] = "detail";
		var source = fixture.Write("source/token=synthetic-token/file.txt", "synthetic log fixture");
		var manifest = fixture.Manifest("file.txt", "source/token=synthetic-token/.deploy");
		var deployer = fixture.CreateDeployer();

		var result = await deployer.DeployAsync((manifest).Replace('\\', '/'), (fixture.OutputDirectory).Replace('\\', '/'), TestContext.Current.CancellationToken);

		Assert.Equal(0, result.Failures);
		Assert.Equal(1, result.Successes);
		Assert.Contains(source, fixture.Log.ToString(), StringComparison.Ordinal);
		Assert.Equal(source, Assert.Single(deployer.Plan.Operations).Source);
		Assert.Equal("synthetic log fixture", File.ReadAllText(Path.Combine(fixture.OutputDirectory, "file.txt")));
		Assert.Empty(deployer.Plan.Diagnostics);
	}

	[Theory]
	[InlineData(null, -1, "target", 0, 1)]
	[InlineData("newest", -1, "target", 0, 1)]
	[InlineData("newest", 0, "source", 1, 0)]
	[InlineData("newest", 1, "source", 1, 0)]
	[InlineData("never", 1, "target", 0, 1)]
	[InlineData("alway", -1, "source", 1, 0)]
	public async Task Deploy_OverwritePolicyPreservesOrReplacesContentAsync(string overwrite, int offset, string expected, int copies, int skipped)
	{
		using var fixture = new DeploymentFixture();
		var source = fixture.Write("source/file.txt", "source");
		var target = fixture.Write("target/file.txt", "target");
		var timestamp = new DateTime(2025, 1, 1, 12, 0, 0, DateTimeKind.Utc);
		File.SetLastWriteTimeUtc(source, timestamp.AddHours(offset));
		File.SetLastWriteTimeUtc(target, timestamp);

		if(overwrite != null)
			fixture.Variables["overwrite"] = overwrite;
		var result = await fixture.CreateDeployer().DeployAsync((fixture.Manifest("file.txt")).Replace('\\', '/'), (fixture.OutputDirectory).Replace('\\', '/'), TestContext.Current.CancellationToken);
		Assert.Equal(expected, File.ReadAllText(target));
		Assert.Equal(copies, result.Successes);
		Assert.Equal(skipped, result.Skipped);
		Assert.Equal(0, result.Failures);
	}

	[Fact]
	public async Task Deploy_InvalidOverwriteFailsAsync()
	{
		using var fixture = new DeploymentFixture();
		fixture.Write("source/file.txt", "source");
		fixture.Write("target/file.txt", "target");
		fixture.Variables["overwrite"] = "typo";
		var result = await fixture.CreateDeployer().DeployAsync((fixture.Manifest("file.txt")).Replace('\\', '/'), (fixture.OutputDirectory).Replace('\\', '/'), TestContext.Current.CancellationToken);
		Assert.True(result.Failures > 0);
		Assert.Equal("target", File.ReadAllText(Path.Combine(fixture.OutputDirectory, "file.txt")));
	}

	[Theory]
	[InlineData("<x>", false, false)]
	[InlineData("<x>", true, true)]
	[InlineData("<!x>", false, true)]
	[InlineData("<!x>", true, false)]
	[InlineData("<application & x>", false, false)]
	[InlineData("<application & x>", true, true)]
	[InlineData("<preview:a,b & x>", true, true)]
	public async Task Deploy_FilterOnlyOutputAndSingleCharacterConditionAsync(string condition, bool hasX, bool copies)
	{
		using var fixture = new DeploymentFixture();
		fixture.Write("source/file.txt", "filtered source");
		fixture.Variables["application"] = "Business";
		fixture.Variables["preview"] = "B";

		if(hasX)
			fixture.Variables["x"] = "";
		var result = await fixture.CreateDeployer().DeployAsync((fixture.Manifest($"file.txt = {condition}")).Replace('\\', '/'), (fixture.OutputDirectory).Replace('\\', '/'), TestContext.Current.CancellationToken);
		Assert.Equal(0, result.Failures);
		Assert.Equal(copies ? 1 : 0, result.Successes);
		Assert.Equal(copies, File.Exists(Path.Combine(fixture.OutputDirectory, "file.txt")));
		Assert.Equal(copies ? ["file.txt"] : [], Directory.GetFiles(fixture.OutputDirectory).Select(Path.GetFileName).ToArray());
	}

	[Theory]
	[InlineData("<>")]
	[InlineData("<application")]
	[InlineData("<application &>")]
	public async Task Deploy_InvalidFilterFailsAsync(string condition)
	{
		using var fixture = new DeploymentFixture();
		fixture.Write("source/file.txt", "source");
		var result = await fixture.CreateDeployer().DeployAsync((fixture.Manifest($"file.txt = {condition}")).Replace('\\', '/'), (fixture.OutputDirectory).Replace('\\', '/'), TestContext.Current.CancellationToken);
		Assert.True(result.Failures > 0);
		Assert.Empty(Directory.GetFiles(fixture.OutputDirectory));
	}

	[Theory]
	[InlineData("unknown:input", "unknown")]
	public async Task Deploy_UnknownResolverCountsFailureAsync(string entry, string diagnostic)
	{
		using var fixture = new DeploymentFixture();
		var result = await fixture.CreateDeployer().DeployAsync((fixture.Manifest(entry)).Replace('\\', '/'), (fixture.OutputDirectory).Replace('\\', '/'), TestContext.Current.CancellationToken);
		Assert.Equal(1, result.Failures);
		Assert.Equal(0, result.Successes);
		Assert.Empty(Directory.GetFiles(fixture.OutputDirectory));
		Assert.Contains(diagnostic, fixture.Log.ToString(), StringComparison.OrdinalIgnoreCase);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Deploy_MissingManifestsDoNotPreventRemainingManifestsAsync(bool dryRun)
	{
		using var fixture = new DeploymentFixture();
		fixture.Variables["dry_run"] = dryRun.ToString();
		fixture.Write("source/file.txt", "required content");
		var emptyDirectory = Path.Combine(fixture.Root, "empty");
		Directory.CreateDirectory(emptyDirectory);
		var missing = Path.Combine(fixture.Root, "absent.deploy");
		var deployer = fixture.CreateDeployer();

		var result = await deployer.DeployManyAsync([missing.Replace('\\', '/'), fixture.Manifest("file.txt").Replace('\\', '/'), emptyDirectory.Replace('\\', '/')], (fixture.OutputDirectory).Replace('\\', '/'), TestContext.Current.CancellationToken);

		Assert.Equal(0, result.Failures);
		Assert.Equal(dryRun ? 0 : 1, result.Successes);
		Assert.Equal(2, result.Skipped);
		Assert.True(deployer.Plan.Succeeded);
		Assert.Single(deployer.Plan.Manifests);
		Assert.Single(deployer.Plan.Operations);
		Assert.Equal(2, deployer.Plan.Diagnostics.Count);
		Assert.Contains(missing, fixture.Log.ToString(), StringComparison.Ordinal);
		Assert.Contains(Path.Combine(emptyDirectory, ".deploy"), fixture.Log.ToString(), StringComparison.Ordinal);
		Assert.Equal(!dryRun, File.Exists(Path.Combine(fixture.OutputDirectory, "file.txt")));
	}

	[Theory]
	[InlineData("missing.txt")]
	[InlineData("missing/directory/file.txt")]
	[InlineData("optional.deploy")]
	public async Task Deploy_MissingSourceWarnsAndContinuesAsync(string missing)
	{
		using var fixture = new DeploymentFixture();
		fixture.Write("source/before.txt", "before");
		fixture.Write("source/after.txt", "after");
		fixture.Write("target/retained.txt", "preserved");
		var report = Path.Combine(fixture.Root, "result.json");
		fixture.Variables["report"] = (report).Replace('\\', '/');
		var deployer = fixture.CreateDeployer();

		var result = await deployer.DeployAsync((fixture.Manifest($"before.txt\n{missing} = retained.txt\nafter.txt")).Replace('\\', '/'), (fixture.OutputDirectory).Replace('\\', '/'), TestContext.Current.CancellationToken);

		Assert.Equal(0, result.Failures);
		Assert.Equal(2, result.Successes);
		Assert.Equal(1, result.Skipped);
		Assert.Equal("before", File.ReadAllText(Path.Combine(fixture.OutputDirectory, "before.txt")));
		Assert.Equal("after", File.ReadAllText(Path.Combine(fixture.OutputDirectory, "after.txt")));
		Assert.Equal("preserved", File.ReadAllText(Path.Combine(fixture.OutputDirectory, "retained.txt")));
		var plan = DeploymentPlan.Load(report);
		Assert.True(plan.Succeeded);
		Assert.Equal(2, plan.Operations.Count);
		Assert.Contains(Path.GetFullPath(Path.Combine(fixture.Root, "source", missing)), Assert.Single(plan.Diagnostics), StringComparison.Ordinal);
		Assert.Contains(plan.Diagnostics[0], fixture.Log.ToString(), StringComparison.Ordinal);
	}

	[Fact]
	public async Task Deploy_RequiredPathsHonorFiltersAndAllowOptionalInputsInNestedManifestAsync()
	{
		using var fixture = new DeploymentFixture();
		fixture.Variables["files:input"] = "input.txt";
		fixture.Write("source/input.txt", "data");
		fixture.Write("source/parts/a/item.txt", "first");
		fixture.Write("source/parts/b/other.txt", "other");
		fixture.Manifest("optional.txt\npath:optional.deploy\n*.missing\npath(required):child.txt", "source/sub/child.deploy");
		fixture.Write("source/sub/child.txt", "nested");
		var manifest = fixture.Manifest("""
			PaTh( ReQuIrEd ):${files:input} = renamed.txt <framework:net10.0>
			path(required):${undefined} <framework:net11.0>
			path(required):absent.txt = never.txt <framework:net11.0>
			path(required):parts/?/item.txt
			[plugins]
			path(required):sub/child.deploy
			""");
		var deployer = fixture.CreateDeployer();

		var result = await deployer.DeployAsync(manifest.Replace('\\', '/'), fixture.OutputDirectory.Replace('\\', '/'), TestContext.Current.CancellationToken);

		Assert.True(deployer.Plan.Succeeded, fixture.Log.ToString());
		Assert.Equal(0, result.Failures);
		Assert.Equal(3, result.Successes);
		Assert.Equal(4, result.Skipped);
		Assert.Equal(2, deployer.Plan.Manifests.Count);
		Assert.Equal(2, deployer.Plan.Diagnostics.Count);
		Assert.Equal("data", File.ReadAllText(Path.Combine(fixture.OutputDirectory, "renamed.txt")));
		Assert.Equal("first", File.ReadAllText(Path.Combine(fixture.OutputDirectory, "a", "item.txt")));
		Assert.Equal("nested", File.ReadAllText(Path.Combine(fixture.OutputDirectory, "plugins", "child.txt")));
	}

	[Theory]
	[InlineData("missing.txt")]
	[InlineData("missing.deploy")]
	[InlineData("missing/**/file.txt")]
	[InlineData("parts/*/missing.txt")]
	[InlineData("parts/**/*.plugin")]
	[InlineData("excluded/*")]
	[InlineData("empty/")]
	[InlineData("")]
	public async Task Deploy_RequiredPathWithoutUsableMatchFailsOnceAsync(string pattern)
	{
		using var fixture = new DeploymentFixture();
		fixture.Write("source/parts/a/valid.txt", "data");
		fixture.Write("source/parts/b/item.txt", "data");
		fixture.Write("source/excluded/.env", "value=private");
		fixture.Write("source/excluded/_._", "");
		Directory.CreateDirectory(Path.Combine(fixture.Root, "source", "empty"));
		var child = fixture.Manifest($"path(required):{pattern}", "source/child.deploy");
		var manifest = fixture.Manifest("parts/a/valid.txt\nchild.deploy");
		var deployer = fixture.CreateDeployer();

		var result = await deployer.DeployAsync(manifest.Replace('\\', '/'), fixture.OutputDirectory.Replace('\\', '/'), TestContext.Current.CancellationToken);

		Assert.Equal(1, result.Failures);
		Assert.Equal(0, result.Skipped);
		Assert.Equal(0, result.Successes);
		Assert.False(deployer.Plan.Succeeded);
		var diagnostic = Assert.Single(deployer.Plan.Diagnostics);
		Assert.StartsWith(child + ":1", diagnostic);
		Assert.Contains(pattern.Length == 0 ? "required" : pattern, diagnostic.Replace('\\', '/'));
		Assert.Contains(diagnostic, fixture.Log.ToString());
		Assert.Empty(Directory.GetFileSystemEntries(fixture.OutputDirectory));
	}

	[Theory]
	[InlineData("en", "No file matches the required input: ")]
	[InlineData("zh-Hans", "必需输入未匹配到文件：")]
	public async Task Deploy_MissingRequiredChildManifestUsesLocalizedDiagnosticAsync(string culture, string expected)
	{
		using var fixture = new DeploymentFixture();
		fixture.Write("source/valid.txt", "data");
		fixture.Write("source/sub/unrelated.txt", "data");
		fixture.Manifest("", "source/empty.deploy");
		var manifest = fixture.Manifest("path(required):*.txt\npath(required):empty.deploy\npath(required):sub/.deploy");
		fixture.Variables["source"] = Path.GetDirectoryName(manifest).Replace('\\', '/');
		var deployer = fixture.CreateDeployer();
		var original = CultureInfo.CurrentUICulture;

		try
		{
			CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
			var result = await deployer.DeployAsync(".deploy", fixture.OutputDirectory.Replace('\\', '/'), TestContext.Current.CancellationToken);

			Assert.Equal(1, result.Failures);
			Assert.Equal(0, result.Skipped);
			Assert.Equal(2, deployer.Plan.Manifests.Count);
			Assert.Single(deployer.Plan.Operations);
			Assert.EndsWith(expected + Path.Combine(fixture.Root, "source", "sub", ".deploy"), Assert.Single(deployer.Plan.Diagnostics));
			Assert.Contains(deployer.Plan.Diagnostics[0], fixture.Log.ToString());
			Assert.Empty(Directory.GetFileSystemEntries(fixture.OutputDirectory));
		}
		finally
		{
			CultureInfo.CurrentUICulture = original;
		}
	}

	[Theory]
	[InlineData("path(requird):file.txt", "requird")]
	[InlineData("path(required,unknown):file.txt", "unknown")]
	[InlineData("path():file.txt", "path()")]
	[InlineData("path(required,):file.txt", "path(required,)")]
	[InlineData("path(required:file.txt", "path(required")]
	[InlineData("path((required)):file.txt", "path((required))")]
	[InlineData("path(required=true):file.txt", "path(required")]
	[InlineData("template(required):*.template", "required")]
	[InlineData("nuget(required):Missing.Package", "required")]
	[InlineData("delete(required):retained.txt", "required")]
	[InlineData("remove(required):retained.txt", "required")]
	[InlineData("required:file.txt", "required")]
	public async Task Deploy_InvalidResolverOptionsFailBeforeExecutionAsync(string entry, string expected)
	{
		using var fixture = new DeploymentFixture();
		fixture.Write("source/file.txt", "replacement");
		var retained = fixture.Write("target/retained.txt", "original");
		var manifest = fixture.Manifest($"file.txt\n{entry}");
		var deployer = fixture.CreateDeployer();

		var result = await deployer.DeployAsync(manifest.Replace('\\', '/'), fixture.OutputDirectory.Replace('\\', '/'), TestContext.Current.CancellationToken);

		Assert.Equal(1, result.Failures);
		Assert.False(deployer.Plan.Succeeded);
		var message = Assert.Single(deployer.Plan.Diagnostics);
		Assert.StartsWith(manifest + ":2", message);
		Assert.Contains(expected, message);
		Assert.Contains(message, fixture.Log.ToString());
		Assert.Equal("original", File.ReadAllText(retained));
		Assert.False(File.Exists(Path.Combine(fixture.OutputDirectory, "file.txt")));
	}

	[Fact]
	public async Task Deploy_PackageManifestMissingOptionalSourceContinuesAsync()
	{
		using var fixture = new DeploymentFixture();
		fixture.Package("Optional.Assets");
		fixture.Manifest("artifacts/optional.option\nlib/${Framework}/Optional.Assets.dll", "packages/optional.assets/1.0.0/.deploy");
		var deployer = fixture.CreateDeployer();

		var result = await deployer.DeployAsync((fixture.Manifest("nuget:Optional.Assets@1.0.0")).Replace('\\', '/'), (fixture.OutputDirectory).Replace('\\', '/'), TestContext.Current.CancellationToken);

		Assert.Equal(0, result.Failures);
		Assert.Equal(1, result.Successes);
		Assert.Equal(1, result.Skipped);
		Assert.True(deployer.Plan.Succeeded);
		Assert.Equal("Optional.Assets@1.0.0", File.ReadAllText(Path.Combine(fixture.OutputDirectory, "Optional.Assets.dll")));
		Assert.Contains("optional.option", Assert.Single(deployer.Plan.Diagnostics), StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("delete:../outside.txt")]
	[InlineData("file.txt = ../outside.txt")]
	public async Task Deploy_TargetEscapeDoesNotWriteOrDeleteAsync(string entry)
	{
		using var fixture = new DeploymentFixture();
		fixture.Write("source/file.txt", "source");
		var outside = fixture.Write("outside.txt", "untouched");
		var result = await fixture.CreateDeployer().DeployAsync((fixture.Manifest(entry)).Replace('\\', '/'), (fixture.OutputDirectory).Replace('\\', '/'), TestContext.Current.CancellationToken);
		Assert.Equal("untouched", File.ReadAllText(outside));
		Assert.True(result.Failures > 0);
		Assert.Equal(0, result.Successes);
	}

	[Fact]
	public async Task Deploy_SectionEscapeDoesNotCreateDirectoryAsync()
	{
		using var fixture = new DeploymentFixture();
		fixture.Write("source/file.txt", "source");
		var result = await fixture.CreateDeployer().DeployAsync((fixture.Manifest("[../outside]\nfile.txt")).Replace('\\', '/'), (fixture.OutputDirectory).Replace('\\', '/'), TestContext.Current.CancellationToken);
		Assert.True(result.Failures > 0);
		Assert.False(Directory.Exists(Path.Combine(fixture.Root, "outside")));
	}

	[Fact]
	public async Task Deploy_CopyThenDeleteCountsDeletionAsync()
	{
		using var fixture = new DeploymentFixture();
		fixture.Write("source/file.txt", "source");
		var result = await fixture.CreateDeployer().DeployAsync((fixture.Manifest("file.txt\ndelete:file.txt")).Replace('\\', '/'), (fixture.OutputDirectory).Replace('\\', '/'), TestContext.Current.CancellationToken);
		Assert.Equal(1, result.Successes);
		Assert.Equal(1, result.Deleted);
		Assert.Equal(0, result.Failures);
		Assert.False(File.Exists(Path.Combine(fixture.OutputDirectory, "file.txt")));
	}

	[Fact]
	public async Task Deploy_RecursiveManifestFailsAsync()
	{
		using var fixture = new DeploymentFixture();
		var manifest = fixture.Manifest("second.deploy");
		fixture.Manifest("[deeper]\n.deploy", "source/second.deploy");
		using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		var result = await fixture.CreateDeployer().DeployAsync((manifest).Replace('\\', '/'), (fixture.OutputDirectory).Replace('\\', '/'), cancellation.Token);
		Assert.True(result.Failures > 0);
		Assert.Equal(0, result.Successes);
		Assert.Contains(".deploy", fixture.Log.ToString());
		Assert.Contains("second.deploy", fixture.Log.ToString());
	}

	[Fact]
	public async Task Deploy_RepeatedManifestToDifferentTargetsSucceedsAsync()
	{
		using var fixture = new DeploymentFixture();
		fixture.Write("source/file.txt", "shared");
		fixture.Manifest("file.txt", "source/child.deploy");
		var result = await fixture.CreateDeployer().DeployAsync((fixture.Manifest("[first]\nchild.deploy\n[second]\nchild.deploy")).Replace('\\', '/'), (fixture.OutputDirectory).Replace('\\', '/'), TestContext.Current.CancellationToken);
		Assert.Equal(0, result.Failures);
		Assert.Equal(2, result.Successes);
		Assert.Equal("shared", File.ReadAllText(Path.Combine(fixture.OutputDirectory, "first", "file.txt")));
		Assert.Equal("shared", File.ReadAllText(Path.Combine(fixture.OutputDirectory, "second", "file.txt")));
	}

	[Fact]
	public async Task Deploy_CancellationDoesNotCopyAsync()
	{
		using var fixture = new DeploymentFixture();
		fixture.Write("source/file.txt", "source");
		using var cancellation = new CancellationTokenSource();
		cancellation.Cancel();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.CreateDeployer().DeployAsync((fixture.Manifest("file.txt")).Replace('\\', '/'), (fixture.OutputDirectory).Replace('\\', '/'), cancellation.Token));
		Assert.Empty(Directory.GetFiles(fixture.OutputDirectory));
	}
}
