using System.IO;
using System.Text;
using AwgWpf.Infrastructure.Storage;

namespace AwgWpf.Tests;

public sealed class AtomicFileTests
{
    [Fact]
    public void WritesUtf8BomAndReplacesExistingFileWithoutTempResidue()
    {
        var directory = Path.Combine(Path.GetTempPath(), "awg-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "test.ini");

        try
        {
            var utf8Bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
            AtomicFile.WriteAllText(path, "第一次=1\n", utf8Bom);
            var first = File.ReadAllBytes(path);
            Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, first.Take(3).ToArray());

            AtomicFile.WriteAllText(path, "第二次=2\n", utf8Bom);
            Assert.Contains("第二次=2", new UTF8Encoding(true).GetString(File.ReadAllBytes(path)));
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
            Assert.Empty(Directory.GetFiles(directory, ".*.tmp"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
