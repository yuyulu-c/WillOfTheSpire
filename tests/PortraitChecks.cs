using System.Buffers.Binary;
using System.Text.Json;
using WillOfTheSpire.Duel;
using WillOfTheSpire.Rules;

internal static partial class Checks
{
    public static void VerifyModFolder(string folder)
    {
        var images = Path.Combine(folder, "art", "cards");
        var files = Directory.Exists(images)
            ? Directory.EnumerateFiles(images).Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal) : [];
        int count = files.Count;
        foreach (var id in Enum.GetValues<DrillCard>())
        {
            var basic = WillPortraits.Read(folder, id);
            var plus = WillPortraits.Read(folder, id.Plus());
            if (files.Remove(WillPortraits.FileName(id)))
            {
                if (basic is null || plus is null || !basic.SequenceEqual(plus))
                    throw new Exception($"Missing portrait: {id}");
            }
            else if (basic is not null || plus is not null) throw new Exception($"Wrong case: {id}");
        }
        if (files.Count > 0) throw new Exception("Unexpected portrait files.");
        Console.WriteLine($"PASS  Packaged portraits: {count} mapped, {Enum.GetValues<DrillCard>().Length - count} fallback");
    }

    private static void Portraits()
    {
        string Doc(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, name));
        using var catalog = JsonDocument.Parse(Doc("CARD_ART.json"));
        string guide = Doc("GEMINI_ART.md");
        string progress = Doc("STATUS.template.md");
        var batches = catalog.RootElement.GetProperty("batches");
        Assert(catalog.RootElement.GetProperty("format").GetInt32() == 2 &&
            guide.Contains("ART-02") && progress.Contains("ART-02"), "current art handoff version");
        Assert(catalog.RootElement.GetProperty("maxBytes").GetInt32() == WillPortraits.MaxBytes &&
            batches.GetArrayLength() == 16, "portrait limits and batch count");
        var seen = new HashSet<DrillCard>();
        int number = 0;
        foreach (var batch in batches.EnumerateArray())
        {
            var entries = batch.GetProperty("cards");
            string code = $"B{++number:D2}";
            Assert(batch.GetProperty("batch").GetString() == code && entries.GetArrayLength() == 3 &&
                guide.Contains($"### {code} ") && guide.Contains(batch.GetProperty("style").GetString()!), "batch guide");
            foreach (var item in entries.EnumerateArray())
            {
                string id = item.GetProperty("id").GetString()!;
                string file = item.GetProperty("file").GetString()!;
                string title = item.GetProperty("name").GetString()!;
                var card = Enum.Parse<DrillCard>(id);
                Assert(seen.Add(card) && card.ToString() == id && Enum.IsDefined(card), "unique base card ID");
                Assert(WillCards.Text(card, null, true).Name == title && WillPortraits.FileName(card) == file &&
                    WillPortraits.FileName(card.Plus()) == file, "catalog matches original and upgraded model");
                Assert(guide.Contains($"`{file}` | **{title}**：{item.GetProperty("intent").GetString()} | {item.GetProperty("brief").GetString()} |") &&
                    progress.Contains($"| {code} | {file} | {title} |"), "guide and tracking rows");
            }
        }
        Assert(seen.SetEquals(Enum.GetValues<DrillCard>()), "all playable cards have exactly one portrait");
        Reject(() => WillPortraits.FileName((DrillCard)127));
        Assert(WillPortraits.Read(Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString()), DrillCard.Rage)
            is null, "absent folder falls back");

        // Structural checks only. Image data and CRC are verified by the decoder in the game.
        static byte[] Layout(int width, int height, byte color)
        {
            byte[] png = new byte[58];
            new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }.CopyTo(png, 0);
            "\0\0\0\rIHDR"u8.CopyTo(png.AsSpan(8));
            BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), width);
            BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), height);
            png[24] = 8;
            png[25] = color;
            png[36] = 1;
            "IDAT"u8.CopyTo(png.AsSpan(37));
            "IEND"u8.CopyTo(png.AsSpan(50));
            return png;
        }
        var sample = Layout(504, 380, 2);
        Assert(WillPortraits.ValidLayout(sample) && WillPortraits.ValidLayout(Layout(1008, 760, 6)),
            "two allowed sizes");
        Assert(!WillPortraits.ValidLayout(Layout(1008, 380, 2)) && !WillPortraits.ValidLayout(Layout(504, 380, 3)) &&
            !WillPortraits.ValidLayout(Layout(int.MaxValue, 760, 6)), "reject other aspect ratios, palette and invalid width");
        for (int end = 0; end < sample.Length; end++)
            Assert(!WillPortraits.ValidLayout(sample.AsSpan(0, end)), "reject truncated chunk");
        foreach (int index in new[] { 0, 8, 24, 25, 26, 27, 28, 33, 36, 37, 50 })
        {
            var copy = sample.ToArray();
            copy[index] = 255;
            Assert(!WillPortraits.ValidLayout(copy), "reject invalid chunk layout");
        }
        Assert(!WillPortraits.ValidLayout([.. sample, 0]) &&
            !WillPortraits.ValidLayout(new byte[WillPortraits.MaxBytes + 1]), "trailing bytes and size cap");
        foreach (byte[] type in new[] { "acTL"u8.ToArray(), "tRNS"u8.ToArray(), "IHDR"u8.ToArray() })
            Assert(!WillPortraits.ValidLayout([.. sample[..33], 0, 0, 0, 0, .. type, 0, 0, 0, 0, .. sample[33..]]),
                "no animation, transparent keys or second header");
    }
}
