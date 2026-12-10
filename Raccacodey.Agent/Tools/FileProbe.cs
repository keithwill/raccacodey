namespace Raccacodey.Agent.Tools;

internal static class FileProbe
{
    private const int BinaryProbeBytes = 8192;

    /// <summary>Whether the start of the file has a zero byte. Throws if the file can't be read.</summary>
    public static async Task<bool> IsLikelyBinaryAsync(string path, CancellationToken cancellationToken)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
            bufferSize: BinaryProbeBytes, useAsync: true);
        var buffer = new byte[BinaryProbeBytes];
        var read = await file.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        return IsLikelyBinary(buffer.AsSpan(0, read));
    }

    /// <summary>The same for the content of a file.</summary>
    public static bool IsLikelyBinary(ReadOnlySpan<byte> content) =>
        content[..Math.Min(content.Length, BinaryProbeBytes)].Contains((byte)0);
}
