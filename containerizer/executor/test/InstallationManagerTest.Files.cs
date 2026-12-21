using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Executor.Tests;

partial class InstallationManagerTest
{
	[Fact]
	public async Task PackageFileUpgradeAndRestartUseTheVerifiedReleaseWithoutTheInputBundleAsync()
	{
		const string TARGET = "/opt/zongsoft/server/config/settings.txt";
		var first = CreateRelease("1.0", "original");
		await this.RunAsync("install", first);
		Directory.Delete(first, true);
		var original = GetAsset();
		Assert.Equal("original", File.ReadAllText(original));

		var second = CreateRelease("2.0", "updated");
		await this.RunAsync("upgrade", second, "--name", "example");
		Directory.Delete(second, true);
		_host.Calls.Clear();
		await this.RunAsync("restart", "web", "--name", "example");
		Assert.Contains("restart:web", _host.Calls);
		var updated = GetAsset();
		Assert.NotEqual(original, updated);
		Assert.Equal("original", File.ReadAllText(original));
		Assert.Equal("updated", File.ReadAllText(updated));

		if(!OperatingSystem.IsWindows())
			Assert.Equal((UnixFileMode)292, File.GetUnixFileMode(updated));

		string CreateRelease(string version, string content)
		{
			var path = this.CreateBundle(version, false, imageSetting: content);
			var plan = Files.Load(Path.Combine(path, ContainerBundlePlan.FileName), ProtocolJson.Default.ContainerBundlePlan);
			var app = plan.Services.Single(service => service.Id == "web");
			app.Package = new() { Name = "web", Format = "tar" };
			app.Image.Id = "sha256:" + Files.HashText("same image");
			app.Image.SourceReference = null;
			app.User = "12001:12001";
			var mount = Assert.Single(app.Mounts);
			mount.Target = TARGET;
			mount.Owned = true;
			SavePlan(path, plan);
			return path;
		}

		string GetAsset()
		{
			var state = _store.Load("example");
			var path = Path.Combine(_store.GetApplicationPath("example"), "releases", state.Current, "assets");
			using var release = ContainerBundle.Open(path);
			var service = Assert.Single(release.Plan.Services, item => item.Id == "web");
			var mount = Assert.Single(service.Mounts);
			Assert.Equal(TARGET, mount.Target);
			Assert.True(mount.ReadOnly);
			return Path.Combine(path, mount.Source);
		}
	}
}
