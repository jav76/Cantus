using Cantus.Client.Models;
using Cantus.Client.ViewModels;
using FluentAssertions;
using Xunit;

namespace Cantus.Client.Tests.ViewModels;

public sealed class VisualizerDrawListTests
{
    [Fact]
    public void NewList_IsEmptyWithIdentityFeedback()
    {
        // Act
        VisualizerDrawList list = new();

        // Assert
        list.Items.Length.Should().Be(0);
        list.Xs.Length.Should().Be(0);
        list.Feedback.Should().Be(FeedbackTransform.Identity);
        list.Feedback.ScaleX.Should().Be(1);
        list.Feedback.ScaleY.Should().Be(1);
        list.Feedback.Rotation.Should().Be(0);
    }

    [Fact]
    public void Add_PastCapacity_DropsTheExtraPrimitives()
    {
        // Arrange
        VisualizerDrawList list = new();
        VisualizerPrimitive primitive = new() { Shape = VisualizerShape.Ring, X1 = 0.5f };

        // Act
        for (int i = 0; i < VisualizerDrawList.MAX_PRIMITIVES + 5; i++)
        {
            list.Add(primitive);
        }

        // Assert
        list.Items.Length.Should().Be(VisualizerDrawList.MAX_PRIMITIVES);
        list.Items[^1].X1.Should().Be(0.5f);
    }

    [Fact]
    public void AddPoint_ReturnsTheIndex_AndMinusOneWhenFull()
    {
        // Arrange
        VisualizerDrawList list = new();

        // Act
        int first = list.AddPoint(1f, 2f);
        int second = list.AddPoint(3f, 4f);
        for (int i = 2; i < VisualizerDrawList.MAX_POINTS; i++)
        {
            list.AddPoint(0f, 0f);
        }

        int overflow = list.AddPoint(9f, 9f);

        // Assert
        first.Should().Be(0);
        second.Should().Be(1);
        overflow.Should().Be(-1);
        list.Xs.Length.Should().Be(VisualizerDrawList.MAX_POINTS);
        list.Xs[1].Should().Be(3f);
        list.Ys[1].Should().Be(4f);
    }

    [Fact]
    public void Clear_EmptiesPrimitivesAndPoints()
    {
        // Arrange
        VisualizerDrawList list = new();
        list.Add(new VisualizerPrimitive { Shape = VisualizerShape.Circle });
        list.AddPoint(1f, 1f);

        // Act
        list.Clear();

        // Assert
        list.Items.Length.Should().Be(0);
        list.Xs.Length.Should().Be(0);
        list.Ys.Length.Should().Be(0);
    }
}
