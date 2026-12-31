#if NET
using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Xunit;

/// <summary>
/// Builds a project with a language version that Moq does not support.
/// </summary>
public class LanguageVersionTests
{
    [Fact]
    public async Task AsksForCSharp8()
    {
        var project = typeof(LanguageVersionTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "CSharp7Project").Value!;
        var start = new ProcessStartInfo("dotnet")
        {
            ArgumentList = { "build", project, "-nologo", "-tl:off" },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        // MSBuild nodes that outlive the command would keep its redirected output open.
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var report = await output + await error;

        Assert.True(process.ExitCode != 0, report);
        Assert.Contains("error MOQ015", report, StringComparison.Ordinal);
        Assert.Contains("Moq requires C# 8 or later, and LangVersion is 7.3.", report, StringComparison.Ordinal);
        // The error replaces the ones of the compiler.
        Assert.DoesNotContain("error CS", report, StringComparison.Ordinal);
    }
}
#endif
