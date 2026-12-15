using EtabsMcp.Application.Security;

namespace EtabsMcp.UnitTests;

public sealed class ModelTextSanitizerTests
{
    [Fact]
    public void Removes_control_characters_and_caps_untrusted_model_text()
    {
        var value = "A\r\n\0" + new string('x', 300);

        var result = ModelTextSanitizer.Sanitize(value);

        Assert.DoesNotContain(result, char.IsControl);
        Assert.Equal(ModelTextSanitizer.MaximumLength, result.Length);
        Assert.StartsWith("Axxx", result);
    }
}
