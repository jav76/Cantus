using Cantus.Client.Models;
using Cantus.Client.ViewModels;
using FluentAssertions;
using Xunit;

namespace Cantus.Client.Tests.ViewModels;

public sealed class VisualizerSceneDirectorTests
{
    private const string TRACK_ID = "spotify:track:4uLU6hMCjMI75M1A2tKUQC";
    private const float STEADY = 0.5f;

    [Theory]
    [InlineData(VisualizerStyle.Vortex, VisualizerScene.Vortex)]
    [InlineData(VisualizerStyle.Prism, VisualizerScene.Prism)]
    [InlineData(VisualizerStyle.Skyline, VisualizerScene.Skyline)]
    public void Start_FixedStyle_UsesThatSceneAndNeverSwitches(VisualizerStyle style, VisualizerScene expected)
    {
        // Arrange
        VisualizerSceneDirector director = new();
        director.Start(style, TRACK_ID);
        bool hasSwitched = false;

        // Act: far more kicks than Auto would wait, with the intensity swinging.
        for (int kick = 0; kick < 500; kick++)
        {
            hasSwitched |= director.OnKick(kick % 2 == 0 ? 0.1f : 0.9f);
        }

        // Assert
        hasSwitched.Should().BeFalse();
        director.Scene.Should().Be(expected);
    }

    [Fact]
    public void GetStartScene_SameTrackId_IsStable()
    {
        // Act
        VisualizerScene first = VisualizerSceneDirector.GetStartScene(TRACK_ID);
        VisualizerScene second = VisualizerSceneDirector.GetStartScene(new string(TRACK_ID.ToCharArray()));

        // Assert
        second.Should().Be(first);
    }

    [Theory]
    [InlineData("", VisualizerScene.Prism)]
    [InlineData("a", VisualizerScene.Prism)]
    [InlineData("foobar", VisualizerScene.Prism)]
    [InlineData("hello", VisualizerScene.Vortex)]
    [InlineData("abc", VisualizerScene.Skyline)]
    public void GetStartScene_KnownIds_FollowFnv1a(string trackId, VisualizerScene expected)
    {
        // Act / Assert: 32 bit FNV-1a gives 0x811C9DC5, 0xE40C292C, 0xBF9CF968, 0x4F9F2CAB and 0x1A47E90B.
        VisualizerSceneDirector.GetStartScene(trackId).Should().Be(expected);
    }

    [Fact]
    public void GetStartScene_ManyIds_ReachEveryScene()
    {
        // Arrange
        bool[] seen = new bool[3];

        // Act
        for (int i = 0; i < 30; i++)
        {
            seen[(int)VisualizerSceneDirector.GetStartScene($"track-{i}")] = true;
        }

        // Assert
        seen.Should().OnlyContain(isSeen => isSeen);
    }

    [Fact]
    public void GetStartScene_Null_IsVortex()
    {
        // Act / Assert
        VisualizerSceneDirector.GetStartScene(null).Should().Be(VisualizerScene.Vortex);
    }

    [Fact]
    public void Start_Auto_UsesTheHashScene()
    {
        // Arrange
        VisualizerSceneDirector director = new();

        // Act
        director.Start(VisualizerStyle.Auto, TRACK_ID);

        // Assert
        director.Scene.Should().Be(VisualizerSceneDirector.GetStartScene(TRACK_ID));
    }

    [Fact]
    public void OnKick_After64KicksAndIntensityShift_Switches()
    {
        // Arrange
        VisualizerSceneDirector director = new();
        director.Start(VisualizerStyle.Auto, TRACK_ID);
        VisualizerScene start = director.Scene;
        for (int kick = 0; kick < VisualizerSceneDirector.MIN_ONSETS_PER_SCENE; kick++)
        {
            director.OnKick(STEADY).Should().BeFalse();
        }

        // Act: the music gets clearly louder.
        bool hasSwitched = director.OnKick(STEADY + VisualizerSceneDirector.INTENSITY_SHIFT + 0.01f);

        // Assert
        hasSwitched.Should().BeTrue();
        director.Scene.Should().Be(Next(start));
    }

    [Fact]
    public void OnKick_After160Kicks_SwitchesWithoutShift()
    {
        // Arrange
        VisualizerSceneDirector director = new();
        director.Start(VisualizerStyle.Auto, TRACK_ID);
        VisualizerScene start = director.Scene;
        int switchedAt = 0;

        // Act
        for (int kick = 1; kick <= VisualizerSceneDirector.MAX_ONSETS_PER_SCENE && switchedAt == 0; kick++)
        {
            if (director.OnKick(STEADY))
            {
                switchedAt = kick;
            }
        }

        // Assert
        switchedAt.Should().Be(VisualizerSceneDirector.MAX_ONSETS_PER_SCENE);
        director.Scene.Should().Be(Next(start));
    }

    [Fact]
    public void OnKick_Under64Kicks_NeverSwitches()
    {
        // Arrange
        VisualizerSceneDirector director = new();
        director.Start(VisualizerStyle.Auto, TRACK_ID);
        VisualizerScene start = director.Scene;
        bool hasSwitched = false;

        // Act: the intensity swings from the first kick on.
        for (int kick = 1; kick < VisualizerSceneDirector.MIN_ONSETS_PER_SCENE; kick++)
        {
            hasSwitched |= director.OnKick(kick % 2 == 0 ? 0.1f : 0.9f);
        }

        // Assert
        hasSwitched.Should().BeFalse();
        director.Scene.Should().Be(start);
    }

    [Fact]
    public void OnKick_AfterASwitch_CountsFromZeroAgainstTheNewIntensity()
    {
        // Arrange: switch once on the kick limit.
        VisualizerSceneDirector director = new();
        director.Start(VisualizerStyle.Auto, TRACK_ID);
        for (int kick = 0; kick < VisualizerSceneDirector.MAX_ONSETS_PER_SCENE; kick++)
        {
            director.OnKick(STEADY);
        }

        VisualizerScene second = director.Scene;
        bool hasSwitched = false;

        // Act: a different level from before, but steady for the new scene.
        for (int kick = 0; kick < VisualizerSceneDirector.MAX_ONSETS_PER_SCENE - 1; kick++)
        {
            hasSwitched |= director.OnKick(0.9f);
        }

        // Assert
        hasSwitched.Should().BeFalse();
        director.Scene.Should().Be(second);
    }

    [Fact]
    public void OnKick_ThreeSwitches_WrapBackToTheStartScene()
    {
        // Arrange
        VisualizerSceneDirector director = new();
        director.Start(VisualizerStyle.Auto, TRACK_ID);
        VisualizerScene start = director.Scene;

        // Act
        for (int kick = 0; kick < 3 * VisualizerSceneDirector.MAX_ONSETS_PER_SCENE; kick++)
        {
            director.OnKick(STEADY);
        }

        // Assert
        director.Scene.Should().Be(start);
    }

    [Fact]
    public void Start_Again_ForgetsTheKicksCountedSoFar()
    {
        // Arrange
        VisualizerSceneDirector director = new();
        director.Start(VisualizerStyle.Auto, TRACK_ID);
        for (int kick = 0; kick < VisualizerSceneDirector.MAX_ONSETS_PER_SCENE - 1; kick++)
        {
            director.OnKick(STEADY);
        }

        // Act
        director.Start(VisualizerStyle.Auto, TRACK_ID);
        bool hasSwitched = director.OnKick(STEADY);

        // Assert
        hasSwitched.Should().BeFalse();
        director.Scene.Should().Be(VisualizerSceneDirector.GetStartScene(TRACK_ID));
    }

    private static VisualizerScene Next(VisualizerScene scene) => scene switch
    {
        VisualizerScene.Vortex => VisualizerScene.Prism,
        VisualizerScene.Prism => VisualizerScene.Skyline,
        _ => VisualizerScene.Vortex,
    };
}
