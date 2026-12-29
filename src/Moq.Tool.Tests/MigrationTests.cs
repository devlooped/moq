using System.Diagnostics;
using System.Reflection;
using Xunit;

namespace Moq.Tool.Tests;

public class MigrationTests : IDisposable
{
    static readonly string Tool = typeof(MigrationTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(a => a.Key == "ToolPath").Value!;

    const string Legacy = """
        using Moq;

        public interface IService { int Read(string key); }

        public class ServiceTests
        {
            public void Reads()
            {
                var mock = new Mock<IService>();
                mock.Setup(x => x.Read(It.IsAny<string>())).Returns(42);
                mock.Verify(x => x.Read("key"), Times.Once());
            }
        }
        """;

    readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("Moq Tool ");

    [Fact]
    public async Task DiscoversAndMigratesBothSolutionFormats()
    {
        var first = await CreateProject("First");
        var second = await CreateProject("Second");
        File.WriteAllText(Path.Combine(directory.FullName, "Old.sln"), """
            Microsoft Visual Studio Solution File, Format Version 12.00
            Project("{9A19103F-16F7-4668-BE54-9A1E7A4F7556}") = "First", "First\First.csproj", "{11D3F1D8-C5DA-4FF6-9F28-F170BC69748B}"
            EndProject
            Global
            EndGlobal
            """);
        File.WriteAllText(Path.Combine(directory.FullName, "New.slnx"), """
            <Solution><Project Path="Second/Second.csproj" /></Solution>
            """);

        var report = await Dotnet(Tool);
        Assert.Contains("Old.sln", report);
        Assert.Contains("New.slnx", report);
        Assert.Contains("2 files, 8 fixes applied, 0 remaining", report);
        AssertMigrated(first);
        AssertMigrated(second);

        var rerun = await Dotnet(Tool, "upgrade", directory.FullName);
        Assert.Contains("0 fixes", rerun);
    }

    [Fact]
    public async Task PreviewsAndMigratesProjectInOneRun()
    {
        var source = await CreateProject("Tests");
        var project = Path.Combine("Tests", "Tests.csproj");

        var preview = await Dotnet(Tool, "migrate", project, "--verbose", "--dry-run");
        Assert.Contains("Would migrate", preview);
        Assert.Contains("ServiceTests.cs", preview);
        Assert.Equal(Legacy, File.ReadAllText(source));

        var report = await Dotnet(Tool, project);
        Assert.Contains("Migrated", report);
        Assert.DoesNotContain("MOQ100", report);
        AssertMigrated(source);
    }

    [Fact]
    public async Task IgnoresTypedVerifyReceiversWhileStillReferencingMoq4()
    {
        var source = await CreateProject("Tests");
        const string typed = """
            using Moq;

            public interface IService { int Read(string key); }

            class Tests
            {
                void Check(Mock<IService> mock)
                {
                    mock.Verify.Read("key").Once();
                    (mock.Verify).Read("key").Once();
                    var verification = mock.Verify;
                    verification.Read("key").Once();
                }
            }
            """;
        File.WriteAllText(source, typed);

        var report = await Dotnet(Tool, "migrate", "Tests");
        Assert.Contains("0 files, 0 fixes applied, 0 remaining", report);
        Assert.DoesNotContain("MOQ100", report);
        Assert.Equal(typed, File.ReadAllText(source));
    }

    [Fact]
    public async Task ReportsManualItemsAlongsideFixes()
    {
        var source = await CreateProject("Tests");
        var manual = Path.Combine(directory.FullName, "Tests", "Manual.cs");
        const string original = "using Moq; class Manual { object sequence = new MockSequence(); }";
        File.WriteAllText(manual, original);

        var report = await Dotnet(2, Tool, "migrate", "Tests");
        Assert.Contains("Manual.cs", report);
        Assert.Contains("MOQ100", report);
        Assert.Equal(original, File.ReadAllText(manual));
        AssertMigrated(source);
    }

    [Fact]
    public async Task MigratesVerificationWithPartiallyBoundExtensionInNullableCode()
    {
        var source = await CreateProject("Tests");
        // Roslyn 5.0 can crash during nullable analysis when extension lookup
        // discards a file-local candidate declared in another syntax tree.
        File.WriteAllText(Path.Combine(directory.FullName, "Tests", "Extensions.cs"), """
            file static class Extensions
            {
                public static void Once(this object value) { }
            }
            """);
        File.WriteAllText(source, """
            using Moq;
            public interface IService { void Read(); }
            class Tests
            {
                void Check(Mock<IService> mock)
                {
                    missing.Once();
                    mock.Verify(x => x.Read(), Times.Once);
                }
            }
            """);

        var report = await Dotnet(Tool, "migrate", "Tests");
        Assert.Contains("1 file, 2 fixes applied, 0 remaining", report);
        var migrated = File.ReadAllText(source);
        Assert.Contains("missing.Once();", migrated);
        Assert.Contains("mock.Verify.Read().Once();", migrated);
    }

    [Fact]
    public async Task ReportsIncompleteMigrationWhenAnInputFails()
    {
        File.WriteAllText(Path.Combine(directory.FullName, "Broken.slnx"), "<Solution>");

        var report = await Dotnet(1, Tool, "migrate");
        Assert.Contains("Broken.slnx", report);
        Assert.Contains("Migration incomplete", report);
        Assert.DoesNotContain("0 remaining", report);
    }

    [Fact]
    public async Task RejectsMissingInputsAndInvalidOptions()
    {
        Assert.Contains("No .sln", await Dotnet(1, Tool));
        Assert.Contains("--unknown", await Dotnet(1, Tool, "--unknown"));
    }

    static void AssertMigrated(string path)
    {
        var text = File.ReadAllText(path);
        Assert.DoesNotContain(".Setup(", text);
        Assert.DoesNotContain("It.IsAny", text);
        Assert.DoesNotContain(".Verify(", text);
        Assert.Contains("mock.Read(Arg<string>.Any).Returns(42)", text);
        Assert.Contains("mock.Verify.Read(\"key\").Once()", text);
    }

    async Task<string> CreateProject(string name)
    {
        var folder = directory.CreateSubdirectory(name).FullName;
        var project = Path.Combine(folder, name + ".csproj");
        File.WriteAllText(project, """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Moq" Version="4.20.72" />
              </ItemGroup>
            </Project>
            """);
        var source = Path.Combine(folder, "ServiceTests.cs");
        File.WriteAllText(source, Legacy);
        await Dotnet("restore", project, "-p:NuGetAudit=false");
        return source;
    }

    Task<string> Dotnet(params string[] args) => Dotnet(0, args);

    async Task<string> Dotnet(int expectedExitCode, params string[] args)
    {
        var startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = directory.FullName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        // Packing Moq clears all versions of Moq in the global NuGet cache.
        // Restore and load the fixture from the same isolated cache.
        startInfo.Environment["NUGET_PACKAGES"] = Path.Combine(AppContext.BaseDirectory, "fixture-packages");
        foreach (var arg in args)
            startInfo.ArgumentList.Add(arg);

        using var process = Process.Start(startInfo)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var report = await output + await error;
        Assert.True(process.ExitCode == expectedExitCode, $"Exit code {process.ExitCode}, expected {expectedExitCode}. {report}");
        return report;
    }

    public void Dispose() => directory.Delete(recursive: true);
}
