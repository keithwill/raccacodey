using System.Text;

namespace Raccacodey.Agent.Tools;

/// <summary>The text of a UTF-8 file, with what is needed to write it back the same way.</summary>
/// <param name="Text">Without the byte order mark.</param>
/// <param name="HasByteOrderMark">Whether the file starts with one.</param>
internal sealed record TextContent(string Text, bool HasByteOrderMark)
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static ReadOnlySpan<byte> ByteOrderMark => [0xEF, 0xBB, 0xBF];

    /// <summary>Null if the file is binary or isn't valid UTF-8, because writing it back would then
    /// damage it.</summary>
    public static TextContent? TryDecode(ReadOnlySpan<byte> content)
    {
        if (FileProbe.IsLikelyBinary(content)) return null;

        var hasByteOrderMark = content.StartsWith(ByteOrderMark);
        try
        {
            return new TextContent(Utf8.GetString(hasByteOrderMark ? content[ByteOrderMark.Length..] : content), hasByteOrderMark);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    public static byte[] Encode(string text, bool withByteOrderMark)
    {
        var content = Utf8.GetBytes(text);
        return withByteOrderMark ? [.. ByteOrderMark, .. content] : content;
    }

    /// <summary>How many lines end with CRLF, and how many with only LF.</summary>
    public (int Crlf, int Lf) CountLineEndings()
    {
        var crlf = Text.AsSpan().Count("\r\n");
        return (crlf, Text.AsSpan().Count('\n') - crlf);
    }

    public static string ToLf(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    public static string ToCrlf(string text) => ToLf(text).Replace("\n", "\r\n", StringComparison.Ordinal);
}
