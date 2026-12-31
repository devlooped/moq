using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using Xunit;

namespace Moq.Tool.Tests;

public class MigrationTests : IDisposable
{
    static readonly string Tool = Metadata("ToolPath");

    const string AttributeSource = """
        namespace Microsoft.CodeAnalysis;

        internal sealed class EmbeddedAttribute : System.Attribute { }
        """;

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
        var attribute = Path.Combine(directory.FullName, "Tests", "EmbeddedAttribute.cs");
        File.WriteAllText(attribute, AttributeSource);

        var preview = await Dotnet(Tool, "migrate", project, "--verbose", "--dry-run");
        Assert.Contains("Would migrate", preview);
        Assert.Contains("ServiceTests.cs", preview);
        Assert.Contains("EmbeddedAttribute.cs", preview);
        Assert.Equal(Legacy, File.ReadAllText(source));
        Assert.Equal(AttributeSource, File.ReadAllText(attribute));

        var report = await Dotnet(Tool, project);
        Assert.Contains("Migrated", report);
        Assert.DoesNotContain("MOQ100", report);
        Assert.Contains("2 files, 5 fixes applied, 0 remaining", report);
        Assert.Equal(AttributeSource.Replace("sealed class", "sealed partial class"), File.ReadAllText(attribute));
        AssertMigrated(source);
    }

    [Fact]
    public async Task PreservesNullableOutParametersAndRemovesOrphanedLocalsOnce()
    {
        var source = await CreateProject("Tests");
        File.WriteAllText(source, """
            using System.Diagnostics.CodeAnalysis;
            using Moq;

            public interface ITokenGenerator
            {
                bool TryValidate(string? input, [NotNullWhen(false)] out string? message);
                string? TryLookup(string key, out bool revoked);
            }

            class Tests
            {
                static string? GetExpected() => null;
                static void Use(string? value) { }

                void Run(Mock<ITokenGenerator> mock)
                {
                    string? message;
                    mock.Setup(m => m.TryValidate("a", out message)).Returns(false);

                    string? shared;
                    mock.Setup(m => m.TryValidate("b", out shared)).Returns(false);
                    mock.Verify(m => m.TryValidate("b", out shared), Times.Never);

                    string? captured = "bad";
                    mock.Setup(m => m.TryValidate("c", out captured)).Returns(false);

                    string? reused;
                    mock.Setup(m => m.TryValidate("d", out reused)).Returns(false);
                    reused = "later";
                    Use(reused);

                    string? expected = GetExpected();
                    bool revoked;
                    mock.Setup(m => m.TryLookup("k", out revoked)).Returns(expected);
                }
            }
            """);

        var report = await Dotnet(Tool, "migrate", "Tests");
        Assert.Contains("0 remaining", report);
        var migrated = File.ReadAllText(source);
        Assert.DoesNotContain("string? message;", migrated);
        Assert.DoesNotContain("string? shared;", migrated);
        Assert.DoesNotContain("bool revoked;", migrated);
        Assert.Contains("string? captured = \"bad\";", migrated);
        Assert.Contains("string? reused;", migrated);
        Assert.Contains("(string? moqParam0, out string? moqParam1) => { moqParam1 = default!; return false; }", migrated);
        Assert.Contains("string? moqResult = expected;", migrated);
        Assert.Contains("mock.Verify.TryValidate(\"b\", out _).Never();", migrated);

        var rerun = await Dotnet(Tool, "migrate", "Tests");
        Assert.Contains("0 fixes", rerun);
        Assert.Equal(migrated, File.ReadAllText(source));
    }

    [Fact]
    public async Task MigratesTaskResultsOnce()
    {
        var source = await CreateProject("Tests");
        File.WriteAllText(source, """
            using Moq;
            using System.Threading.Tasks;
            public interface IService { Task<int> CountAsync(); ValueTask<IChild> Find(int id); }
            public interface IChild { string Name { get; } void Save(); }
            class Tests
            {
                void Run(Mock<IService> mock)
                {
                    mock.Setup(x => x.CountAsync().Result).Returns(42);
                    mock.Setup(x => x.Find(1).Result.Name).Returns("Alice");
                    mock.Verify(x => x.Find(1).Result.Save(), Times.Once());
                    var other = Mock.Of<IService>(x => x.Find(2).Result.Name == "Bob");
                }
            }
            """);

        Assert.Contains("0 remaining", await Dotnet(Tool, "migrate", "Tests"));
        var migrated = File.ReadAllText(source);
        Assert.Contains("mock.CountAsync().Result = 42", migrated);
        Assert.Contains("mock.Find(1).Result.Name = \"Alice\"", migrated);
        Assert.Contains("mock.Verify.Find(1).Result.Save().Once()", migrated);
        Assert.Contains("x.Find(2).Result.Name.Get().Returns(\"Bob\")", migrated);
        Assert.Contains("0 fixes", await Dotnet(Tool, "migrate", "Tests"));
    }

    [Fact]
    public async Task PreservesSynchronousThrowsOnTaskAndValueTaskMembers()
    {
        var source = await CreateProject("Tests");
        File.WriteAllText(source, """
            using System;
            using System.IO;
            using System.Threading;
            using System.Threading.Tasks;
            using Moq;

            public interface IHttpRequest { Task<string> ReadFormAsync(CancellationToken cancellationToken = default); }
            public interface IAuthProvider { Task<string> Authenticate(string username, string password); }
            public interface ITokenCredential { ValueTask<string> GetTokenAsync(string scope, CancellationToken cancellationToken); ValueTask RefreshAsync(); }

            class Tests
            {
                void Safe(Mock<IHttpRequest> request, Mock<IAuthProvider> auth, Mock<ITokenCredential> credential)
                {
                    var expected = new InvalidDataException("bad-form");
                    request.Setup(r => r.ReadFormAsync(default)).Throws(expected);
                    request.Setup(r => r.ReadFormAsync(It.IsAny<CancellationToken>())).ThrowsAsync(expected);
                    auth.Setup(a => a.Authenticate("user", "pass"))
                        .Callback(() => { })
                        .Throws(new UnauthorizedAccessException("denied"));
                    auth.Setup(a => a.Authenticate(It.IsAny<string>(), It.IsAny<string>()))
                        .Throws((string u, string _) => new UnauthorizedAccessException(u));
                    credential.Setup(c => c.GetTokenAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                        .Throws(new InvalidOperationException("unavailable"));
                    credential.Setup(c => c.GetTokenAsync("async", It.IsAny<CancellationToken>()))
                        .ThrowsAsync<InvalidOperationException>();
                    credential.Setup(c => c.RefreshAsync()).Throws<InvalidOperationException>();
                    credential.SetupSequence(c => c.GetTokenAsync("seq", It.IsAny<CancellationToken>()))
                        .ReturnsAsync("ok")
                        .Throws(new InvalidOperationException("sync-step"))
                        .ThrowsAsync(new InvalidOperationException("async-step"));
                }
            }
            """);

        var report = await Dotnet(Tool, "migrate", "Tests");
        Assert.Contains("0 remaining", report);
        var migrated = File.ReadAllText(source);
        Assert.Contains("request.ReadFormAsync(Arg<global::System.Threading.CancellationToken>.Equal(default)).Returns(() => throw expected);", migrated);
        Assert.Contains("request.ReadFormAsync(Arg<CancellationToken>.Any).Throws(expected);", migrated);
        Assert.Contains("{ var moqException0 = new UnauthorizedAccessException(\"denied\"); auth.Authenticate(\"user\", \"pass\")", migrated);
        Assert.Contains(".Callback(() => { })", migrated);
        Assert.Contains(".Returns(() => throw moqException0); }", migrated);
        Assert.Contains("auth.Authenticate(Arg<string>.Any, Arg<string>.Any)", migrated);
        Assert.Contains(".Returns((string u, string _) => throw new UnauthorizedAccessException(u));", migrated);
        Assert.Contains("{ var moqException0 = new InvalidOperationException(\"unavailable\"); credential.GetTokenAsync(Arg<string>.Any, Arg<CancellationToken>.Any)", migrated);
        Assert.Contains("credential.GetTokenAsync(\"async\", Arg<CancellationToken>.Any)", migrated);
        Assert.Contains(".Throws<InvalidOperationException>();", migrated);
        Assert.Contains("credential.RefreshAsync().Returns(() => throw new InvalidOperationException());", migrated);
        Assert.Contains("{ var moqException0 = new InvalidOperationException(\"sync-step\"); credential.GetTokenAsync(\"seq\", Arg<CancellationToken>.Any)", migrated);
        Assert.Contains(".Returns(\"ok\")", migrated);
        Assert.Contains(".Then().Returns(() => throw moqException0)", migrated);
        Assert.Contains(".Then().Throws(new InvalidOperationException(\"async-step\")); }", migrated);
        Assert.Contains("0 fixes", await Dotnet(Tool, "migrate", "Tests"));
    }

    [Fact]
    public async Task ReportsUnsafeSynchronousTaskThrowsForManualMigration()
    {
        var source = await CreateProject("Tests");
        const string original = """
            using System;
            using System.Threading.Tasks;
            using Moq;

            public interface IService { Task<int> ReadAsync(); ValueTask<int> GetTokenAsync(); }

            class Tests
            {
                void Unsafe(Mock<IService> mock)
                {
                    var captured = mock.Setup(x => x.ReadAsync()).Throws(new InvalidOperationException("captured"));
                    Action deferred = () => mock.Setup(x => x.GetTokenAsync()).Throws(new InvalidOperationException("deferred"));
                    int n = 0;
                    mock.SetupSequence(x => x.ReadAsync()).ReturnsAsync(++n).Throws(new InvalidOperationException(n.ToString()));
                }
            }
            """;
        File.WriteAllText(source, original);

        var report = await Dotnet(2, Tool, "migrate", "Tests");
        Assert.Contains("MOQ100", report);
        Assert.Equal(original, File.ReadAllText(source));
    }

    [Fact]
    public async Task KeepsTypedDefaultsOnRealCallsAndMatchersOnSetups()
    {
        var source = await CreateProject("Tests");
        File.WriteAllText(source, """
            using Moq;
            using System.Net.Http;
            using System.Threading;

            public interface IService { void Send(CancellationToken token); }

            class Tests
            {
                void Run()
                {
                    using var client = new HttpClient();
                    _ = client.SendAsync(null!, It.IsAny<CancellationToken>());
                    var mock = new Mock<IService>();
                    mock.Setup(x => x.Send(It.IsAny<CancellationToken>()));
                }
            }
            """);

        var project = Path.Combine("Tests", "Tests.csproj");
        var report = await Dotnet(Tool, project);
        Assert.Contains("0 remaining", report);
        var migrated = File.ReadAllText(source);
        Assert.Contains("client.SendAsync(null!, default(CancellationToken))", migrated);
        Assert.Contains("mock.Send(Arg<CancellationToken>.Any)", migrated);

        var rerun = await Dotnet(Tool, project);
        Assert.Contains("0 fixes", rerun);
        Assert.Equal(migrated, File.ReadAllText(source));
    }

    [Fact]
    public async Task PreservesMultilineVerificationsAcrossRuns()
    {
        var source = await CreateProject("Tests");
        File.WriteAllText(source, """
            using Moq;
            using Moq.Protected;

            public abstract class Handler
            {
                protected abstract void Send(string uri, int id);
                public abstract void Process(int id, IKernel kernel, string prompt);
            }
            public interface IKernel { }

            class Tests
            {
                void Run(Mock<Handler> handler, IKernel kernel)
                {
                    handler.Protected().Verify(
                        "Send",
                        Times.Exactly(1), // One request.
                        ItExpr.Is<string>(uri =>
                            uri == "/items" // Expected URI.
                        ),
                        ItExpr.IsAny<int>());
                    handler.Verify(x => x.Process(
                        It.IsAny<int>(),
                        kernel, // Same instance.
                        It.IsAny<string>()), Times.Once());
                }
            }
            """);

        Assert.Contains("0 remaining", await Dotnet(Tool, "migrate", "Tests"));
        var migrated = File.ReadAllText(source);
        Assert.Contains("""
                    handler.Verify.Send(
                        Arg<string>.Is(uri =>
                            uri == "/items" // Expected URI.
                        ),
                        Arg<int>.Any) // One request.
                        .Exactly(1);
                    handler.Verify.Process(
                        Arg<int>.Any,
                        Arg<global::IKernel>.Equal(kernel), // Same instance.
                        Arg<string>.Any).Once();
            """, migrated);
        Assert.Contains("0 fixes", await Dotnet(Tool, "migrate", "Tests"));
        Assert.Equal(migrated, File.ReadAllText(source));
    }

    [Fact]
    public async Task SequenceMigrationIsStableWithMoq4StillReferenced()
    {
        var source = await CreateProject("Tests");
        File.WriteAllText(source, """
            using Moq;
            using System.Threading.Tasks;

            public interface IService { byte[] Read(); bool Ready { get; } Task<int> Fetch(); }
            class Tests
            {
                void Check(Mock<IService> mock)
                {
                    mock.SetupSequence(m => m.Read()).Returns(new byte[] { 42 });
                    mock.SetupSequence(m => m.Ready).Returns(false).Returns(true);
                    mock.SetupSequence(m => m.Fetch()).ReturnsAsync(1);
                }
            }
            """);

        Assert.Contains("0 remaining", await Dotnet(Tool, "migrate", "Tests"));
        var after = File.ReadAllText(source);
        Assert.Contains("mock.Read().Returns(new byte[] { 42 }).Then();", after);
        Assert.Contains("mock.Ready.Get().Returns(false).Then().Returns(true);", after);
        Assert.Contains("mock.Fetch().Returns(1).Then();", after);
        Assert.Contains("0 files, 0 fixes applied, 0 remaining", await Dotnet(Tool, "migrate", "Tests"));
        Assert.Equal(after, File.ReadAllText(source));
    }

    [Fact]
    public async Task PreservesCommentsBetweenSetupAndReturns()
    {
        var source = await CreateProject("Tests");
        File.WriteAllText(source, """
            using Moq;

            public interface IService { int Read(string key); }

            class Tests
            {
                void Check(Mock<IService> mock)
                {
                    mock.Setup(x => x.Read(It.IsAny<string>()))
                        // Use the key length as the default.
                        .Returns<string>(key => key.Length);
                    mock.Setup(x => x.Read("missing"))
                        // Missing keys have no value.
                        .Returns(0);
                }
            }
            """);

        var report = await Dotnet(Tool, "migrate", "Tests");
        Assert.Contains("0 remaining", report);
        Assert.Contains("""
                    mock.Read(Arg<string>.Any)
                        // Use the key length as the default.
                        .Returns(key => key.Length);
                    mock.Read("missing")
                        // Missing keys have no value.
                        .Returns(0);
            """, File.ReadAllText(source));
    }

    [Fact]
    public async Task PreservesCommentsAtRewrittenOperations()
    {
        var source = await CreateProject("Tests");
        File.WriteAllText(source, Service("""
                    mock.SetupAdd(m => m.Changed += It.IsAny<EventHandler>())
                        // Keep the subscription observable.
                        .Callback(() => { });
                    mock.SetupRemove(m => m.Changed -= It.IsAny<EventHandler>())
                        // Fail during removal.
                        .Throws(new InvalidOperationException());
                    mock
                        // Configure the lookup.
                        .Setup(m => m.Read("a"))
                        // Observe the call.
                        .Callback(() => { })
                        // Return the first result.
                        .Returns(1);
                    mock.Verify(m => m.Read("a"),
                        // Exactly one lookup.
                        Times.Once(),
                        // Explain the expected result.
                        "required");
                    mock.Setup(m => m.Child
                        // Read from the child.
                        .Read("a")).Returns(2);
                    mock.SetupProperty(m => m.Mode,
                        // Initial mode.
                        3);
                    var other = Mock.Of<IService>(s => s.Mode == 1
                        // Configure the first lookup.
                        && s.Read("a") == 1 &&
                        // Configure the second lookup.
                        s.Read("b") == 2);
                    mock.SetupSequence(m => m.Fetch())
                        // First attempt.
                        .ReturnsAsync(4)
                        // Second attempt.
                        .ThrowsAsync(new InvalidOperationException());
                    mock.Setup(m => m.Read(
                        // Match the key.
                        It.Is<string>(
                            // Reject empty keys.
                            key => key.Length > 0)))
                        .Returns(
                            // Return the fallback.
                            4);
                    mock
                        // No requests expected.
                        .Verify(m => m.Fetch(), Times.Never());
                    mock
                        // Check all verifiable setups.
                        .Verify();
                    mock.Setup(m => m.Mode)
                        // Override the initial mode.
                        .Returns(42);
                    mock.Setup(m => m.Read("x")).
                        // After the dot.
                        Returns(6);
                    mock.Setup(m => m.Read("y"))
                        .Returns<string>
                        // Compute the length.
                        (key => key.Length);
                    mock.Setup(m => m.Read("z"))
                        .Returns(7); // Last key.
                    mock.SetReturnsDefault<int>(
                        // Default for all integers.
                        15);
                    var invocations = mock
                        // Check the history.
                        .Invocations;
                    mock.Raise(m => m.Changed += null,
                        // Raise without data.
                        EventArgs.Empty);
                    mock.Setup(m => m.Read("x"))
                        .Returns( // Inline return value.
                            2);
            """));

        var report = await Dotnet(Tool, "migrate", "Tests");
        Assert.Contains(", 0 remaining", report);
        Assert.Equal(Service("""
                    mock.Changed
                        // Keep the subscription observable.
                        .OnSubscribe(() => { });
                    mock.Changed
                        // Fail during removal.
                        .OnUnsubscribe(() => throw new InvalidOperationException());
                    mock
                        // Configure the lookup.
                        .Read("a")
                        // Observe the call.
                        .Callback(() => { })
                        // Return the first result.
                        .Returns(1);
                    mock.Verify.Read("a")
                        // Exactly one lookup.
                        .Once(
                        // Explain the expected result.
                        "required");
                    mock.Child
                        // Read from the child.
                        .Read("a").Returns(2);
                    mock.Object.Mode =
                        // Initial mode.
                        3;
                    var other = Mock.Of<IService>(s => { s.Mode.Get().Returns(1);
                        // Configure the first lookup.
                        s.Read("a").Returns(1);
                        // Configure the second lookup.
                        s.Read("b").Returns(2); });
                    mock.Fetch()
                        // First attempt.
                        .Returns(4)
                        // Second attempt.
                        .Then().Throws(new InvalidOperationException());
                    mock.Read(
                        // Match the key.
                        Arg<string>.Is(
                            // Reject empty keys.
                            key => key.Length > 0)).Returns(
                            // Return the fallback.
                            4);
                    mock
                        // No requests expected.
                        .Verify.Fetch().Never();
                    global::Moq
                        // Check all verifiable setups.
                        .Verify.Called(mock);
                    mock.Mode.Get()
                        // Override the initial mode.
                        .Returns(42);
                    mock.Read("x").
                        // After the dot.
                        Returns(6);
                    mock.Read("y").Returns
                        // Compute the length.
                        (key => key.Length);
                    mock.Read("z").Returns(7); // Last key.
                    mock.DefaultValue.Register<int>(() =>
                        // Default for all integers.
                        15);
                    var invocations = mock
                        // Check the history.
                        .Sdk.Invocations;
                    mock.Changed.Raise(
                        // Raise without data.
                        EventArgs.Empty);
                    mock.Read("x").Returns( // Inline return value.
                            2);
            """), File.ReadAllText(source));

        static string Service(string body) => $$"""
            using System;
            using System.Threading.Tasks;
            using Moq;

            public interface IService
            {
                int Read(string key);
                int Mode { get; set; }
                IService Child { get; }
                Task<int> Fetch();
                event EventHandler Changed;
            }

            class Tests
            {
                void Run(Mock<IService> mock)
                {
            {{body}}
                }
            }
            """;
    }

    [Fact]
    public async Task FixesEmbeddedAttributeWithMoq5EvenWithoutLegacyCalls()
    {
        PackMoq5();
        var project = WriteProject("Tests", """<PackageReference Include="Moq" Version="5.0.0-fixture" />""", "", AttributeSource);
        await Dotnet("restore", project, "-p:NuGetAudit=false");

        var report = await Dotnet(Tool, "migrate", project);
        Assert.Contains("1 file, 1 fix applied, 0 remaining", report);
        Assert.Equal(AttributeSource.Replace("sealed class", "sealed partial class"),
            File.ReadAllText(Path.ChangeExtension(project, ".cs")));
        Assert.Contains("0 files, 0 fixes applied, 0 remaining", await Dotnet(Tool, "migrate", project));
    }

    [Fact]
    public async Task MigratesSingleClausePredicatesOnceWithAnUnresolvedContract()
    {
        var source = await CreateProject("Tests");
        // ICommandProvider comes from a projection missing from the migration workspace.
        File.WriteAllText(source, Service("""
                    var provider = Mock.Of<ICommandProvider>(model => model.Id == "test.provider");
                    var enabled = Mock.Of<IService>(model => model.Enabled);
                    var disabled = Mock.Of<IService>(model => !model.Enabled);
                    var match = Mock.Of<IService>(model => model.Child().Returns("key"));
            """));

        var report = await Dotnet(Tool, "migrate", "Tests", "--verbose");
        Assert.Contains("1 file, 4 fixes applied, 0 remaining", report);
        Assert.DoesNotContain("pass 2:", report);
        var expected = Service("""
                    var provider = Mock.Of<ICommandProvider>(model => model.Id.Get().Returns("test.provider"));
                    var enabled = Mock.Of<IService>(model => model.Enabled.Get().Returns(true));
                    var disabled = Mock.Of<IService>(model => model.Enabled.Get().Returns(false));
                    var match = Mock.Of<IService>(model => model.Child().Returns("key").Returns(true));
            """);
        Assert.Equal(expected, File.ReadAllText(source));

        Assert.Contains("0 files, 0 fixes applied, 0 remaining", await Dotnet(Tool, "migrate", "Tests"));
        Assert.Equal(expected, File.ReadAllText(source));

        static string Service(string body) => $$"""
            using Moq;

            public interface IService
            {
                bool Enabled { get; }
                IService Child();
                bool Returns(string key);
            }

            class Tests
            {
                void Check()
                {
            {{body}}
                }
            }
            """;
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
    public async Task MigratesOnlyAssignableNonvirtualFactoryProperties()
    {
        var source = await CreateProject("Tests");
        const string original = """
            using Moq;
            using System.Net.Http;

            public class Service
            {
                public virtual int Mode { get; set; }
                public bool Enabled { get; set; }
                public int Count { get; set; }
                public int ReadOnly { get; }
                public int Private { get; private set; }
                public int InitOnly { get; init; }
                public Service Child { get; set; } = null!;
                public virtual Service Other { get; } = null!;
            }

            class Tests
            {
                void Check(long value)
                {
                    var handler = Mock.Of<DelegatingHandler>(h => h.InnerHandler == Mock.Of<DelegatingHandler>());
                    var service = Mock.Of<Service>(s => s.Mode == 1 && !s.Enabled);
                    var readOnly = Mock.Of<Service>(s => s.Mode == 2 && s.ReadOnly == 3);
                    var inaccessible = Mock.Of<Service>(s => s.Private == 4);
                    var initOnly = Mock.Of<Service>(s => s.InitOnly == 5);
                    var narrowed = Mock.Of<Service>(s => s.Count == value);
                    var nonvirtualChild = Mock.Of<Service>(s => s.Child.Mode == 6);
                    var nestedSetter = Mock.Of<Service>(s => s.Other.Count == 7);
                }
            }
            """;
        File.WriteAllText(source, original);

        var report = await Dotnet(2, Tool, "migrate", "Tests");
        Assert.Contains("1 file, 2 fixes applied, 6 remaining", report);
        Assert.Contains("MOQ100", report);
        var expected = original
            .Replace("h.InnerHandler ==", "h.Object.InnerHandler =")
            .Replace("s.Mode == 1 && !s.Enabled", "{ s.Mode.Get().Returns(1); s.Object.Enabled = false; }");
        Assert.Equal(expected, File.ReadAllText(source));

        var rerun = await Dotnet(2, Tool, "migrate", "Tests");
        Assert.Contains("0 files, 0 fixes applied, 6 remaining", rerun);
        Assert.Equal(expected, File.ReadAllText(source));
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
    public async Task MigratesTransitiveMoq5ReferencesLikeDirectOnes()
    {
        PackMoq5();
        const string moq = """<PackageReference Include="Moq" Version="5.0.0-fixture" />""";
        const string library = """<ProjectReference Include="../Library/Library.csproj" />""";
        const string disableNullableAnalysis = "<Features>run-nullable-analysis=never</Features>";
        WriteProject("Library", moq, "", """
            using System.Threading.Tasks;
            public abstract class Provider
            {
                public virtual Task Adding(string id, string message) => Task.CompletedTask;
                public abstract Task<int> Invoking(string message);
                public abstract int Log(object value);
                public abstract int Add(int value);
                public abstract int Add(long value);
            }
            public interface IExtra { int Ping(); }
            """);
        const string legacy = """
            using Moq;
            class Tests
            {
                void Check(string input)
                {
                    var mock = new Mock<Provider>() { CallBase = true };
                    mock.Setup(x => x.Invoking(It.IsAny<string>())).ReturnsAsync(1);
                    mock.Setup(x => x.Log(It.IsAny<string>())).Returns(1);
                    mock.Verify(x => x.Invoking(It.IsAny<string>()), Times.Once);
                    mock.Verify(x => x.Adding(It.IsAny<string>(), It.Is<string>(m => m == input)), Times.Once);
                    mock.Verify(x => x.Adding(It.IsAny<string>(), It.IsAny<string>()), Times.Exactly(2));
                    mock.Verify(x => x.Add(1));
                    mock.Verify();
                    mock.Invocations.Clear();
                    var other = new Mock<Provider>();
                    other.As<IExtra>().Setup(x => x.Ping()).Returns(1);
                    var extra = Mock.Of<IExtra>(x => x.Ping() == 2);
                    var created = new MockRepository(MockBehavior.Strict).Create<IExtra>();
                }
            }
            """;
        string[] transitive =
        [
            WriteProject("Transitive", library, "", legacy),
            WriteProject("TransitiveWithoutNullableAnalysis", library, disableNullableAnalysis, legacy),
        ];
        string[] direct =
        [
            WriteProject("Direct", library + moq, "", legacy),
            WriteProject("DirectWithoutNullableAnalysis", library + moq, disableNullableAnalysis, legacy),
        ];
        File.WriteAllText(Path.Combine(directory.FullName, "All.slnx"), $"""
            <Solution>
              <Project Path="Library/Library.csproj" />
              {string.Concat(transitive.Concat(direct).Select(p => $"""<Project Path="{p}" />"""))}
            </Solution>
            """);
        await Dotnet("restore", "All.slnx", "-p:NuGetAudit=false");

        var report = await Dotnet(Tool, "migrate", "All.slnx");
        Assert.Contains("4 files, ", report);
        Assert.Contains(", 0 remaining", report);
        foreach (var project in transitive.Concat(direct))
        {
            var source = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(project)!, "*.cs"));
            Assert.Equal("""
                using Moq;
                class Tests
                {
                    void Check(string input)
                    {
                        var mock = new Mock<Provider>() { CallBase = true };
                        mock.Invoking(Arg<string>.Any).Returns(1);
                        mock.Log(Arg<object>.Is(value => value is null or string)).Returns(1);
                        mock.Verify.Invoking(Arg<string>.Any).Once();
                        mock.Verify.Adding(Arg<string>.Any, Arg<string>.Is(m => m == input)).Once();
                        mock.Verify.Adding(Arg<string>.Any, Arg<string>.Any).Exactly(2);
                        mock.Verify.Add(Arg<int>.Equal(1)).AtLeastOnce();
                        global::Moq.Verify.Called(mock);
                        mock.Sdk.Invocations.Clear();
                        var other = new Mock<Provider, IExtra>();
                        other.As<IExtra>().Ping().Returns(1);
                        var extra = Mock.Of<IExtra>(x => x.Ping().Returns(2));
                        var created = new MockRepository(MockBehavior.Strict).Of<IExtra>();
                    }
                }
                """, File.ReadAllText(source));
            Assert.DoesNotContain("<Compile", File.ReadAllText(project));
        }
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

    static string Metadata(string key) => typeof(MigrationTests).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == key).Value!;

    // Creates a package with the layout of Moq 5, whose targets add its sources to every project.
    void PackMoq5()
    {
        var feed = directory.CreateSubdirectory("feed").FullName;
        File.WriteAllText(Path.Combine(directory.FullName, "nuget.config"), """
            <configuration>
              <packageSources>
                <clear />
                <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
                <add key="fixture" value="feed" />
              </packageSources>
              <packageSourceMapping>
                <clear />
              </packageSourceMapping>
            </configuration>
            """);
        // Each run packs the current Moq with the same version, so do not share its cache.
        File.WriteAllText(Path.Combine(directory.FullName, "Directory.Build.props"), """
            <Project>
              <PropertyGroup>
                <RestorePackagesPath>$(MSBuildThisFileDirectory)packages</RestorePackagesPath>
              </PropertyGroup>
            </Project>
            """);

        using var package = ZipFile.Open(Path.Combine(feed, "Moq.5.0.0-fixture.nupkg"), ZipArchiveMode.Create);
        Write("Moq.nuspec", """
            <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
              <metadata>
                <id>Moq</id>
                <version>5.0.0-fixture</version>
                <authors>Moq</authors>
                <description>Moq</description>
                <dependencies><group targetFramework=".NETStandard2.0" /></dependencies>
              </metadata>
            </package>
            """);
        var assemblies = Path.GetDirectoryName(Metadata("MoqPath"))!;
        foreach (var name in new[] { "Moq.dll", "Moq.Sdk.dll" })
            package.CreateEntryFromFile(Path.Combine(assemblies, name), "lib/netstandard2.0/" + name);

        var sources = new DirectoryInfo(Metadata("MoqSources"));
        foreach (var file in new[] { "*.cs", "Moq.props", "Moq.targets" }.SelectMany(sources.GetFiles))
            package.CreateEntryFromFile(file.FullName, "buildTransitive/netstandard2.0/" + file.Name);

        void Write(string path, string content)
        {
            using var writer = new StreamWriter(package.CreateEntry(path).Open());
            writer.Write(content);
        }
    }

    string WriteProject(string name, string references, string properties, string source)
    {
        var folder = directory.CreateSubdirectory(name).FullName;
        File.WriteAllText(Path.Combine(folder, name + ".cs"), source);
        var project = Path.Combine(folder, name + ".csproj");
        File.WriteAllText(project, $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
                {properties}
              </PropertyGroup>
              <ItemGroup>{references}</ItemGroup>
            </Project>
            """);
        return project;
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
        // MSBuild nodes that outlive the command would keep its redirected output open.
        startInfo.Environment["MSBUILDDISABLENODEREUSE"] = "1";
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
