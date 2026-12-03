using MultiVRC.Core;
using Xunit;

namespace MultiVRC.Core.Tests;

/// <summary>Which program an instance starts, and how a template update changes it.</summary>
public sealed class LaunchExecutableTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "multivrc-exe-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly LauncherPaths _paths;
    private readonly Library _library;

    public LaunchExecutableTests()
    {
        _paths = new LauncherPaths(Path.Combine(_root, "launcher"));
        _paths.EnsureCreated();
        _library = new Library(_paths, new HttpClient());
    }

    private Build FakeBuild()
    {
        var folder = Path.Combine(_root, "steam-build");
        Directory.CreateDirectory(Path.Combine(folder, "VRChat_Data"));
        foreach (var exe in new[] { "VRChat.exe", "launch.exe", "start_protected_game.exe", "VRChatBE.exe" })
            File.WriteAllText(Path.Combine(folder, exe), "exe");
        return _library.ImportFolder(folder, "Test build", "2026.4");
    }

    [Fact]
    public async Task An_official_instance_always_starts_through_launch_exe()
    {
        var instance = await _library.CreateInstanceAsync("Official", FakeBuild().Id, null);
        using var runner = new GameRunner(_library, new PrefixIsolation(_paths, Path.Combine(_root, "Pictures")), simulate: true);

        Assert.Equal("launch.exe", runner.ExecutableOf(instance));
        instance.Executable = "start_protected_game.exe";
        Assert.Equal("launch.exe", runner.ExecutableOf(instance));
        Assert.True(GameRunner.StartsAntiCheat("launch.exe"));
        Assert.False(GameRunner.StartsAntiCheat("VRChatBE.exe"));
    }

    [Fact]
    public async Task A_modded_instance_follows_its_templates_executable_and_arguments_after_an_update()
    {
        var template = new Template
        {
            Id = "server", Name = "Server", Kind = InstanceKind.Modded, Version = "1",
            Executable = "VRChatBE.exe", Arguments = ["--old-flag"],
        };
        _library.SaveTemplate(template);
        var build = FakeBuild();
        var instance = await _library.CreateInstanceAsync("Modded", build.Id, template);
        instance.Arguments.Add("--mine");
        using var runner = new GameRunner(_library, new PrefixIsolation(_paths, Path.Combine(_root, "Pictures")), simulate: true);
        Assert.Equal("VRChatBE.exe", runner.ExecutableOf(instance));

        // The server changes the template: launching already uses the new program...
        template.Executable = "launch.exe";
        template.Arguments = ["--new-flag"];
        template.Version = "2";
        _library.SaveTemplate(template);
        Assert.Equal("launch.exe", runner.ExecutableOf(instance));

        // ...and the update writes it, and the new arguments, into the instance, keeping the player's own.
        await _library.SwitchBuildAsync(instance, build.Id, template);
        var saved = _library.FindInstance(instance.Id)!;
        Assert.Equal("launch.exe", saved.Executable);
        Assert.Equal(["--mine", "--new-flag"], saved.Arguments);
    }

    [Fact]
    public async Task A_session_watches_the_game_under_any_name_in_its_folder_but_not_the_launchers()
    {
        var instance = await _library.CreateInstanceAsync("Modded", FakeBuild().Id,
            new Template { Id = "s", Name = "S", Kind = InstanceKind.Modded, Executable = "launch.exe" });
        using var runner = new GameRunner(_library, new PrefixIsolation(_paths, Path.Combine(_root, "Pictures")), simulate: true);

        var names = runner.GameNamesOf(instance);
        Assert.Contains("VRChatBE", names);
        Assert.Contains("VRChat", names);
        Assert.DoesNotContain("launch", names);
        Assert.DoesNotContain("start_protected_game", names);
    }

    public void Dispose() => FileLinks.DeleteTree(_root);
}
