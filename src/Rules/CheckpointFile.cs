using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WillOfTheSpire.Lobby;

namespace WillOfTheSpire.Rules;

// A solo draft uses two virtual seats. Its original draw, not today's simulated
// draw, is restored. Network seats are ordered by role, never by host or slot.
internal sealed record CheckpointOwner(bool Solo, DrillMode Mode, ulong Will, ulong Climber)
{
    public static CheckpointOwner From(RunSeats seats)
    {
        if (!seats.Chapters || seats.IsWill || seats.Roster.Climbers.Count != 1 ||
            (!seats.IsSoloDrill && seats.Practice != DrillMode.Expedition))
            throw new InvalidOperationException("Only the chapter simulation can own a checkpoint.");
        var owner = new CheckpointOwner(seats.IsSoloDrill, seats.Practice,
            seats.Roster.Will, seats.Roster.Climbers[0]);
        if (owner.Will == owner.Climber || (owner.Solo &&
            (owner.Will is not (1 or 2) || owner.Climber is not (1 or 2))))
            throw new InvalidDataException("Invalid seats.");
        return owner;
    }

    public RunSeats Restore() => new(new Roster(Will, [Climber]), false, Solo)
        { Practice = Mode, Checkpoint = CheckpointMode.Resume };

    internal string Slot => Solo ? $"solo-{Mode}" : $"duel-{Climber}-{Will}";
}

internal sealed record CheckpointData(uint Build, string Game, string Key, CheckpointOwner Owner,
    WillSnapshot Will, byte[] World, int Act, int Floor, long SavedAt);

// A single atomic file prevents loading a climber from one floor with a Will from
// another. The digest detects incomplete/corrupt local data, not a hostile editor.
internal sealed class CheckpointFile
{
    private const int MaxBytes = 8 * 1024 * 1024;
    private readonly string key, game, path;
    private CheckpointOwner owner;
    private byte[]? expected;
    private bool closed, active;
    internal string FilePath => path;

    public CheckpointFile(string root, string profile, string game, RunSeats seats)
    {
        owner = CheckpointOwner.From(seats);
        if (string.IsNullOrWhiteSpace(profile) || string.IsNullOrWhiteSpace(game))
            throw new InvalidOperationException("Missing profile or game build.");
        this.game = game;
        key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{profile}|{owner.Slot}")));
        path = Path.Combine(root, key + ".wots");
        expected = Fingerprint();
    }

    private byte[]? Fingerprint()
    {
        if (!File.Exists(path)) return null;
        using var stream = File.OpenRead(path);
        if (stream.Length > MaxBytes) throw new InvalidDataException("Checkpoint too large.");
        return SHA256.HashData(stream);
    }

    public CheckpointData Read()
    {
        using var stream = File.OpenRead(path);
        if (stream.Length is <= 32 or > MaxBytes) throw new InvalidDataException("No active checkpoint.");
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        var body = bytes.AsSpan(32);
        if (!SHA256.HashData(bytes).AsSpan().SequenceEqual(expected) ||
            !SHA256.HashData(body).AsSpan().SequenceEqual(bytes.AsSpan(0, 32)))
            throw new InvalidDataException("Checkpoint changed or corrupt.");
        var data = JsonSerializer.Deserialize<CheckpointData>(body);
        if (data is null || data.Build != DraftMessage.Build || data.Game != game || data.Key != key ||
            data.Owner is null || data.Owner.Slot != owner.Slot || data.Owner.Solo != owner.Solo ||
            data.Owner.Mode != owner.Mode || CheckpointOwner.From(data.Owner.Restore()) != data.Owner ||
            data.Will is null || data.World is not { Length: > 0 } || data.Floor is < 1 or > 255 ||
            data.Act != ActIndex(data.Will.Region) || data.SavedAt <= 0)
            throw new InvalidDataException("Incompatible checkpoint.");
        owner = data.Owner;
        active = true;
        return data;
    }

    private static int ActIndex(Region region) => region switch
    {
        Region.Overgrowth or Region.Underdocks => 0, Region.Hive => 1, Region.Glory => 2,
        _ => throw new InvalidDataException("Invalid act.")
    };

    public void Save(WillRun progress, byte[] world, int act, int floor)
    {
        var snapshot = progress.Capture();
        if (world.Length is 0 or > MaxBytes || act != ActIndex(snapshot.Region) || floor is < 1 or > 255)
            throw new InvalidDataException("Not a matching room boundary.");
        var frame = new CheckpointData(DraftMessage.Build, game, key, owner, snapshot, world,
            act, floor, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var body = JsonSerializer.SerializeToUtf8Bytes(frame);
        if (body.Length > MaxBytes - 32) throw new InvalidDataException("Checkpoint too large.");
        Commit([.. SHA256.HashData(body), .. body]);
        active = true;
    }

    public void Finish()
    {
        if (!closed && active) Commit("finished"u8.ToArray());
        closed = true;
    }

    private void Commit(byte[] bytes)
    {
        if (closed) throw new InvalidOperationException("Checkpoint already closed.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var guard = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite,
            FileShare.None, 1, FileOptions.DeleteOnClose);
        if (!(Fingerprint() ?? []).SequenceEqual(expected ?? []))
            throw new IOException("Checkpoint advanced in another session.");
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
            expected = SHA256.HashData(bytes);
        }
        finally { File.Delete(temp); }
    }
}
