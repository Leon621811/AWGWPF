using System.IO;
using System.Text;

namespace AwgWpf.Infrastructure.Storage;

/// <summary>整文件原子替换：先写同目录唯一临时文件并刷盘，再替换目标。</summary>
public static class AtomicFile
{
    /// <summary>
    /// 以指定编码原子写入文本。含 BOM 的编码（如 UTF8-BOM）会把 preamble 写在内容最前面。
    /// </summary>
    /// <param name="path">目标文件路径。</param>
    /// <param name="contents">文件正文。</param>
    /// <param name="encoding">编码；其 GetPreamble() 决定写不写 BOM。</param>
    public static void WriteAllText(string path, string contents, Encoding encoding)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(contents);
        ArgumentNullException.ThrowIfNull(encoding);

        var preamble = encoding.GetPreamble();
        var body = encoding.GetBytes(contents);
        if (preamble.Length == 0)
        {
            WriteAllBytes(path, body);
            return;
        }

        var bytes = new byte[preamble.Length + body.Length];
        Buffer.BlockCopy(preamble, 0, bytes, 0, preamble.Length);
        Buffer.BlockCopy(body, 0, bytes, preamble.Length, body.Length);
        WriteAllBytes(path, bytes);
    }

    /// <summary>
    /// 原子写字节：写同目录唯一临时文件（进程号+GUID，避免并发冲突）→ WriteThrough 刷盘 →
    /// File.Replace 替换目标；目标不存在时直接 Move。finally 清理临时文件，清理失败不覆盖原始异常。
    /// 掉电/崩溃时不会留下截断的半截配置。
    /// </summary>
    public static void WriteAllBytes(string path, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(bytes);

        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var temp = Path.Combine(
            directory ?? ".",
            $".{Path.GetFileName(path)}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp");

        try
        {
            using (var stream = new FileStream(
                       temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(path))
            {
                try
                {
                    File.Replace(temp, path, destinationBackupFileName: null, ignoreMetadataErrors: true);
                }
                catch (PlatformNotSupportedException)
                {
                    File.Move(temp, path, overwrite: true);
                }
            }
            else
            {
                File.Move(temp, path);
            }
        }
        finally
        {
            try
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
            catch
            {
                // 清理失败不覆盖原始异常。
            }
        }
    }
}
