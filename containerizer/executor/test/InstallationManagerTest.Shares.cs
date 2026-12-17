using System.IO;
using System.Linq;

using Zongsoft.Tools.Containerizer.Protocol;

namespace Zongsoft.Tools.Containerizer.Executor.Tests;

partial class InstallationManagerTest
{
	[Fact]
	public void StagingSharedDataDoesNotReadTheHostDirectoryAsConfiguration()
	{
		var path = this.CreateBundleWithShare();
		using var bundle = ContainerBundle.Open(path);

		var assets = _store.StageBundle(bundle);
		Assert.Equal(assets, _store.StageBundle(bundle));
		using var staged = ContainerBundle.Open(assets);
		var reader = Assert.Single(staged.Plan.Services.Single(service => service.Id == "redis").Mounts);
		Assert.True(reader.Shared && reader.ReadOnly);
		Assert.False(reader.Owned);
	}

	[Theory]
	[InlineData("missing")]
	[InlineData("writable")]
	[InlineData("owner")]
	[InlineData("temporary")]
	[InlineData("private")]
	[InlineData("outside")]
	[InlineData("unmarked")]
	public void RejectsInvalidSharedDataBeforeStaging(string defect)
	{
		var path = this.CreateBundleWithShare();
		var plan = Files.Load(Path.Combine(path, ContainerBundlePlan.FileName), ProtocolJson.Default.ContainerBundlePlan);
		var reader = plan.Services[0].Mounts[0];
		var writer = plan.Services[^1].Mounts.Single(mount => mount.Shared);

		switch(defect)
		{
			case "missing":
				plan.Services[^1].Mounts.Remove(writer);
				break;
			case "writable":
				reader.ReadOnly = false;
				break;
			case "owner":
				reader.Owned = true;
				break;
			case "temporary":
				writer.Temporary = true;
				break;
			case "private":
				writer.Selinux = "Z";
				break;
			case "outside":
				writer.Source = reader.Source = "/external/logs";
				break;
			case "unmarked":
				reader.Shared = false;
				break;
		}

		SavePlan(path, plan);
		Assert.Equal(4, Assert.Throws<ContainerizationException>(() => ContainerBundle.Open(path)).Code);
	}

	private string CreateBundleWithShare()
	{
		var path = this.CreateBundle("1.0", false, configuration: "server");
		var plan = Files.Load(Path.Combine(path, ContainerBundlePlan.FileName), ProtocolJson.Default.ContainerBundlePlan);
		var source = $"{plan.DataRoot}/.shared/nginx/access";
		plan.Services[0].Mounts.Add(new() { Source = source, Target = "/logs", Shared = true, ReadOnly = true, Selinux = "z" });
		plan.Services[^1].Mounts.Add(new() { Source = source, Target = "/var/log/site", Shared = true, Owned = true, Selinux = "z" });
		SavePlan(path, plan);
		return path;
	}
}
