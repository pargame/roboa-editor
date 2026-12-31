using System.IO;
using System.Security.Cryptography;
using RoboaEditor.Core;

namespace RoboaEditor.App;

/// <summary>파일의 수정 시각과 크기. 파일을 읽지 않고 바뀌었는지 견준다.</summary>
internal readonly record struct FileStamp(DateTime Written, long Length)
{
    /// <summary>파일이 없거나 볼 수 없으면 null.</summary>
    public static FileStamp? Of(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? new FileStamp(info.LastWriteTimeUtc, info.Length) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>어느 때의 파일 내용. 수정 시각만 바뀌고 내용은 그대로인 때를 가려내려고 내용의 해시도 함께 둔다.</summary>
internal sealed class FileVersion
{
    public string Path { get; }
    public FileStamp? Stamp { get; }
    /// <summary>내용의 해시. 읽지 못했거나 읽는 사이에 파일이 바뀌었으면 null.</summary>
    public Task<string?> Hash { get; }

    private FileVersion(string path)
    {
        Path = path;
        Stamp = FileStamp.Of(path);
        Hash = Task.Run(ReadHash);
    }

    public static FileVersion Of(string path) => new(path);

    private string? ReadHash()
    {
        try
        {
            using var stream = SharedFile.OpenRead(Path);
            var hash = Convert.ToHexString(SHA256.HashData(stream));
            return Stamp is not null && FileStamp.Of(Path) == Stamp ? hash : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
