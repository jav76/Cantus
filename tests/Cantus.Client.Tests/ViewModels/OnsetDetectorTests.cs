using Cantus.Client.ViewModels;
using FluentAssertions;
using Xunit;

namespace Cantus.Client.Tests.ViewModels;

public sealed class OnsetDetectorTests
{
    private const int BAND_COUNT = 48;
    private const int SNARE_FIRST = 15;
    private const int SNARE_LAST = 41;
    private const float QUIET = 0.2f;
    private const float LOUD = 0.6f;
    private const long FRAME_MS = 33;

    [Fact]
    public void Push_StepAboveFloor_FiresOnce()
    {
        // Arrange
        OnsetDetector detector = new(0, 10, 0.03f, 150, 0f);
        float[] quiet = Filled(QUIET);
        float[] loud = Filled(LOUD);
        int onsets = 0;
        float strength = 0f;
        long now = 0;

        // Act
        for (int i = 0; i < 10; i++, now += FRAME_MS)
        {
            onsets += detector.Push(quiet, quiet, now, true, out _) ? 1 : 0;
        }

        if (detector.Push(loud, quiet, now, true, out float stepStrength))
        {
            onsets++;
            strength = stepStrength;
        }

        now += FRAME_MS;
        for (int i = 0; i < 10; i++, now += FRAME_MS)
        {
            onsets += detector.Push(loud, loud, now, true, out _) ? 1 : 0;
        }

        // Assert
        onsets.Should().Be(1);
        strength.Should().BeInRange(OnsetDetector.MIN_STRENGTH, 1f);
    }

    [Fact]
    public void Push_SteadyLevel_NeverFires()
    {
        // Arrange
        OnsetDetector detector = new(0, 10, 0.03f, 150, 0f);
        float[] steady = Filled(LOUD);
        int onsets = 0;

        // Act
        for (long now = 0; now <= 5000; now += FRAME_MS)
        {
            onsets += detector.Push(steady, steady, now, true, out _) ? 1 : 0;
        }

        // Assert
        onsets.Should().Be(0);
    }

    [Fact]
    public void Push_WithinRefractory_DoesNotFireAgain()
    {
        // Arrange: the control differs only in its shorter refractory time.
        OnsetDetector detector = new(0, 10, 0.03f, 150, 0f);
        OnsetDetector control = new(0, 10, 0.03f, 50, 0f);
        float[] quiet = Filled(QUIET);
        float[] loud = Filled(LOUD);
        float[] louder = Filled(1f);

        // Act
        bool first = detector.Push(loud, quiet, 1000, true, out _);
        bool second = detector.Push(louder, quiet, 1100, true, out float secondStrength);
        control.Push(loud, quiet, 1000, true, out _);
        bool controlSecond = control.Push(louder, quiet, 1100, true, out _);

        // Assert
        first.Should().BeTrue();
        second.Should().BeFalse();
        secondStrength.Should().Be(0f);
        controlSecond.Should().BeTrue();
    }

    [Fact]
    public void Push_NarrowStepWithBreadthRequired_DoesNotFire()
    {
        // Arrange: 27 bands at breadth 0.45 need 13 rising bands, and only 6 rise.
        OnsetDetector detector = new(SNARE_FIRST, SNARE_LAST, 0.025f, 120, 0.45f);
        float[] quiet = Filled(QUIET);
        float[] narrow = Filled(QUIET);
        Array.Fill(narrow, 1f, SNARE_FIRST, 6);

        // Act
        bool fired = detector.Push(narrow, quiet, 1000, true, out float strength);

        // Assert
        fired.Should().BeFalse();
        strength.Should().Be(0f);
    }

    [Fact]
    public void Push_BroadStep_Fires()
    {
        // Arrange: 13 of the 27 bands rise, which is just over the 0.45 breadth.
        OnsetDetector detector = new(SNARE_FIRST, SNARE_LAST, 0.025f, 120, 0.45f);
        float[] quiet = Filled(QUIET);
        float[] broad = Filled(QUIET);
        Array.Fill(broad, LOUD, SNARE_FIRST, 13);

        // Act
        bool fired = detector.Push(broad, quiet, 1000, true, out float strength);

        // Assert
        fired.Should().BeTrue();
        strength.Should().BeInRange(OnsetDetector.MIN_STRENGTH, 1f);
    }

    [Fact]
    public void Push_CanFireFalse_RecordsHistoryButDoesNotFire()
    {
        // Arrange
        OnsetDetector muted = new(0, 10, 0.03f, 150, 0f);
        OnsetDetector fresh = new(0, 10, 0.03f, 150, 0f);
        float[] quiet = Filled(QUIET);
        float[] loud = Filled(LOUD);
        int mutedOnsets = 0;
        long now = 0;

        // Act: the same rise on every frame, heard but not reported.
        for (int i = 0; i < 20; i++, now += FRAME_MS)
        {
            mutedOnsets += muted.Push(loud, quiet, now, false, out _) ? 1 : 0;
        }

        now += 200;
        bool afterHistory = muted.Push(loud, quiet, now, true, out _);
        bool withoutHistory = fresh.Push(loud, quiet, now, true, out _);

        // Assert: an equal rise is no louder than the history, so only the fresh detector fires.
        mutedOnsets.Should().Be(0);
        afterHistory.Should().BeFalse();
        withoutHistory.Should().BeTrue();
    }

    [Fact]
    public void Push_HistoryOlderThanTheWindow_IsForgotten()
    {
        // Arrange
        OnsetDetector detector = new(0, 10, 0.03f, 150, 0f);
        float[] quiet = Filled(QUIET);
        float[] loud = Filled(LOUD);
        long now = 0;
        for (int i = 0; i < 20; i++, now += FRAME_MS)
        {
            detector.Push(loud, quiet, now, false, out _);
        }

        // Act
        bool fired = detector.Push(loud, quiet, now + OnsetDetector.HISTORY_MS + 100, true, out _);

        // Assert
        fired.Should().BeTrue();
    }

    [Fact]
    public void Push_JitterBelowTheNoiseFloor_NeverFires()
    {
        // Arrange: the control differs only in having no noise floor.
        const float NOISE_FLOOR = 0.08f;
        OnsetDetector detector = new(42, 47, 0.02f, 80, 0f, NOISE_FLOOR);
        OnsetDetector control = new(42, 47, 0.02f, 80, 0f);
        float[] low = Filled(0.03f);
        float[] high = Filled(0.079f);
        int onsets = 0;
        int controlOnsets = 0;

        // Act: mostly low, with a jump towards the floor every tenth frame.
        long now = 0;
        for (int i = 0; i < 300; i++, now += FRAME_MS)
        {
            float[] raw = i % 10 == 9 ? high : low;
            onsets += detector.Push(raw, low, now, true, out _) ? 1 : 0;
            controlOnsets += control.Push(raw, low, now, true, out _) ? 1 : 0;
        }

        // Assert
        controlOnsets.Should().BePositive();
        onsets.Should().Be(0);
    }

    [Fact]
    public void Push_StepFromBelowTheNoiseFloor_CountsOnlyTheRiseAboveIt()
    {
        // Arrange
        const float NOISE_FLOOR = 0.08f;
        OnsetDetector detector = new(0, 10, 0.03f, 150, 0f, NOISE_FLOOR);

        // Act
        bool fired = detector.Push(Filled(LOUD), Filled(0.03f), 1000, true, out _);
        bool firedBelow = detector.Push(Filled(NOISE_FLOOR + 0.02f), Filled(0f), 3000, true, out _);

        // Assert
        fired.Should().BeTrue();
        firedBelow.Should().BeFalse("0.02 over the floor is under the 0.03 flux floor");
    }

    private static float[] Filled(float level)
    {
        float[] bands = new float[BAND_COUNT];
        Array.Fill(bands, level);
        return bands;
    }
}
