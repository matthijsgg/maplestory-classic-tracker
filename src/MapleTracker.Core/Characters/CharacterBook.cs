using System.Text.Json;
using System.Text.Json.Serialization;

namespace MapleTracker.Core.Characters;

/// <summary>One of the player's characters, as seen in the status bar.</summary>
public sealed class CharacterRecord
{
    /// <summary>Lasting and opaque: sessions refer to it, and later an account can. Never the name.</summary>
    public string Id { get; init; } = Guid.NewGuid().ToString("N");

    /// <summary>The name as read from the status bar, or as typed; null while unread.</summary>
    public string? Name { get; set; }

    /// <summary>The player typed <see cref="Name"/>: a reading doesn't change it.</summary>
    public bool NameTyped { get; set; }

    /// <summary>How the name looks in the status bar (the tracker's own format): who this is, even when the name couldn't be read as text.</summary>
    public string Fingerprint { get; set; } = "";

    public DateTimeOffset FirstSeen { get; init; }
    public DateTimeOffset LastSeen { get; set; }

    /// <summary>When the picture was taken; null without one. The picture is <c>characters\{Id}.png</c>.</summary>
    public DateTimeOffset? PictureTaken { get; set; }

    /// <summary>The player asked to take the picture again: it is wanted, and the old one stays until the new one is there.</summary>
    public bool Retake { get; set; }

    public override string ToString() => $"character {Id}"; // never the name in a log
}

/// <summary>
/// The player's characters (characters.json) and their pictures (characters\{id}.png), on this PC only: names and pictures go nowhere
/// else. A picture is only shared when the player puts it on a session picture. Safe to use from any thread.
/// </summary>
public sealed class CharacterBook(Func<string, string, bool> same, string folder)
{
    public static string DefaultFolder => AppInfo.SettingsDirectory;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly object _lock = new();
    private List<CharacterRecord> _characters = [];

    public string FilePath => Path.Combine(folder, "characters.json");

    /// <summary>Where the picture of a character is (or would be).</summary>
    public string PicturePath(string id) => Path.Combine(folder, "characters", $"{id}.png");

    /// <summary>Something changed: save, and show it. Raised on the thread that changed it.</summary>
    public event Action? Changed;

    public bool Dirty { get; private set; }

    public IReadOnlyList<CharacterRecord> All
    {
        get
        {
            lock (_lock) return _characters.ToList();
        }
    }

    /// <summary>The character in the status bar now (the last one seen); null before any.</summary>
    public CharacterRecord? Current
    {
        get
        {
            lock (_lock) return _characters.FirstOrDefault(c => c.Id == _current);
        }
    }

    private string? _current;

    public CharacterRecord? Get(string? id)
    {
        lock (_lock) return id is null ? null : _characters.FirstOrDefault(c => c.Id == id);
    }

    /// <summary>A character is in the status bar: the one it is, or a new one. A name read fills in one not typed.</summary>
    public CharacterRecord Seen(string fingerprint, string? name, DateTimeOffset now)
    {
        CharacterRecord record;
        lock (_lock)
        {
            record = _characters.FirstOrDefault(c => same(c.Fingerprint, fingerprint))!;
            if (record is null)
            {
                record = new CharacterRecord { Fingerprint = fingerprint, Name = name, FirstSeen = now, LastSeen = now };
                _characters.Add(record);
            }
            else
            {
                record.LastSeen = now;
                if (!record.NameTyped && name is not null) record.Name = name;
            }
            _current = record.Id;
            Dirty = true;
        }
        Changed?.Invoke();
        return record;
    }

    /// <summary>Whether a picture of the character with this fingerprint is wanted: it has none, or the player asked for a new one.</summary>
    public bool WantsPicture(string fingerprint)
    {
        lock (_lock)
            return _characters.FirstOrDefault(c => same(c.Fingerprint, fingerprint)) is { } c && (c.PictureTaken is null || c.Retake);
    }

    /// <summary>The fingerprint's character, if known.</summary>
    public CharacterRecord? ByFingerprint(string fingerprint)
    {
        lock (_lock) return _characters.FirstOrDefault(c => same(c.Fingerprint, fingerprint));
    }

    /// <summary>The picture was saved at <see cref="PicturePath"/>.</summary>
    public void PictureSaved(string id, DateTimeOffset now) => Change(id, c => (c.PictureTaken, c.Retake) = (now, false));

    /// <summary>Take the picture again (the old one stays until then).</summary>
    public void TakeAgain(string id) => Change(id, c => c.Retake = true);

    /// <summary>Typed by the player; empty gives the name back to the reading.</summary>
    public void Rename(string id, string? name) => Change(id, c =>
    {
        var typed = name?.Trim() is { Length: > 0 } n ? n : null;
        (c.Name, c.NameTyped) = (typed ?? (c.NameTyped ? null : c.Name), typed is not null);
    });

    /// <summary>Forgets a character and deletes its picture. Seen again, it is somebody new.</summary>
    public void Forget(string id)
    {
        lock (_lock)
        {
            _characters.RemoveAll(c => c.Id == id);
            if (_current == id) _current = null;
            Dirty = true;
        }
        try
        {
            File.Delete(PicturePath(id));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        Changed?.Invoke();
    }

    private void Change(string id, Action<CharacterRecord> change)
    {
        lock (_lock)
        {
            if (_characters.FirstOrDefault(c => c.Id == id) is not { } c) return;
            change(c);
            Dirty = true;
        }
        Changed?.Invoke();
    }

    /// <summary>The book in <paramref name="folder"/>; empty when there is none or it can't be read.</summary>
    public static CharacterBook Load(string folder, Func<string, string, bool> same)
    {
        var book = new CharacterBook(same, folder);
        if (!File.Exists(book.FilePath)) return book;
        try
        {
            var list = JsonSerializer.Deserialize<List<CharacterRecord?>>(File.ReadAllText(book.FilePath), Json) ?? [];
            book._characters = list.OfType<CharacterRecord>().Where(c => c is { Id.Length: > 0, Fingerprint.Length: > 0 }).DistinctBy(c => c.Id).ToList();
            foreach (var c in book._characters.Where(c => c.PictureTaken is not null && !File.Exists(book.PicturePath(c.Id))))
                c.PictureTaken = null; // the picture was deleted by hand
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // Unreadable: start empty rather than crash.
        }
        return book;
    }

    public void Save()
    {
        lock (_lock)
        {
            Directory.CreateDirectory(folder);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_characters, Json));
            File.Move(temp, FilePath, overwrite: true);
            Dirty = false;
        }
    }
}
