using System.IO;
using System.Formats.Tar;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class PlanningTest
{
	[Theory]
	[InlineData("api.tar.gz", "/opt/api")]
	[InlineData("api.deb", "/opt//./api")]
	[InlineData("api.rpm", "java -jar /opt/api")]
	[InlineData("api.tar.gz", "python /opt//api")]
	[InlineData("api.deb", "java -jar ./api.jar/")]
	[InlineData("api.rpm", "java -jar api.jar/.")]
	[InlineData("api.deb", "python ./app.py/.")]
	[InlineData("api.tar.gz", "python /srv/share/app.py/")]
	[InlineData("api.rpm", "node ./server.js/")]
	[InlineData("api.deb", "node app.js/.")]
	public void EntryPathsRejectDirectoriesInFilePositions(string package, string command)
	{
		var input = this.WriteRuntimePackage(package, command, "runtime=provided");
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));
		Assert.Equal(2, error.Code);
		Assert.False(File.Exists(manifest.ManifestPath));
	}

	[Theory]
	[InlineData("api.tar.gz", "/opt/api/first/worker")]
	[InlineData("api.deb", "/srv/share")]
	[InlineData("api.rpm", "java -jar /srv/share")]
	[InlineData("api.tar.gz", "/srv/tools/worker")]
	[InlineData("api.deb", "/srv/tools/bin/worker")]
	[InlineData("api.rpm", "/srv/tools/worker")]
	public void EntryPathsRejectDirectoryTargetsAndBlockedParents(string package, string command)
	{
		PackageFixtures.Write(Path.Combine(_root, package), "api", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["api.service"] = $"[Service]\nWorkingDirectory=/opt/api\nExecStart={command}\n",
			["first/worker/data"] = "application",
			[".root/srv/share/data"] = "external",
			[".root/srv/tools"] = "file",
		});
		var input = this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\n[api]\npackage={package}\nruntime=provided\n");
		var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input), planning: true)));
		Assert.Equal(2, error.Code);
		Assert.Contains(command.Split(' ')[^1], error.Message);
	}

	[Fact]
	public void EntryPathsFollowExternalDirectoryLinksBeforeCheckingTheProgram()
	{
		var input = this.WriteLinkedEntry("provided", "/srv/current/launcher", "worker", "payload", TarEntryType.RegularFile);
		var app = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input), planning: true)));
		Assert.Equal("/srv/current/launcher", app.Entry.Program);
		Assert.Equal("/bin/sh", app.Libraries.Interpreter);
	}

	[Theory]
	[InlineData("api.tar.gz")]
	[InlineData("api.deb")]
	[InlineData("api.rpm")]
	public void EntryPathsSelectTheNextProgramAfterAnImplicitDirectory(string package)
	{
		var input = this.WriteEntrypointPackage(package, "node main.js", "runtime=provided\nenvironment!PATH=.:tools:/usr/bin");
		var app = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input), planning: true)));
		Assert.Equal("/opt/zongsoft/api/bin/tools/node", app.Entry.Program);
		Assert.Equal(["node", "main.js"], app.Plan.Entrypoint);
	}

	[Theory]
	[InlineData("payload")]
	[InlineData("worker")]
	public void EntryPathsSkipExplicitDirectoriesAndLinksToThem(string program)
	{
		var input = this.WriteLinkedEntry("provided\nenvironment!PATH=current:/usr/bin", program, "worker", "payload", TarEntryType.Directory);
		var app = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input), planning: true)));
		Assert.Null(app.Entry.Program);
	}

	[Theory]
	[InlineData("api.tar.gz", "java", "/usr//bin/./java -jar api.jar --logs=/srv/logs/.")]
	[InlineData("api.deb", "node", "/opt/./nodejs/bin//node app.js /srv/data/")]
	[InlineData("api.rpm", "python", "/opt//python/./bin/python3 app.py --dir=./local/")]
	[InlineData("api.tar.gz", "dotnet", "/usr/./bin//dotnet api.dll")]
	public void EntryPathsCompareCanonicalRuntimeProgramsAndPreserveArguments(string package, string runtime, string command)
	{
		var input = this.WriteRuntimePackage(package, command, $"runtime={runtime}");
		var draft = new ContainerBundleBuilder(new RejectRunner()).Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		var app = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(draft), make: true)));
		Assert.NotNull(app.Runtime);
		Assert.Equal(command.Split(' '), app.Plan.Entrypoint);
	}
}
