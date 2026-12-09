using SerialX.Cli;
using Xunit;

namespace SerialX.Integration.Tests;

public sealed class CliTests
{
    [Theory]
    [InlineData("bogus")]
    [InlineData("CSV")]
    [InlineData("")]
    public void CaptureConvert_InvalidFormat_DoesNotTouchOutput(string format)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"serialx-cli-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string output = Path.Combine(tempDir, "out.bin");
            byte[] sentinel = [0xDE, 0xAD, 0xBE, 0xEF];
            File.WriteAllBytes(output, sentinel);

            int exit = Program.Main(["capture", "convert", "missing.sxcap", output, format]);

            Assert.Equal(2, exit);
            Assert.Equal(sentinel, File.ReadAllBytes(output));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
