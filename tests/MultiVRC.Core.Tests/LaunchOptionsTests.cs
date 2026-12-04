using MultiVRC.Core;
using Xunit;

namespace MultiVRC.Core.Tests;

/// <summary>Steam-style launch options: variables and wrappers before %command%, arguments after.</summary>
public sealed class LaunchOptionsTests
{
    private static string? Env(string name) => name switch { "HOME" => "/home/me", _ => null };

    [Fact]
    public void A_players_proton_line_sets_variables_and_arguments()
    {
        var options = LaunchOptions.Parse(
            """WINEDLLOVERRIDES="version=n,b" VR_OVERRIDE=/run/host/usr/lib64/xrizer/runtime  %command%  --enable-avpro-in-proton""", Env);

        Assert.Equal("version=n,b", options.Environment["WINEDLLOVERRIDES"]);
        Assert.Equal("/run/host/usr/lib64/xrizer/runtime", options.Environment["VR_OVERRIDE"]);
        Assert.Empty(options.Wrapper);
        Assert.Equal(["--enable-avpro-in-proton"], options.Arguments);
    }

    [Fact]
    public void Wrappers_quotes_and_variables_work_as_in_a_shell()
    {
        var options = LaunchOptions.Parse("""PROTON_LOG=1 gamemoderun mangohud --dlsym %command% --profile '$HOME' "${HOME}/vr" \--x""", Env);

        Assert.Equal("1", options.Environment["PROTON_LOG"]);
        Assert.Equal(["gamemoderun", "mangohud", "--dlsym"], options.Wrapper);
        Assert.Equal(["--profile", "$HOME", "/home/me/vr", "--x"], options.Arguments);
    }

    [Fact]
    public void Without_command_everything_is_an_argument()
    {
        Assert.Equal(["--no-vr", "FOO=1"], LaunchOptions.Parse("--no-vr FOO=1", Env).Arguments);
        Assert.True(LaunchOptions.Parse("   ", Env).IsEmpty);
        // A quoted "%command%" is just text.
        Assert.Equal(["%command%"], LaunchOptions.Parse("\"%command%\"", Env).Arguments);
    }
}
