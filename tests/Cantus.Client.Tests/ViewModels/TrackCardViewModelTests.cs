using System;
using Cantus.Client.Icons;
using Cantus.Client.Models;
using Cantus.Client.Services;
using Cantus.Client.Tests.Services;
using Cantus.Client.ViewModels;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.UI.Xaml;
using Xunit;

namespace Cantus.Client.Tests.ViewModels;

public sealed class TrackCardViewModelTests
{
    private static readonly TimeSpan REVEAL_DELAY = TimeSpan.FromMilliseconds(TrackCardViewModel.REVEAL_DELAY_MS);
    private static readonly TimeSpan HIDE_DELAY = TimeSpan.FromMilliseconds(TrackCardViewModel.HIDE_DELAY_MS);
    private static readonly TimeSpan JUST_UNDER = TimeSpan.FromMilliseconds(1);

    [Fact]
    public void NewDevice_IsPinnedWithTheCardShownAndNoHandle()
    {
        // Arrange & Act
        Fixture fixture = new();

        // Assert
        fixture.Card.Mode.Should().Be(TrackCardMode.Pinned);
        fixture.Card.IsCardShown.Should().BeTrue();
        fixture.Card.IsRevealed.Should().BeFalse();
        fixture.Card.HandleVisibility.Should().Be(Visibility.Collapsed);
        fixture.Card.DismissLayerVisibility.Should().Be(Visibility.Collapsed);
        fixture.Card.PinIcon.Should().Be(CantusIconKind.Pinned);
    }

    [Fact]
    public void SavedAutoHide_StartsHiddenBehindTheHandle()
    {
        // Arrange & Act
        Fixture fixture = new(TrackCardMode.AutoHide);

        // Assert
        fixture.Card.IsCardShown.Should().BeFalse();
        fixture.Card.HandleVisibility.Should().Be(Visibility.Visible);
        fixture.Card.PinIcon.Should().Be(CantusIconKind.AutoHide);
    }

    [Fact]
    public void TogglePin_SavesTheModeForTheNextLaunch()
    {
        // Arrange
        Fixture fixture = new();

        // Act
        fixture.Card.TogglePin();

        // Assert
        fixture.Preferences.TrackCardMode.Should().Be(TrackCardMode.AutoHide);
        new TrackCardViewModel(fixture.Preferences).Mode.Should().Be(TrackCardMode.AutoHide);
    }

    [Fact]
    public void TogglePin_ToAutoHideWithThePointerOnTheCard_StaysOutUntilThePointerLeaves()
    {
        // Arrange
        Fixture fixture = new();
        fixture.Card.EnterCard();

        // Act
        fixture.Card.TogglePin();

        // Assert
        fixture.Card.IsRevealed.Should().BeTrue();
        fixture.Card.LeaveCard();
        fixture.Time.Advance(HIDE_DELAY);
        fixture.Card.IsCardShown.Should().BeFalse();
    }

    [Fact]
    public void TogglePin_ToAutoHideFromTheKeyboardWithThePointerElsewhere_HidesAtOnce()
    {
        // Arrange
        Fixture fixture = new();

        // Act
        fixture.Card.TogglePin();

        // Assert
        fixture.Card.IsCardShown.Should().BeFalse();
    }

    [Fact]
    public void TogglePin_BackToPinned_ShowsTheCardAndDropsTheDismissLayer()
    {
        // Arrange
        Fixture fixture = new(TrackCardMode.AutoHide);
        fixture.Card.Reveal();

        // Act
        fixture.Card.TogglePin();

        // Assert
        fixture.Card.IsCardShown.Should().BeTrue();
        fixture.Card.IsRevealed.Should().BeFalse();
        fixture.Card.DismissLayerVisibility.Should().Be(Visibility.Collapsed);
        fixture.Card.HandleVisibility.Should().Be(Visibility.Collapsed);
    }

    [Fact]
    public void HoveringTheHandle_RevealsAfterTheRevealDelay()
    {
        // Arrange
        Fixture fixture = new(TrackCardMode.AutoHide);

        // Act
        fixture.Card.EnterHandle();
        fixture.Time.Advance(REVEAL_DELAY - JUST_UNDER);
        bool revealedEarly = fixture.Card.IsRevealed;
        fixture.Time.Advance(JUST_UNDER);

        // Assert
        revealedEarly.Should().BeFalse();
        fixture.Card.IsRevealed.Should().BeTrue();
        fixture.Card.DismissLayerVisibility.Should().Be(Visibility.Visible);
    }

    [Fact]
    public void PassingOverTheHandle_DoesNotReveal()
    {
        // Arrange
        Fixture fixture = new(TrackCardMode.AutoHide);

        // Act
        fixture.Card.EnterHandle();
        fixture.Time.Advance(REVEAL_DELAY - JUST_UNDER);
        fixture.Card.LeaveHandle();
        fixture.Time.Advance(REVEAL_DELAY);

        // Assert
        fixture.Card.IsRevealed.Should().BeFalse();
    }

    [Fact]
    public void LeavingTheCard_HidesAfterTheHideDelay()
    {
        // Arrange
        Fixture fixture = CreateRevealedByHover();

        // Act
        fixture.Card.LeaveCard();
        fixture.Time.Advance(HIDE_DELAY - JUST_UNDER);
        bool hiddenEarly = !fixture.Card.IsRevealed;
        fixture.Time.Advance(JUST_UNDER);

        // Assert
        hiddenEarly.Should().BeFalse();
        fixture.Card.IsRevealed.Should().BeFalse();
    }

    [Fact]
    public void ComingBackWithinTheHideDelay_KeepsTheCardOut()
    {
        // Arrange
        Fixture fixture = CreateRevealedByHover();
        fixture.Card.LeaveCard();
        fixture.Time.Advance(HIDE_DELAY - JUST_UNDER);

        // Act
        fixture.Card.EnterCard();
        fixture.Time.Advance(HIDE_DELAY);

        // Assert
        fixture.Card.IsRevealed.Should().BeTrue();
    }

    [Fact]
    public void MovingFromTheHandleOntoTheCard_KeepsTheCardOut()
    {
        // Arrange
        Fixture fixture = new(TrackCardMode.AutoHide);
        fixture.Card.EnterHandle();
        fixture.Time.Advance(REVEAL_DELAY);

        // Act
        fixture.Card.LeaveHandle();
        fixture.Card.EnterCard();
        fixture.Time.Advance(HIDE_DELAY);

        // Assert
        fixture.Card.IsRevealed.Should().BeTrue();
    }

    [Fact]
    public void AFlyoutOrDialogStillOpen_KeepsTheCardOutUntilItCloses()
    {
        // Arrange
        Fixture fixture = CreateRevealedByHover();
        bool isDialogOpen = true;
        fixture.Card.IsHeldElsewhere = () => isDialogOpen;

        // Act
        fixture.Card.LeaveCard();
        fixture.Time.Advance(HIDE_DELAY * 3);
        bool heldOpen = fixture.Card.IsRevealed;
        isDialogOpen = false;
        fixture.Time.Advance(HIDE_DELAY);

        // Assert
        heldOpen.Should().BeTrue();
        fixture.Card.IsRevealed.Should().BeFalse();
    }

    [Fact]
    public void ASliderDragPastTheEdge_KeepsTheCardOutUntilReleased()
    {
        // Arrange
        Fixture fixture = CreateRevealedByHover();
        fixture.Card.SetPointerPressed(true);

        // Act
        fixture.Card.LeaveCard();
        fixture.Time.Advance(HIDE_DELAY * 2);
        bool heldDuringDrag = fixture.Card.IsRevealed;
        fixture.Card.SetPointerPressed(false);
        fixture.Time.Advance(HIDE_DELAY);

        // Assert
        heldDuringDrag.Should().BeTrue();
        fixture.Card.IsRevealed.Should().BeFalse();
    }

    [Fact]
    public void KeyboardFocusInside_KeepsTheCardOutUntilFocusLeaves()
    {
        // Arrange
        Fixture fixture = new(TrackCardMode.AutoHide);
        fixture.Card.SetKeyboardFocusWithin(true);
        fixture.Card.Reveal();

        // Act
        fixture.Time.Advance(HIDE_DELAY * 2);
        bool heldWhileFocused = fixture.Card.IsRevealed;
        fixture.Card.SetKeyboardFocusWithin(false);
        fixture.Time.Advance(HIDE_DELAY);

        // Assert
        heldWhileFocused.Should().BeTrue();
        fixture.Card.IsRevealed.Should().BeFalse();
    }

    [Fact]
    public void ATapOnTheHandle_StaysOutUntilDismissed()
    {
        // Arrange
        Fixture fixture = new(TrackCardMode.AutoHide);

        // Act
        fixture.Card.Reveal();
        fixture.Time.Advance(HIDE_DELAY * 5);
        bool stillOut = fixture.Card.IsRevealed;
        fixture.Card.Dismiss();

        // Assert
        stillOut.Should().BeTrue();
        fixture.Card.IsRevealed.Should().BeFalse();
    }

    [Fact]
    public void Dismiss_HidesEvenWithThePointerOnTheCard()
    {
        // Arrange
        Fixture fixture = CreateRevealedByHover();

        // Act
        fixture.Card.Dismiss();

        // Assert
        fixture.Card.IsRevealed.Should().BeFalse();
    }

    [Fact]
    public void Dismiss_CancelsAPendingReveal()
    {
        // Arrange
        Fixture fixture = new(TrackCardMode.AutoHide);
        fixture.Card.EnterHandle();

        // Act
        fixture.Card.Dismiss();
        fixture.Time.Advance(REVEAL_DELAY);

        // Assert
        fixture.Card.IsRevealed.Should().BeFalse();
    }

    [Fact]
    public void Reveal_WhilePinned_DoesNothing()
    {
        // Arrange
        Fixture fixture = new();

        // Act
        fixture.Card.Reveal();
        fixture.Card.EnterHandle();
        fixture.Time.Advance(REVEAL_DELAY);

        // Assert
        fixture.Card.IsRevealed.Should().BeFalse();
        fixture.Card.DismissLayerVisibility.Should().Be(Visibility.Collapsed);
    }

    [Fact]
    public void RevealAndHide_RaiseIsCardShown()
    {
        // Arrange
        Fixture fixture = new(TrackCardMode.AutoHide);
        int shownChanges = 0;
        fixture.Card.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TrackCardViewModel.IsCardShown))
            {
                shownChanges++;
            }
        };

        // Act
        fixture.Card.Reveal();
        fixture.Card.Dismiss();

        // Assert
        shownChanges.Should().Be(2);
    }

    private static Fixture CreateRevealedByHover()
    {
        Fixture fixture = new(TrackCardMode.AutoHide);
        fixture.Card.EnterHandle();
        fixture.Time.Advance(REVEAL_DELAY);
        fixture.Card.LeaveHandle();
        fixture.Card.EnterCard();
        return fixture;
    }

    private sealed class Fixture
    {
        public Fixture(TrackCardMode savedMode = TrackCardMode.Pinned)
        {
            Preferences = new ClientPreferences(new InMemorySettingsStore()) { TrackCardMode = savedMode };
            Card = new TrackCardViewModel(Preferences, Time);
        }

        public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero));

        public ClientPreferences Preferences { get; }

        public TrackCardViewModel Card { get; }
    }
}
