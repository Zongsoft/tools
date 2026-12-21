using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class ContainerBundleBuilderTest
{
	[Theory]
	[InlineData("podman", "python", "python -u main.py --port 8080", "main.py", "debian@13")]
	[InlineData("docker", "py@3", "python3 -m uvicorn server:app --port 8080", "uvicorn", "rocky@9")]
	[InlineData("podman", "python3@3.13", "/opt/python/bin/python3.13 worker.pyz", "worker.pyz", "rocky@9")]
	public async Task PythonEnvironmentsAreIsolatedAndReplayedAsync(string engine, string runtime, string entry, string target, string upstream)
	{
		var manifest = this.CreateRuntimeApplication(engine, runtime, entry);
		var component = manifest.Components[0];
		component["upstream"] = upstream;
		component["environment!PYTHONUNBUFFERED"] = "0";
		component["environment!PYTHONPATH"] = "/opt/application/vendor";
		var source = ApplicationPlanner.Create(component, manifest);
		var plan = RuntimeResolver.Resolve(source, manifest, null);
		var runner = new BuildRunner
		{
			Probe = _ => new(0, $"Python {plan.Release.Version}\n", ""),
			PythonCheck = new(0, "", ""),
		};
		var archive = await this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken);
		var recipe = Assert.Single(runner.RuntimeRecipes);

		Assert.Contains(plan.Release.Url, recipe);
		Assert.Contains(plan.Release.Hash, recipe);
		Assert.Contains("sha256sum -c", recipe);
		Assert.Contains("ENV PYTHONDONTWRITEBYTECODE=\"1\"", recipe);
		Assert.Contains("ENV PYTHONUNBUFFERED=\"1\"", recipe);
		Assert.DoesNotContain("/usr/bin/python", recipe);
		Assert.DoesNotContain("pip install", recipe);
		Assert.DoesNotContain("/opt/application/vendor", recipe);
		Assert.Contains("ENV PATH=\"/opt/python/bin:", runner.Dockerfile);
		Assert.Contains("ENV PYTHONUNBUFFERED=\"1\"", runner.Dockerfile);
		Assert.Contains("ENV PYTHONDONTWRITEBYTECODE=\"1\"", runner.Dockerfile);
		Assert.Contains("USER 12001:12001", runner.Dockerfile);
		Assert.Contains($"ENTRYPOINT {JsonSerializer.Serialize(entry.Split(' '))}", runner.Dockerfile);

		var completed = ContainerManifest.Read(manifest.ManifestPath).Components[0];
		Assert.Equal("0", completed["environment!PYTHONUNBUFFERED"]);
		Assert.Equal("cpython@" + plan.Release.Version, completed["runtime-id"]);
		Assert.Equal(plan.Release.Hash, completed["runtime-sha256"]);

		using(var bundle = ContainerBundle.Open(archive))
			Assert.Equal(completed["runtime-id"], Assert.Single(bundle.Plan.Services, item => item.Kind == "application").Package.Runtime);

		var replay = ManifestFactory.Create(CreateContext(manifest.ManifestPath, "--output:replay"));
		await this.CreateBuilder(runner).BuildAsync(replay, TestContext.Current.CancellationToken);
		Assert.Single(runner.RuntimeRecipes);

		var probes = runner.Calls.Where(args => args[0] == "run").ToArray();
		Assert.Equal(5, probes.Length);
		Assert.All(probes, args =>
		{
			Assert.Contains("none", args);
			Assert.Equal("/opt/python/bin/python", args[Array.IndexOf(args, "--entrypoint") + 1]);
			Assert.Contains("-I", args);
			Assert.Contains("-S", args);
			Assert.Contains("-B", args);
			Assert.DoesNotContain("server:app", args);
			Assert.DoesNotContain("--port", args);
		});

		var checks = probes.Where(args => args.Contains("-c")).ToArray();
		Assert.Equal(2, checks.Length);
		Assert.All(checks, args =>
		{
			Assert.Contains(target, args);
			Assert.Contains("/opt/application/vendor", args);
			Assert.Contains("/opt/python/bin/python", args);
			Assert.Contains(entry.Contains("-m ", StringComparison.Ordinal) ? "module" : "file", args);
			Assert.Contains("PathFinder.find_spec", args[Array.IndexOf(args, "-c") + 1]);
		});

		Assert.Empty(runner.Containers);
		Assert.Empty(runner.Images);
	}

	[Theory]
	[InlineData("python -I -m worker", false, false, true)]
	[InlineData("python -E -m worker", true, false, true)]
	[InlineData("python -P -m worker", false, true, true)]
	[InlineData("python -S -m worker", true, true, false)]
	public async Task PythonModuleChecksRespectInterpreterFlagsAsync(string entry, bool cwd, bool extra, bool site)
	{
		var manifest = this.CreateRuntimeApplication("podman", "python", entry);
		manifest.Components[0]["environment!PYTHONPATH"] = "/opt/application/vendor";
		var plan = RuntimeResolver.Resolve(ApplicationPlanner.Create(manifest.Components[0], manifest), manifest, null);
		var runner = new BuildRunner { Probe = _ => new(0, $"Python {plan.Release.Version}", "") };
		await this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken);
		var check = Assert.Single(runner.Calls, args => args[0] == "run" && args.Contains("-c"));

		Assert.Empty(check[^4]);
		Assert.Equal(cwd ? "1" : "", check[^3]);
		Assert.Equal(extra ? "/opt/application/vendor" : "", check[^2]);
		Assert.Equal(site ? "1" : "", check[^1]);
	}

	[Theory]
	[InlineData("[\"/opt/linked/server.py\"]", true)]
	[InlineData("[\"/opt/linked/server.py\",\"/opt/linked/app/__main__.py\"]", true)]
	[InlineData("[\"/opt/linked/helper.py\"]", false)]
	[InlineData("[]", true)]
	[InlineData("invalid", true)]
	public async Task PythonModuleChecksResolvedFilesBeforeDeliveryAsync(string origins, bool conflict)
	{
		var manifest = this.CreateRuntimeApplication("podman", "python", "python -m app.server");
		var component = manifest.Components[0];
		File.WriteAllText(Path.Combine(_root, "local.txt"), "config");
		component["file!/opt/linked/server.py"] = "./local.txt";
		var plan = RuntimeResolver.Resolve(ApplicationPlanner.Create(component, manifest), manifest, null);
		var runner = new BuildRunner
		{
			Probe = _ => new(0, $"Python {plan.Release.Version}", ""),
			PythonCheck = new(0, origins, ""),
		};

		var build = this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken);
		if(conflict)
		{
			var error = await Assert.ThrowsAsync<ContainerizationException>(() => build);
			Assert.Equal(2, error.Code);
			Assert.Contains(origins.Contains("server.py") ? "/opt/linked/server.py" : "app.server", error.Message);
			Assert.False(File.Exists(manifest.ManifestPath));
		}
		else
			Assert.True(File.Exists(await build));

		Assert.Empty(runner.Containers);
		Assert.Empty(runner.Images);
	}

	[Theory]
	[InlineData("python -m app", "app/__main__.cpython-313-x86_64-linux-gnu.so")]
	[InlineData("python -m app", "__pycache__/app.cpython-313.pyc")]
	[InlineData("python -O -m app", "__pycache__/app.cpython-313.opt-1.pyc")]
	public async Task PythonInterpreterDeterminesAbiAndCacheMountConflictsAsync(string entry, string target)
	{
		var manifest = this.CreateRuntimeApplication("podman", "python@3.13", entry);
		File.WriteAllText(Path.Combine(_root, "local.txt"), "config");
		var component = manifest.Components[0];
		component["file!" + target] = "./local.txt";
		var plan = RuntimeResolver.Resolve(ApplicationPlanner.Create(component, manifest), manifest, null);
		var path = "/opt/application/" + target;

		var runner = new BuildRunner
		{
			Probe = _ => new(0, $"Python {plan.Release.Version}", ""),
			PythonCheck = new(0, JsonSerializer.Serialize(new[] { path }), ""),
		};
		var error = await Assert.ThrowsAsync<ContainerizationException>(() =>
			this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken));

		Assert.Contains(path, error.Message);
		Assert.Equal("1", Assert.Single(runner.Calls, args => args[0] == "run" && args.Contains("-c"))[^4]);
		Assert.False(File.Exists(manifest.ManifestPath));
	}

	[Theory]
	[InlineData("python -m missing")]
	[InlineData("python invalid.pyz")]
	[InlineData("python3 app.py")]
	public async Task PythonEntryProbeFailuresBlockDeliveryAsync(string entry)
	{
		var manifest = this.CreateRuntimeApplication("podman", "python", entry);
		var plan = RuntimeResolver.Resolve(ApplicationPlanner.Create(manifest.Components[0], manifest), manifest, null);
		var runner = new BuildRunner
		{
			Probe = _ => new(0, $"Python {plan.Release.Version}", ""),
			PythonCheck = new(1, "", "failed"),
		};
		var error = await Assert.ThrowsAsync<ContainerizationException>(() =>
			this.CreateBuilder(runner).BuildAsync(manifest, TestContext.Current.CancellationToken));

		Assert.Equal(2, error.Code);
		Assert.Contains(plan.Python.Module ?? plan.Python.File, error.Message);
		Assert.False(File.Exists(manifest.ManifestPath));
		Assert.Empty(runner.Containers);
		Assert.Empty(runner.Images);
	}
}
