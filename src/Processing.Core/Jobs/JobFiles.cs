using System.Text;

namespace Processing.Core.Jobs;

internal static class JobFiles
{
    private const int MaxFileBytes = 32 * 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly char[] InvalidSegmentCharacters = ['<', '>', ':', '"', '\\', '|', '?', '*'];

    public static string ReadPackageFile(string root, string relativePath, string extension, string source, string field)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new JobPackageException(source, field, "资源路径不能为空。");
        }

        // 加工包沿用统一的相对路径规则，避免路径在 Windows 和 Linux 上指向不同位置。
        string[] segments = relativePath.Split('/');
        foreach (string segment in segments)
        {
            if (segment.Length == 0 || segment.EndsWith('.') || segment.EndsWith(' ') ||
                segment.IndexOfAny(InvalidSegmentCharacters) >= 0 || segment.Any(char.IsControl) ||
                IsWindowsDeviceName(segment))
            {
                throw new JobPackageException(source, field, "资源路径须使用 / 分隔的包内相对路径，路径段不得为空、使用保留名或包含非法字符。");
            }
        }

        if (!string.Equals(Path.GetExtension(segments[^1]), extension, StringComparison.OrdinalIgnoreCase))
        {
            throw new JobPackageException(source, field, $"资源路径“{relativePath}”需要使用 {extension} 扩展名。");
        }

        try
        {
            string directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            string nativeRelativePath = string.Join(Path.DirectorySeparatorChar, segments);
            string resolvedPath = Path.GetFullPath(Path.Combine(directory, nativeRelativePath));
            if (!string.Equals(Path.GetRelativePath(directory, resolvedPath), nativeRelativePath, StringComparison.Ordinal))
            {
                throw new JobPackageException(source, field, $"资源路径“{relativePath}”解析后超出加工包目录或发生变更。");
            }

            // 导入读取用户选定的本地静态目录。检查根目录和每个路径段，检查到打开之间须保持目录静止。
            CheckPathItem(directory, expectedDirectory: true, relativePath, source, field);
            string path = directory;
            for (int index = 0; index < segments.Length; index++)
            {
                path = Path.Combine(path, segments[index]);
                CheckPathItem(path, expectedDirectory: index < segments.Length - 1, relativePath, source, field);
            }

            return ReadUtf8(resolvedPath, relativePath);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new JobPackageException(source, field, $"找不到加工包资源“{relativePath}”。");
        }
        catch (Exception error) when (error is not JobPackageException &&
            error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new JobPackageException(source, field, $"无法读取加工包资源“{relativePath}”。{error.Message}");
        }
    }

    public static string ReadProfileFile(string path)
    {
        string resource = Path.GetFileName(path);
        if (string.IsNullOrWhiteSpace(resource))
        {
            throw new JobPackageException("机器配置", "$", "请选择机器配置文件。");
        }

        try
        {
            string fullPath = Path.GetFullPath(path);
            CheckPathItem(fullPath, expectedDirectory: false, resource, resource, "$");
            return ReadUtf8(fullPath, resource);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new JobPackageException(resource, "$", "找不到机器配置文件。");
        }
        catch (Exception error) when (error is not JobPackageException &&
            error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new JobPackageException(resource, "$", $"无法读取机器配置文件。{error.Message}");
        }
    }

    private static bool IsWindowsDeviceName(string segment)
    {
        int dot = segment.IndexOf('.');
        string stem = (dot < 0 ? segment : segment[..dot]).TrimEnd(' ').ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" or "CLOCK$" ||
            (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
                stem[3] is >= '1' and <= '9' or '¹' or '²' or '³');
    }

    private static void CheckPathItem(string path, bool expectedDirectory, string relativePath, string source, string field)
    {
        FileAttributes attributes = File.GetAttributes(path);
        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
        {
            throw new JobPackageException(source, field, $"资源路径“{relativePath}”不得经过符号链接、重解析点或设备。");
        }

        if (((attributes & FileAttributes.Directory) != 0) != expectedDirectory)
        {
            throw new JobPackageException(source, field, $"资源路径“{relativePath}”需要以文件结尾，并且上级路径均为目录。");
        }
    }

    private static string ReadUtf8(string path, string resource)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        long size = stream.Length;
        if (size > MaxFileBytes)
        {
            throw new JobPackageException(resource, "$", "文件大小超过 32 MiB。");
        }

        byte[] buffer = new byte[(int)size];
        stream.ReadExactly(buffer);

        // 仅跳过 UTF-8 文件开头的 BOM，其余字节按严格 UTF-8 解码。
        ReadOnlySpan<byte> data = buffer;
        ReadOnlySpan<byte> utf8Bom = [0xef, 0xbb, 0xbf];
        if (data.StartsWith(utf8Bom))
        {
            data = data[utf8Bom.Length..];
        }

        try
        {
            return StrictUtf8.GetString(data);
        }
        catch (DecoderFallbackException)
        {
            throw new JobPackageException(resource, "$", "文件含有无效的 UTF-8 字节。");
        }
    }
}
