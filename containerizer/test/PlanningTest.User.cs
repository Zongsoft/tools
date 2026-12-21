using System;
using System.IO;
using System.Collections.Generic;

using Zongsoft.Components;
using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Tests;

partial class PlanningTest
{
	[Theory]
	[InlineData("api.tar.gz", "", "", "12001:12001")]
	[InlineData("api.deb", "User = server\nGroup = staff", "", "server:staff")]
	[InlineData("api.rpm", "User=server\nDynamicUser=no", "", "server")]
	[InlineData("api.tar.gz", "User=3100\nGroup=3200", "", "3100:3200")]
	[InlineData("api.tar.gz", "User=server\nGroup=staff", "user=4100:4200", "4100:4200")]
	[InlineData("api.tar.gz", "[Install]\nUser=root", "", "12001:12001")]
	public void PackageRunUserAndWritableDirectoriesSurvivePlanning(string package, string service, string settings, string expected)
	{
		var input = this.WriteUserPackage(package, service, $"{settings}\nwritable=cache;uploads/files;cache");
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		var draft = builder.Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		var manifest = ManifestFactory.Create(CreateContext(draft), make: true);
		var application = Assert.Single(ServicePlanner.Prepare(manifest));

		Assert.Equal(expected, application.Plan.User);
		Assert.Equal(expected, application.Component["user"]);
		Assert.Equal(["/opt/api/bin/logs", "/opt/api/cache", "/opt/api/uploads/files"], application.WritableDirectories);
		Assert.Empty(application.Plan.Mounts);
	}

	[Theory]
	[InlineData("api.tar.gz", false)]
	[InlineData("api.tar.gz", true)]
	[InlineData("api.deb", false)]
	[InlineData("api.deb", true)]
	[InlineData("api.rpm", false)]
	[InlineData("api.rpm", true)]
	public void DynamicServiceUserIsRejectedWithOrWithoutUtf8Bom(string package, bool bom)
	{
		var input = this.WriteUserPackage(package, "DynamicUser=yes", "", bom);
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		var manifest = ManifestFactory.Create(CreateContext(input), planning: true);
		var error = Assert.Throws<ContainerizationException>(() => builder.Plan(manifest));

		Assert.Equal(2, error.Code);
		Assert.Contains("DynamicUser", error.Message);
		Assert.False(File.Exists(manifest.ManifestPath));
	}

	[Theory]
	[InlineData("root")]
	[InlineData("root:root")]
	[InlineData("0:0")]
	public void ExplicitRootAndWholeDirectoryEachWarn(string user)
	{
		var input = this.WriteUserPackage("api.tar.gz", "User=server", $"user={user}\nwritable=*");
		var messages = new List<string>();
		var source = Assert.Single(ServicePlanner.Prepare(ManifestFactory.Create(CreateContext(input)), content => messages.Add(CommandOutletContent.GetFullText(content))));

		Assert.Equal("0:0", source.Plan.User);
		Assert.Equal("0:0", source.Component["user"]);
		Assert.Equal(["/opt/api/bin/logs", "/opt/api"], source.WritableDirectories);
		Assert.Contains(string.Format(Properties.Resources.ApplicationUser_Root_Message, "api", user), messages);
		Assert.Contains(string.Format(Properties.Resources.ApplicationUser_All_Message, "api", "/opt/api"), messages);
	}

	[Theory]
	[InlineData("", "", "12001:12001")]
	[InlineData("User=worker\nGroup=staff", "", "worker:staff")]
	[InlineData("User=worker", "user=2010:2011", "2010:2011")]
	[InlineData("User=worker", "user=root", "0:0")]
	public void CompletedPackageResolvesTheSameUserOnReplayAndReplanning(string service, string settings, string expected)
	{
		var input = this.WriteUserPackage("api.tar.gz", service, settings);
		var manifest = ManifestFactory.Create(CreateContext(input), make: true);
		manifest["stage"] = "complete";
		Check(manifest);

		var planning = ManifestFactory.Create(CreateContext(input), planning: true);
		planning["stage"] = "complete";
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		var draft = builder.Plan(planning);
		Check(ManifestFactory.Create(CreateContext(draft), make: true));

		void Check(ContainerManifest manifest)
		{
			var source = Assert.Single(ServicePlanner.Prepare(manifest));
			Assert.Equal(expected, source.Plan.User);
			Assert.Equal(expected, source.Component["user"]);
			Assert.Equal(["/opt/api/bin/logs"], source.WritableDirectories);
		}
	}

	[Theory]
	[InlineData("DynamicUser=yes")]
	[InlineData("User=one\nUser=two")]
	[InlineData("Group=staff")]
	public void CompletedPackageWithoutUserStillValidatesTheMainService(string service)
	{
		var input = this.WriteUserPackage("api.deb", service, "");

		foreach(var planning in new[] { true, false })
		{
			var manifest = ManifestFactory.Create(CreateContext(input), planning: planning, make: !planning);
			manifest["stage"] = "complete";
			var error = Assert.Throws<ContainerizationException>(() => ServicePlanner.Prepare(manifest));
			Assert.Equal(2, error.Code);
			Assert.Contains(service.Split('=')[0], error.Message);
		}
	}

	[Fact]
	public void ReplanningDropsResolvedIdsButKeepsTheRequestedUser()
	{
		var input = this.Write("input.container", "name=demo\nversion=1.0\nstage=complete\nsource=.\n[worker]\nimage=team/worker:1\nuser=worker:staff\nuser-id=3000:3001\n");
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		var draft = builder.Plan(ManifestFactory.Create(CreateContext(input), planning: true));
		var component = Assert.Single(ContainerManifest.Read(draft).Components);

		Assert.Equal("worker:staff", component["user"]);
		Assert.Null(component["user-id"]);
	}

	[Theory]
	[InlineData("", "user=")]
	[InlineData("", "user=:staff")]
	[InlineData("", "user=server:")]
	[InlineData("", "user=server:staff:admin")]
	[InlineData("", "user=-1:10")]
	[InlineData("", "user=0:1000")]
	[InlineData("", "user=server:root")]
	[InlineData("", "user=4294967295:10")]
	[InlineData("", "user=01:01")]
	[InlineData("", "user=server\nuser-id=42:43")]
	[InlineData("", "writable=")]
	[InlineData("", "writable=/")]
	[InlineData("", "writable=/etc")]
	[InlineData("", "writable=../data")]
	[InlineData("", "writable=cache/../data")]
	[InlineData("", "writable=cache;;data")]
	[InlineData("", "writable=cache/")]
	[InlineData("", "writable=cache\\data")]
	[InlineData("", "writable=cache;*")]
	[InlineData("", "writable=*/subdir")]
	[InlineData("", "writable=.bindings")]
	[InlineData("", "writable=program/subdir")]
	[InlineData("User=api\n[Service]\nUser=other", "user=worker")]
	[InlineData("User=api\nGroup=staff\nGroup=staff", "user=worker")]
	[InlineData("DynamicUser=no\nDynamicUser=off", "user=worker")]
	[InlineData("Group=staff", "user=worker")]
	[InlineData("User", "")]
	[InlineData("User=server\nGroup", "")]
	[InlineData("DynamicUser", "")]
	[InlineData("DynamicUser yes", "user=worker")]
	[InlineData("User=bad name", "")]
	[InlineData("User=bad name", "user=worker")]
	[InlineData("User=%i", "user=worker")]
	[InlineData("User=server\nGroup=root", "user=root")]
	[InlineData("User=%i", "")]
	[InlineData("User=one\nUser=two", "")]
	[InlineData("Group=staff", "")]
	[InlineData("DynamicUser=yes", "")]
	public void InvalidUserAndDirectoryDeclarationsFailWithoutEngine(string service, string settings)
	{
		var input = this.WriteUserPackage("api.tar.gz", service, settings);
		var builder = new ContainerBundleBuilder(new RejectRunner(), Path.Combine(_root, "cache"));
		var exception = Assert.Throws<ContainerizationException>(() => builder.Plan(ManifestFactory.Create(CreateContext(input), planning: true)));

		Assert.Equal(2, exception.Code);
	}

	[Theory]
	[InlineData("image=team/api:1\nwritable=*")]
	[InlineData("template=redis\nuser=root")]
	[InlineData("template=redis\nwritable=cache")]
	public void RunIdentitySettingsAreLimitedToTheirComponentTypes(string component)
	{
		var input = this.Write("input.container", $"name=demo\nversion=1.0\n[api]\n{component}\n");
		Assert.Equal(2, Assert.Throws<ContainerizationException>(() => ManifestFactory.Create(CreateContext(input), planning: true)).Code);
	}

	private string WriteUserPackage(string package, string service, string settings, bool bom = false)
	{
		var prefix = bom ? "\uFEFF" : "";
		PackageFixtures.Write(Path.Combine(_root, package), "api", new()
		{
			[".bindings"] = """{"version":1,"bindings":[],"sites":[]}""",
			["program"] = "#!/bin/sh\nexit 0\n",
			["api.service"] = $"{prefix}[Service]\nWorkingDirectory=/opt/api/bin\nExecStart=/opt/api/program\n{service}\n",
		});

		return this.Write("input.container", $"name=demo\nversion=1.0\nsource=.\n[api]\npackage={package}\n{settings}\n");
	}
}
