// Both tools use a dedicated Pod and cache rooted at their own /workspace.
void PublishLinuxExecutors(string tool, string configuration)
{
	var container = $"zongsoft-{tool}-musl-builder";
	if(StartProcess("podman", $"container exists {container}") != 0)
	{
		// Podman interprets a Windows drive letter as a URL scheme. Keep this path relative.
		if(StartProcess("podman", $"kube play executor/build/{tool}.linux-x64.yaml") != 0)
			throw new Exception($"Unable to create the {tool} Native AOT build environment.");
	}
	else if(StartProcess("podman", $"start {container}") != 0)
		throw new Exception($"Unable to start the {tool} Native AOT build environment.");

	if(StartProcess("podman", $"exec {container} sh executor/build/setup.sh") != 0)
		throw new Exception($"Unable to prepare the {tool} Native AOT toolchain.");

	foreach(var runtime in new[] { "linux-x64", "linux-arm64" })
	{
		var arguments = new ProcessArgumentBuilder().Append($"exec {container} bash executor/build/publish.sh")
			.Append(runtime).AppendQuoted(configuration);

		if(StartProcess("podman", new ProcessSettings { Arguments = arguments }) != 0)
			throw new Exception($"Native AOT publishing failed for {tool} ({runtime}).");
	}
}
