using EtabsMcp.Application.Inspection;

namespace EtabsMcp.UnitTests;

public sealed class ModelFingerprintTests
{
    [Fact]
    public void Fingerprint_is_stable_but_changes_with_ordered_model_content()
    {
        var first = ModelFingerprint.Compute(["point:P1:0", "frame:F1:P1:P2"]);
        var same = ModelFingerprint.Compute(["point:P1:0", "frame:F1:P1:P2"]);
        var changed = ModelFingerprint.Compute(["point:P1:1", "frame:F1:P1:P2"]);

        Assert.Equal(first, same);
        Assert.NotEqual(first, changed);
        Assert.Matches("^sha256:[0-9a-f]{64}$", first);
    }
}
