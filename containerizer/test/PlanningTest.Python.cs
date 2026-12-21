using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

using Zongsoft.Components;
using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class PlanningTest
{
	[Theory]
	[InlineData("python", "python main.py --mode -m", "main.py", null)]
	[InlineData("Py", "python3 -uB ./worker.py", "./worker.py", null)]
	[InlineData("PYTHON3@3", "python -X dev -W ignore /opt/demo/app.pyz", "/opt/demo/app.pyz", null)]
	[InlineData("python@3", "/opt/python/bin/python3 -- app.py", "app.py", null)]
	[InlineData("python", "python -m myapp", null, "myapp")]
	[InlineData("python", "python -u --check-hash-based-pycs always main.py --flag", "main.py", null)]
	[InlineData("python", "python3 --check-hash-based-pycs never -m app.worker", null, "app.worker")]
	[InlineData("python", "python3 -m uvicorn server:app --host 0.0.0.0 --port 8080", null, "uvicorn")]
	[InlineData("python", "python -u -m gunicorn server:app", null, "gunicorn")]
	[InlineData("py", "python3 -Xutf8 -Wignore -m app.server --log", null, "app.server")]
	public void PythonUsesTheProfileDefaultAndPreservesArguments(string runtime, string entry, string file, string module)
	{
		var path = this.WriteRuntimePackage("demo.tar.gz", entry, $"runtime={runtime}", framework: null);
		var app = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(path))));
		var plan = app.Runtime;

		Assert.Equal(runtime.EndsWith("@3", StringComparison.Ordinal) ? "python@3" : "python", app.Component["runtime"]);
		Assert.Equal(entry.Split(' '), app.Plan.Entrypoint);
		Assert.Equal(file, app.Entry.File);
		Assert.Equal(module, plan.Python.Module);
		Assert.StartsWith(plan.Definition.Default + ".", plan.Release.Version, StringComparison.Ordinal);
		Assert.Equal("cpython@" + plan.Release.Version, plan.Verify("Python " + plan.Release.Version));
		Assert.Contains("ENV PYTHONDONTWRITEBYTECODE=\"1\"", plan.Environment);
		Assert.Contains("ENV PYTHONUNBUFFERED=\"1\"", plan.Environment);
		Assert.DoesNotContain("PYTHONHOME", plan.Environment);
		Assert.DoesNotContain("PYTHONPATH", plan.Environment);
		Assert.DoesNotContain("VIRTUAL_ENV", plan.Environment);
	}

	[Theory]
	[InlineData("3.11", "x64", "tar.gz")]
	[InlineData("3.11", "arm64", "rpm")]
	[InlineData("3.12", "x64", "deb")]
	[InlineData("3.12", "arm64", "tar.gz")]
	[InlineData("3.13", "x64", "rpm")]
	[InlineData("3.13", "arm64", "deb")]
	[InlineData("3.14", "x64", "deb")]
	[InlineData("3.14", "arm64", "rpm")]
	[InlineData("3.15", "x64", "tar.gz")]
	[InlineData("3.15", "arm64", "deb")]
	public void PythonArchivesArePinnedByArchitectureAndAcceptExactVersions(string version, string architecture, string format)
	{
		var input = this.WriteRuntimePackage($"demo.{format}", $"/opt/python/bin/python{version} main.py",
			$"runtime=py@{version}\nlibraries=zlib", architecture, null);
		var draft = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache")).Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		var manifest = ManifestFactory.Create(CreateContext(draft), make: true);
		var app = Assert.Single(ServicePlanner.Prepare(manifest));
		var plan = app.Runtime;
		var release = plan.Release;

		Assert.Equal($"python@{version}", app.Component["runtime"]);
		Assert.StartsWith(version + ".", release.Version, StringComparison.Ordinal);
		Assert.Equal(64, release.Hash.Length);
		Assert.Contains(architecture == "arm64" ? "-aarch64-" : "-x86_64-", release.Url);
		Assert.EndsWith("-unknown-linux-gnu-install_only_stripped.tar.gz", release.Url, StringComparison.Ordinal);
		Assert.Contains("glibc", app.Libraries.Identity.Split(';'));
		Assert.Contains("zlib", app.Libraries.Identity.Split(';'));
		Assert.Throws<ContainerizationException>(() => plan.Verify("Python 3.0.0"));

		app.Component["runtime"] = $"python@{release.Version}";
		Assert.Equal(release, Assert.Single(ServicePlanner.Prepare(manifest)).Runtime.Release);
	}

	[Theory]
	[InlineData("python -c code", "python")]
	[InlineData("python -", "python")]
	[InlineData("python -m", "python")]
	[InlineData("python -m /tmp/app.py", "python")]
	[InlineData("python -m app..worker", "python")]
	[InlineData("python -X dev", "python")]
	[InlineData("python -W", "python")]
	[InlineData("python --unknown app.py", "python")]
	[InlineData("python worker.js", "python")]
	[InlineData("python manage", "python")]
	[InlineData("python --check-hash-based-pycs invalid app.py", "python")]
	[InlineData("python app.py", "node")]
	[InlineData("python3.12 app.py", "python@3.13")]
	[InlineData("python3.5 app.py", "python")]
	[InlineData("python3 main.py", "python@2")]
	[InlineData("python3 main.py", "python@3.10")]
	[InlineData("python3 main.py", "python@3.13.0")]
	[InlineData("/usr/bin/python3 worker.py", "python")]
	[InlineData("/opt/project/.venv/bin/python app.py", "python")]
	[InlineData("py worker.py", "python")]
	[InlineData("python", "python")]
	[InlineData("python3 main.py", null)]
	[InlineData("python3.12 -m demo", null)]
	public void InvalidPythonSelectionFailsBeforeStartingTheEngine(string entry, string runtime)
	{
		var path = this.WriteRuntimePackage("demo.deb", entry, runtime == null ? "" : $"runtime={runtime}", framework: null);
		var manifest = ManifestFactory.Create(CreateContext(path), planning: true);
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		Assert.Equal(2, Assert.Throws<ContainerizationException>(() => builder.Plan(manifest)).Code);
	}

	[Theory]
	[InlineData("python main.py")]
	[InlineData("python3 -m server")]
	[InlineData("/usr/bin/python3.13 server.py")]
	public void PythonDraftNeedsExplicitSelectionAndProvidedDoesNotInstallPython(string entry)
	{
		this.WriteRuntimePackage("example.tar.gz", entry, "", framework: null);
		var messages = new List<string>();
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"), output: value => messages.Add(CommandOutletContent.GetFullText(value)));
		var draft = builder.Plan(this.Create(Path.Combine(_root, "example.tar.gz")));
		Assert.Contains("runtime=", File.ReadAllLines(draft));
		Assert.Contains(messages, item => item.Contains("runtime", StringComparison.Ordinal));

		var manifest = ManifestFactory.Create(CreateContext(draft), make: true);
		manifest.Components[0]["runtime"] = "provided";
		var app = Assert.Single(ServicePlanner.Prepare(manifest));
		Assert.Null(app.Runtime);
		Assert.Equal(entry.Split(' '), app.Plan.Entrypoint);
	}

	[Fact]
	public void PythonReleasePinTakesPrecedenceOverTheDefaultOnReplay()
	{
		var input = this.WriteRuntimePackage("demo.rpm", "python3 main.py", "runtime=python@3", framework: null);
		var manifest = ManifestFactory.Create(CreateContext(input));
		var app = Assert.Single(ServicePlanner.Prepare(manifest));
		var other = app.Runtime.Definition.Releases.First(item => item.Key.Architecture == "x64" &&
			!item.Value.Version.StartsWith(app.Runtime.Definition.Default + ".", StringComparison.Ordinal)).Value;

		manifest["stage"] = "complete";
		app.Component["runtime-id"] = "cpython@" + other.Version;
		app.Component["runtime-sha256"] = other.Hash;
		Assert.Equal(other, Assert.Single(ServicePlanner.Prepare(manifest)).Runtime.Release);
		app.Component["runtime-sha256"] = new string('0', 64);
		Assert.Equal(2, Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest)).Code);
	}
}
