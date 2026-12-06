using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading;
using Cantus.Client.Icons;
using Cantus.Client.Models;
using Cantus.Client.Services;
using Microsoft.UI.Xaml;

namespace Cantus.Client.ViewModels;

/// <summary>
/// Pinned or Auto-hide for the Track card, and whether an auto-hidden card is revealed.
/// The card is "in use" while the pointer is on it or its handle, a button is held down on it,
/// or keyboard focus is inside it. It hides <see cref="HIDE_DELAY_MS"/> after it stops being in use,
/// unless <see cref="IsHeldElsewhere"/> reports something it opened (a flyout or dialog) is still up.
/// A revealed card that was never in use (a tap on the handle) stays out until <see cref="Dismiss"/>.
/// </summary>
public sealed class TrackCardViewModel : INotifyPropertyChanged
{
    /// <summary>Hover time on the handle before the card slides out, so a pointer passing the window edge does not open it.</summary>
    public const int REVEAL_DELAY_MS = 150;

    /// <summary>Grace period after the card stops being in use, so overshooting its edge does not close it.</summary>
    public const int HIDE_DELAY_MS = 400;

    private readonly IClientPreferences _preferences;
    private readonly TimeProvider _timeProvider;
    private readonly Action<Action> _runOnUiThread;

    private TrackCardMode _mode;
    private bool _isRevealed;
    private bool _isPointerOnHandle;
    private bool _isPointerOnCard;
    private bool _isPointerPressed;
    private bool _hasKeyboardFocus;
    private ITimer? _revealTimer;
    private ITimer? _hideTimer;
    private int _revealGeneration;
    private int _hideGeneration;

    public TrackCardViewModel(
        IClientPreferences preferences,
        TimeProvider? timeProvider = null,
        Action<Action>? runOnUiThread = null)
    {
        _preferences = preferences;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _runOnUiThread = runOnUiThread ?? (action => action());
        _mode = preferences.TrackCardMode;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Checked when the hide delay ends; true keeps the card out and checks again after another delay.</summary>
    public Func<bool>? IsHeldElsewhere { get; set; }

    public TrackCardMode Mode => _mode;

    public bool IsAutoHide => _mode == TrackCardMode.AutoHide;

    /// <summary>An auto-hidden card is out over the lyrics. Always false while pinned.</summary>
    public bool IsRevealed => _isRevealed;

    public bool IsCardShown => !IsAutoHide || _isRevealed;

    public Visibility HandleVisibility => IsAutoHide ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The layer over the lyrics that closes a revealed card when tapped or clicked.</summary>
    public Visibility DismissLayerVisibility => _isRevealed ? Visibility.Visible : Visibility.Collapsed;

    public CantusIconKind PinIcon => IsAutoHide ? CantusIconKind.AutoHide : CantusIconKind.Pinned;

    public string PinLabel => IsAutoHide ? "Pin track card (P)" : "Auto-hide track card (P)";

    private bool IsInUse => _isPointerOnHandle || _isPointerOnCard || _isPointerPressed || _hasKeyboardFocus;

    /// <summary>Switches between Pinned and Auto-hide and saves the choice. A card switched to Auto-hide while in use stays out until it is left.</summary>
    public void TogglePin()
    {
        _mode = IsAutoHide ? TrackCardMode.Pinned : TrackCardMode.AutoHide;
        _preferences.TrackCardMode = _mode;
        CancelReveal();
        CancelHide();
        OnPropertyChanged(nameof(Mode));
        OnPropertyChanged(nameof(IsAutoHide));
        OnPropertyChanged(nameof(HandleVisibility));
        OnPropertyChanged(nameof(PinIcon));
        OnPropertyChanged(nameof(PinLabel));
        if (!SetRevealed(IsAutoHide && IsInUse))
        {
            OnPropertyChanged(nameof(IsCardShown));
        }
    }

    public void EnterHandle()
    {
        _isPointerOnHandle = true;
        CancelHide();
        if (IsAutoHide && !_isRevealed && _revealTimer is null)
        {
            int generation = ++_revealGeneration;
            _revealTimer = StartTimer(REVEAL_DELAY_MS, () =>
            {
                if (generation == _revealGeneration)
                {
                    Reveal();
                }
            });
        }
    }

    public void LeaveHandle()
    {
        _isPointerOnHandle = false;
        CancelReveal();
        ScheduleHideIfIdle();
    }

    public void EnterCard()
    {
        _isPointerOnCard = true;
        CancelHide();
    }

    public void LeaveCard()
    {
        _isPointerOnCard = false;
        ScheduleHideIfIdle();
    }

    /// <summary>A button held on the card (a slider drag) keeps it out even when the pointer travels past its edge.</summary>
    public void SetPointerPressed(bool isPressed)
    {
        _isPointerPressed = isPressed;
        UpdateInUse();
    }

    public void SetKeyboardFocusWithin(bool hasFocus)
    {
        _hasKeyboardFocus = hasFocus;
        UpdateInUse();
    }

    /// <summary>Slides an auto-hidden card out now: a click or tap on the handle, or keyboard focus reaching it.</summary>
    public void Reveal()
    {
        CancelReveal();
        if (IsAutoHide)
        {
            SetRevealed(true);
        }
    }

    /// <summary>Hides a revealed card now (Escape, a tap outside, a layout change), even while it is in use.</summary>
    public void Dismiss()
    {
        CancelReveal();
        CancelHide();
        SetRevealed(false);
    }

    private void UpdateInUse()
    {
        if (IsInUse)
        {
            CancelHide();
        }
        else
        {
            ScheduleHideIfIdle();
        }
    }

    private void ScheduleHideIfIdle()
    {
        if (!_isRevealed || IsInUse)
        {
            return;
        }

        CancelHide();
        int generation = _hideGeneration;
        _hideTimer = StartTimer(HIDE_DELAY_MS, () => OnHideDelayElapsed(generation));
    }

    private void OnHideDelayElapsed(int generation)
    {
        if (generation != _hideGeneration || IsInUse)
        {
            return;
        }

        if (IsHeldElsewhere?.Invoke() == true)
        {
            ScheduleHideIfIdle();
            return;
        }

        CancelHide();
        SetRevealed(false);
    }

    private ITimer StartTimer(int delayMs, Action onElapsed) =>
        _timeProvider.CreateTimer(
            _ => _runOnUiThread(onElapsed),
            null,
            TimeSpan.FromMilliseconds(delayMs),
            Timeout.InfiniteTimeSpan);

    private void CancelReveal()
    {
        _revealGeneration++;
        _revealTimer?.Dispose();
        _revealTimer = null;
    }

    private void CancelHide()
    {
        _hideGeneration++;
        _hideTimer?.Dispose();
        _hideTimer = null;
    }

    /// <summary>Returns true when the revealed state changed.</summary>
    private bool SetRevealed(bool isRevealed)
    {
        if (_isRevealed == isRevealed)
        {
            return false;
        }

        _isRevealed = isRevealed;
        OnPropertyChanged(nameof(IsRevealed));
        OnPropertyChanged(nameof(IsCardShown));
        OnPropertyChanged(nameof(DismissLayerVisibility));
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
