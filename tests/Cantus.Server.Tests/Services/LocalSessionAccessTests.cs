using Cantus.Infrastructure.Sessions;
using Cantus.Server.Services;
using Cantus.Server.Tests.TestSupport;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Cantus.Server.Tests.Services;

/// <summary>What a starting server decides, saves and logs about the join code.</summary>
public sealed class LocalSessionAccessTests : IDisposable
{
    private const string OPERATOR_CODE = "operator-code";

    private readonly CantusWebApplicationFactory _factory = new();

    private string CodeFile => Path.Combine(Path.GetDirectoryName(_factory.DatabasePath)!, GeneratedJoinCode.FILE_NAME);

    public void Dispose() => _factory.Dispose();

    [Fact]
    public void FirstStart_CreatesSavesAndLogsACode_AndARestartKeepsIt()
    {
        (LocalSessionOptions first, string firstLog) = Start();

        first.Enabled.Should().BeTrue();
        first.JoinCode.Should().MatchRegex($"^[A-HJKMNP-Z2-9]{{{GeneratedJoinCode.LENGTH}}}$");
        File.ReadAllText(CodeFile).Trim().Should().Be(first.JoinCode);
        firstLog.Should().Contain($"Join code: {first.JoinCode}");

        (LocalSessionOptions second, string secondLog) = Start();

        second.JoinCode.Should().Be(first.JoinCode);
        secondLog.Should().Contain($"Join code: {first.JoinCode}", "a new container starts with an empty log");
    }

    [Fact]
    public void TheSavedCode_IsReadableOnlyByTheServersUser()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Start();

        File.GetUnixFileMode(CodeFile).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    [Theory]
    [InlineData("false")]
    [InlineData("true")]
    public void ACodeSetByTheOperator_IsUsedAndNeitherSavedNorLogged(string allowWithoutJoinCode)
    {
        (LocalSessionOptions options, string log) = Start(
            ("LocalSessions:JoinCode", OPERATOR_CODE),
            ("LocalSessions:AllowWithoutJoinCode", allowWithoutJoinCode));

        options.JoinCode.Should().Be(OPERATOR_CODE);
        File.Exists(CodeFile).Should().BeFalse();
        log.Should().NotContain(OPERATOR_CODE).And.NotContain("Join code:");
    }

    [Fact]
    public void AllowWithoutJoinCode_NeedsNoCodeAndCreatesNone()
    {
        (LocalSessionOptions options, string log) = Start(("LocalSessions:AllowWithoutJoinCode", "true"));

        options.RequiresJoinCode.Should().BeFalse();
        File.Exists(CodeFile).Should().BeFalse();
        log.Should().Contain("[Warning] LocalSessions__AllowWithoutJoinCode is true");
    }

    [Fact]
    public void TurnedOff_StaysOffAndWarnsAboutWhatItBlocks()
    {
        (LocalSessionOptions options, string log) = Start(("LocalSessions:Enabled", "false"));

        options.Enabled.Should().BeFalse();
        File.Exists(CodeFile).Should().BeFalse();
        log.Should().Contain("[Warning] LocalSessions__Enabled is false").And.Contain("the only way to sign in");
    }

    [Theory]
    [InlineData("")]
    [InlineData("short")]
    public void AnUnusableSavedCode_IsReplaced(string saved)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(CodeFile)!);
        File.WriteAllText(CodeFile, saved);

        (LocalSessionOptions options, _) = Start();

        options.JoinCode.Should().HaveLength(GeneratedJoinCode.LENGTH);
        File.ReadAllText(CodeFile).Trim().Should().Be(options.JoinCode);
    }

    [Fact]
    public void WhenTheCodeCannotBeSaved_StartupFailsAndSaysWhatToDo()
    {
        Directory.CreateDirectory(CodeFile);

        Action start = () => Start();

        start.Should().Throw<InvalidOperationException>().WithMessage("*LocalSessions__JoinCode*");
    }

    private (LocalSessionOptions Options, string Log) Start(params (string Key, string? Value)[] settings)
    {
        CapturingLoggerProvider log = new();
        using WebApplicationFactory<Program> server = _factory.WithWebHostBuilder(builder =>
        {
            foreach ((string key, string? value) in settings)
            {
                builder.UseSetting(key, value);
            }

            builder.ConfigureTestServices(services => services.AddSingleton<ILoggerProvider>(log));
        });
        using HttpClient client = server.CreateClient();
        return (server.Services.GetRequiredService<IOptions<LocalSessionOptions>>().Value, log.Logger.AllText);
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public CapturingLogger<LocalSessionAccessTests> Logger { get; } = new();

        public ILogger CreateLogger(string categoryName) => Logger;

        public void Dispose()
        {
        }
    }
}
