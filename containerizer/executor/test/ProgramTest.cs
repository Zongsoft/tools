using System;
using System.Diagnostics;
using System.Threading.Tasks;

using Zongsoft.Tools.Containerizer.Execution;

namespace Zongsoft.Tools.Containerizer.Executor.Tests;

public sealed class ProgramTest
{
	[Theory]
	[InlineData("zh", "C", "C", "未知命令。")]
	[InlineData("zh_CN.UTF-8", "", "", "未知命令。")]
	[InlineData("", "zh-Hant-TW", "en_US.UTF-8", "未知命令。")]
	[InlineData("", "", "ZH_HK.UTF-8", "未知命令。")]
	[InlineData("", "", "zh@custom", "未知命令。")]
	[InlineData("C", "zh_CN.UTF-8", "zh", "Unknown command.")]
	[InlineData("", "en_US.UTF-8", "zh", "Unknown command.")]
	[InlineData("zho", "", "", "Unknown command.")]
	public async Task DiagnosticUsesFirstNonemptyLocaleAsync(string all, string messages, string language, string expected)
	{
		var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
		{
			UseShellExecute = false,
			WindowStyle = ProcessWindowStyle.Hidden,
			RedirectStandardError = true,
			ArgumentList = { typeof(ExecutorArguments).Assembly.Location, "--invalid" },
		};
		start.Environment["LC_ALL"] = all;
		start.Environment["LC_MESSAGES"] = messages;
		start.Environment["LANG"] = language;

		using var process = Process.Start(start);
		var error = await process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
		await process.WaitForExitAsync(TestContext.Current.CancellationToken);

		Assert.Equal(2, process.ExitCode);
		Assert.Equal(expected, error.Trim());
	}
}
