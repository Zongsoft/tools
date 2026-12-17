#load "../.shared/native-aot.cake"

var target = Argument("target", "default");
var compilation = Argument("compilation", "Debug");
const string solution = "Containerizer.slnx";

Task("restore").Does(() => DotNetRestore(solution, new DotNetRestoreSettings
{
	MSBuildSettings = new DotNetMSBuildSettings().WithProperty("Configuration", compilation),
}));

Task("test").IsDependentOn("restore").Does(() =>
{
	foreach(var project in GetFiles("test/*.csproj").Concat(GetFiles("executor/test/*.csproj")))
		DotNetTest(project.FullPath, new DotNetTestSettings { Configuration = compilation, NoRestore = true });
});

Task("executor").Does(() =>
{
	PublishLinuxExecutors("containerizer", compilation);
});

Task("compile").IsDependentOn("restore").Does(() =>
{
	foreach(var runtime in new[] { "linux-x64", "linux-arm64" })
	{
		if(!FileExists($"executor/src/bin/{compilation}/net11.0/{runtime}/publish/containerizer"))
			throw new Exception($"Publish {runtime} before creating the tool package.");
	}

	DotNetBuild(solution, new DotNetBuildSettings { Configuration = compilation });
	DotNetPack("src/Zongsoft.Tools.Containerizer.csproj", new DotNetPackSettings { Configuration = compilation, NoBuild = true, NoRestore = true });
});

Task("build").IsDependentOn("executor").IsDependentOn("compile");
Task("pack").IsDependentOn("build").Does(() =>
{
	var version = XmlPeek("src/Zongsoft.Tools.Containerizer.csproj", "/Project/PropertyGroup/Version");
	DotNetNuGetPush($"src/bin/{compilation}/Zongsoft.Tools.Containerizer.{version}.nupkg", new DotNetNuGetPushSettings
	{
		Source = "nuget.org", ApiKey = EnvironmentVariable("NUGET_API_KEY"), SkipDuplicate = true,
	});
});

Task("default").IsDependentOn("test");
RunTarget(target);
