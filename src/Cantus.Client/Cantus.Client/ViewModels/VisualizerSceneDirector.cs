using System;
using Cantus.Client.Models;

namespace Cantus.Client.ViewModels;

/// <summary>
/// Picks the scene for <see cref="VisualizerStyle.Auto"/>. The first scene comes from the
/// track id, and the scene only ever changes on a kick that was really heard, so there is
/// no timer and a silent track never switches.
/// </summary>
public sealed class VisualizerSceneDirector
{
    /// <summary>Kicks a scene must hear before a change in intensity may replace it.</summary>
    public const int MIN_ONSETS_PER_SCENE = 64;

    /// <summary>Kicks after which the scene changes even without a change in intensity.</summary>
    public const int MAX_ONSETS_PER_SCENE = 160;

    /// <summary>How far the intensity must move from where the scene started to count as a new section.</summary>
    public const float INTENSITY_SHIFT = 0.12f;

    private const uint FNV_OFFSET_BASIS = 2166136261;
    private const uint FNV_PRIME = 16777619;
    private const int SCENE_COUNT = 3;

    private bool _isAuto;
    private int _kickCount;
    private float? _referenceIntensity;

    public VisualizerScene Scene { get; private set; } = VisualizerScene.Vortex;

    /// <summary>Starts over for a track or a newly picked style.</summary>
    /// <param name="style">A fixed scene, or <see cref="VisualizerStyle.Auto"/>.</param>
    /// <param name="trackId">The track that decides the first Auto scene.</param>
    public void Start(VisualizerStyle style, string? trackId)
    {
        _isAuto = style == VisualizerStyle.Auto;
        _kickCount = 0;
        _referenceIntensity = null;
        Scene = style switch
        {
            VisualizerStyle.Auto => GetStartScene(trackId),
            VisualizerStyle.Vortex => VisualizerScene.Vortex,
            VisualizerStyle.Prism => VisualizerScene.Prism,
            VisualizerStyle.Skyline => VisualizerScene.Skyline,
            _ => throw new ArgumentOutOfRangeException(nameof(style), style, "Unknown visualizer style."),
        };
    }

    /// <summary>Counts one heard kick.</summary>
    /// <param name="intensity">The slow loudness at the kick, 0..1.</param>
    /// <returns>True when <see cref="Scene"/> changed.</returns>
    public bool OnKick(float intensity)
    {
        if (!_isAuto)
        {
            return false;
        }

        _referenceIntensity ??= intensity;
        _kickCount++;
        bool hasShifted = _kickCount >= MIN_ONSETS_PER_SCENE
            && Math.Abs(intensity - _referenceIntensity.Value) >= INTENSITY_SHIFT;
        if (!hasShifted && _kickCount < MAX_ONSETS_PER_SCENE)
        {
            return false;
        }

        Scene = (VisualizerScene)(((int)Scene + 1) % SCENE_COUNT);
        _kickCount = 0;
        _referenceIntensity = null;
        return true;
    }

    /// <summary>
    /// The scene a track starts on: a 32 bit FNV-1a hash of the id's UTF-16 code units,
    /// modulo the scene count. The same on every device, with no state. No id gives Vortex.
    /// </summary>
    public static VisualizerScene GetStartScene(string? trackId)
    {
        if (trackId is null)
        {
            return VisualizerScene.Vortex;
        }

        uint hash = FNV_OFFSET_BASIS;
        foreach (char unit in trackId)
        {
            hash = unchecked((hash ^ unit) * FNV_PRIME);
        }

        return (VisualizerScene)(hash % SCENE_COUNT);
    }
}
