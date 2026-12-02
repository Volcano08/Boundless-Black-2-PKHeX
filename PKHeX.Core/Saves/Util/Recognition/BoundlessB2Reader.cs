using System;
using System.Diagnostics.CodeAnalysis;

namespace PKHeX.Core;

#if !EXCLUDE_HACKS
/// <summary>
/// Recognizes saves of the "Boundless Black 2" ROM hack (1 MiB, with 40 PC boxes and a mirrored backup copy).
/// </summary>
/// <seealso cref="SAV5B2W2Boundless"/>
public sealed class BoundlessB2Reader : ISaveReader
{
    public bool IsRecognized(long dataLength) => dataLength == SAV5B2W2Boundless.SIZE_FILE;

    public bool TryRead(Memory<byte> data, [NotNullWhen(true)] out SaveFile? result, string? path = null)
    {
        result = null;
        var span = data.Span;
        if (span.Length != SAV5B2W2Boundless.SIZE_FILE)
            return false;

        if (!SAV5B2W2Boundless.IsValidCopy(span, 0))
        {
            // The primary copy is damaged; fall back to the backup copy if it is intact.
            if (!SAV5B2W2Boundless.IsValidCopy(span, SAV5B2W2Boundless.BackupOffset))
                return false;
            span.Slice(SAV5B2W2Boundless.BackupOffset, SAV5B2W2Boundless.CopyLength).CopyTo(span);
        }

        result = new SAV5B2W2Boundless(data);
        return true;
    }
}
#endif
