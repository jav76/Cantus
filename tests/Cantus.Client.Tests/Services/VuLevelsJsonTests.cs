using System.Text.Json;
using Cantus.Client.Services;
using FluentAssertions;
using Xunit;

namespace Cantus.Client.Tests.Services;

/// <summary>
/// The trimmed WASM hub connection resolves argument types only through
/// <see cref="CantusJsonContext"/>, so the VU meter relay's wire types must be in it.
/// </summary>
public sealed class VuLevelsJsonTests
{
    [Fact]
    public void Bands_RoundTripAsBase64()
    {
        byte[] bands = [0, 51, 128, 255];

        string json = JsonSerializer.Serialize(bands, CantusJsonContext.Default.ByteArray);

        json.Should().Be("\"ADOA/w==\"");
        JsonSerializer.Deserialize(json, CantusJsonContext.Default.ByteArray).Should().Equal(bands);
    }

    [Fact]
    public void Demand_ResolvesThroughTheContext()
    {
        CantusJsonContext.Default.GetTypeInfo(typeof(bool)).Should().NotBeNull();
    }
}
