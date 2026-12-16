using System.Buffers.Binary;
using Godot;
using MegaCrit.Sts2.Core.Logging;
using WillOfTheSpire.Rules;

namespace WillOfTheSpire.Duel;

// Called from the UI thread only. Never resolve a path from network text or a localized title.
internal static class WillPortraits
{
    internal const int MaxBytes = 2 * 1024 * 1024;
    private static readonly Dictionary<DrillCard, ImageTexture?> Cache = [];

    internal static string FileName(DrillCard id) => Enum.IsDefined(id.Base())
        ? id.Base() + ".png" : throw new ArgumentOutOfRangeException(nameof(id));

    public static ImageTexture? Find(DrillCard card)
    {
        var id = card.Base();
        if (Cache.TryGetValue(id, out var texture)) return texture;

        try
        {
            var directory = Path.GetDirectoryName(typeof(WillPortraits).Assembly.Location);
            if (string.IsNullOrEmpty(directory))
                directory = ModManagerPath();
            if (directory is not null && Read(directory, id) is { } bytes)
            {
                using var image = new Image();
                if (image.LoadPngFromBuffer(bytes) != Error.Ok || image.IsEmpty() ||
                    image.DetectAlpha() != Image.AlphaMode.None)
                    throw new InvalidDataException("Invalid or transparent PNG.");
                if (image.GetWidth() == 1008) image.Resize(504, 380, Image.Interpolation.Lanczos);
                texture = ImageTexture.CreateFromImage(image);
            }
        }
        catch (Exception error)
        {
            Log.Warn($"[WillOfTheSpire] Portrait {id}: {error.Message}");
        }
        // Also remember absent and rejected images, so grid redraws don't keep doing I/O.
        return Cache[id] = texture;
    }

    private static string? ModManagerPath() =>
        MegaCrit.Sts2.Core.Modding.ModManager.GetLoadedMods()
            .FirstOrDefault(mod => mod.assemblies.Contains(typeof(WillPortraits).Assembly))?.path;

    internal static byte[]? Read(string directory, DrillCard id)
    {
        var path = Path.Combine(directory, "art", "cards", FileName(id));
        if (!File.Exists(path)) return null;
        using var file = File.OpenRead(path);
        if (file.Length is < 45 or > MaxBytes) throw new InvalidDataException("Unexpected PNG length.");
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        if (!ValidLayout(bytes)) throw new InvalidDataException("Expected a static 504x380 or 1008x760 RGB(A) PNG.");
        return bytes;
    }

    // Bound the decoded dimensions before handing image data to Godot's PNG decoder.
    internal static bool ValidLayout(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is < 45 or > MaxBytes ||
            !bytes[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            !bytes[8..16].SequenceEqual("\0\0\0\rIHDR"u8)) return false;
        int width = BinaryPrimitives.ReadInt32BigEndian(bytes[16..]);
        int height = BinaryPrimitives.ReadInt32BigEndian(bytes[20..]);
        if ((width, height) is not ((504, 380) or (1008, 760)) ||
            bytes[24] != 8 || bytes[25] is not (2 or 6) || bytes[26] != 0 ||
            bytes[27] != 0 || bytes[28] != 0) return false;

        bool data = false;
        bytes = bytes[33..];
        while (bytes.Length >= 12)
        {
            int size = BinaryPrimitives.ReadInt32BigEndian(bytes);
            if ((uint)size > bytes.Length - 12) return false;
            var type = bytes[4..8];
            if (type.SequenceEqual("acTL"u8) || type.SequenceEqual("tRNS"u8) || type.SequenceEqual("IHDR"u8))
                return false;
            if (type.SequenceEqual("IDAT"u8) && size > 0) data = true;
            if (type.SequenceEqual("IEND"u8)) return data && size == 0 && bytes.Length == 12;
            bytes = bytes[(size + 12)..];
        }
        return false;
    }
}
