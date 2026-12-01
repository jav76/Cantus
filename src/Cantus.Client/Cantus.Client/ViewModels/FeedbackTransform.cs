namespace Cantus.Client.ViewModels;

/// <summary>
/// How the previous visualizer frame is carried into the next one: scaled and
/// rotated about a pivot, moved, then faded as alpha' = Retain * alpha - FloorFade.
/// Positions are in scene units and the rotation in radians.
/// </summary>
public readonly record struct FeedbackTransform(
    float PivotX,
    float PivotY,
    float ScaleX,
    float ScaleY,
    float Rotation,
    float TranslateX,
    float TranslateY,
    float Retain,
    float FloorFade)
{
    /// <summary>Leaves the previous frame exactly where it is, without fading it.</summary>
    public static FeedbackTransform Identity { get; } = new(0, 0, 1, 1, 0, 0, 0, 1, 0);
}
