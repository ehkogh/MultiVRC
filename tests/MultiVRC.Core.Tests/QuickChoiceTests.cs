using MultiVRC.Core;
using Xunit;

namespace MultiVRC.Core.Tests;

/// <summary>How an instance picked from the tray starts: VR with SteamVR up, else as last time.</summary>
public sealed class QuickChoiceTests
{
    private static readonly TemplatePlayMode Desktop = new() { Label = "Desktop", Id = "desktop", Arguments = ["--no-vr"] };
    private static readonly TemplatePlayMode Plain = new() { Label = "Without mods" };

    private static Instance Last(LaunchMode mode, TemplatePlayMode? play) =>
        new() { Id = "i", Name = "I", BuildId = "b", LastLaunchMode = mode, LastPlayMode = play is null ? null : GameRunner.PlayModeKey(play) };

    [Fact]
    public void Without_SteamVR_it_starts_the_way_it_last_did()
    {
        Assert.Equal((LaunchMode.Desktop, (TemplatePlayMode?)null), GameRunner.QuickChoice(Last(LaunchMode.Desktop, null), [], steamVR: false));
        Assert.Same(Desktop, GameRunner.QuickChoice(Last(LaunchMode.Normal, Desktop), [Desktop, Plain], steamVR: false).Play);
        Assert.Same(Plain, GameRunner.QuickChoice(Last(LaunchMode.Normal, Plain), [Desktop, Plain], steamVR: false).Play);
    }

    [Fact]
    public void With_SteamVR_it_starts_in_VR_keeping_a_play_mode_that_isnt_desktop()
    {
        Assert.Equal(LaunchMode.Normal, GameRunner.QuickChoice(Last(LaunchMode.Desktop, null), [], steamVR: true).Mode);
        Assert.Null(GameRunner.QuickChoice(Last(LaunchMode.Normal, Desktop), [Desktop, Plain], steamVR: true).Play);
        Assert.Same(Plain, GameRunner.QuickChoice(Last(LaunchMode.Normal, Plain), [Desktop, Plain], steamVR: true).Play);
    }

    [Fact]
    public void A_play_mode_the_template_dropped_falls_back_to_plain_play()
    {
        Assert.Null(GameRunner.QuickChoice(Last(LaunchMode.Normal, Desktop), [Plain], steamVR: false).Play);
    }
}
