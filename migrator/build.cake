#load "../.shared/native-aot.cake"

var target = Argument("target", "default");
var compilation = Argument("compilation", "Debug");

var solutionFile = "Zongsoft.Tools.Migrator.slnx";

string GetPackagePath()
{
	var version = XmlPeek("src/Zongsoft.Tools.Migrator.csproj", "/Project/PropertyGroup/Version");
	return $"src/bin/{compilation}/Zongsoft.Tools.Migrator.{version}.nupkg";
}

void ValidateExecutors(System.IO.Compression.ZipArchive package = null)
{
	foreach(var runtime in new[] { "linux-x64", "linux-arm64", "win-x64" })
	{
		var files = runtime == "win-x64" ?
			new[] { "Zongsoft.Tools.Migrator.Executor.exe", "duckdb.dll", "e_sqlite3.dll" } :
			new[] { "Zongsoft.Tools.Migrator.Executor", "ld-musl", "libduckdb.so", "libe_sqlite3.so" };

		foreach(var file in files)
		{
			var path = package == null ?
				$"executor/src/bin/{compilation}/net11.0/{runtime}/publish/{file}" :
				$"tools/.migrator/{runtime}/{file}";

			if(package == null ? !FileExists(path) : package.GetEntry(path) == null)
				throw new Exception($"Missing Native AOT file: {path}");
		}
	}
}

Task("clean")
	.Description("清理解决方案")
	.Does(() =>
{
	CleanDirectories($"**/bin/{compilation}");
	CleanDirectories($"**/obj/{compilation}");
});

Task("restore")
	.Description("还原项目依赖")
	.Does(() =>
{
	DotNetRestore(solutionFile, new DotNetRestoreSettings
	{
		MSBuildSettings = new DotNetMSBuildSettings().WithProperty("Configuration", compilation),
	});
});

Task("executor")
	.Description("发布 Linux 双架构和 Windows x64 原生升迁运行器")
	.Does(() =>
{
	PublishLinuxExecutors("migrator", compilation);

	if(IsRunningOnWindows())
	{
		var arguments = new ProcessArgumentBuilder().Append("-NoProfile -File")
			.AppendQuoted("executor/build/publish.ps1").Append("-Configuration").AppendQuoted(compilation);
		if(StartProcess("pwsh", new ProcessSettings { Arguments = arguments }) != 0)
			throw new Exception("Native AOT publishing failed for win-x64.");
	}

	ValidateExecutors();
});

Task("compile")
	.Description("编译并制作已备齐运行器的工具包")
	.IsDependentOn("restore")
	.Does(() =>
{
	ValidateExecutors();

	var settings = new DotNetBuildSettings
	{
		Configuration = compilation,
	};

	DotNetBuild(solutionFile, settings);
	DotNetPack("src/Zongsoft.Tools.Migrator.csproj", new DotNetPackSettings
	{
		Configuration = compilation,
		NoBuild = true,
		NoRestore = true,
	});

	// NuGet can treat an extensionless file name as a package directory.
	using var package = System.IO.Compression.ZipFile.OpenRead(GetPackagePath());
	ValidateExecutors(package);
});

Task("build")
	.IsDependentOn("clean")
	.IsDependentOn("executor")
	.IsDependentOn("compile");

Task("test")
	.Description("单元测试")
	.IsDependentOn("restore")
	.Does(() =>
{
	var settings = new DotNetTestSettings
	{
		NoRestore = true,
		Configuration = compilation,
	};

	var projects = GetFiles("test/*.csproj").Concat(GetFiles("executor/test/*.csproj"));

	foreach(var project in projects)
	{
		DotNetTest(project.FullPath, settings);
	}
});

Task("pack")
	.Description("发包(NuGet)")
	.IsDependentOn("build")
	.Does(() =>
{
	var package = GetPackagePath();
	if(!FileExists(package))
		throw new Exception($"NuGet package does not exist: {package}");

	DotNetNuGetPush(package, new DotNetNuGetPushSettings
	{
		Source = "nuget.org",
		ApiKey = EnvironmentVariable("NUGET_API_KEY"),
		SkipDuplicate = true,
	});
});

Task("default")
	.Description("默认")
	.IsDependentOn("test");

RunTarget(target);
