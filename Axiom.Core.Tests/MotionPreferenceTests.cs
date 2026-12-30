using Axiom.Core.Platform;
using Xunit;

namespace Axiom.Core.Tests;

public sealed class MotionPreferenceTests
{
    [Theory]
    [InlineData(null, null, false)]
    [InlineData(0u, true, false)]
    [InlineData(1u, null, true)]
    [InlineData(1u, true, true)]
    [InlineData(null, false, true)]
    [InlineData(0u, false, true)]
    public void EitherSettingTurnsMotionOff(uint? portal, bool? animations, bool reduced) =>
        Assert.Equal(reduced, MotionPreference.Reduced(portal, animations));

    [Theory]
    [InlineData("false\n", false)]
    [InlineData("true\n", true)]
    [InlineData("", null)]
    [InlineData("No such schema", null)]
    public void ReadsWhatGsettingsPrints(string output, bool? value) =>
        Assert.Equal(value, MotionPreference.GsettingsBool(output));
}
