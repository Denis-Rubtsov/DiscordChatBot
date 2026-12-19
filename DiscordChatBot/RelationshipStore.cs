using System.Text.Json;

enum RelationshipTone { Neutral, Warm, Guarded }

class MemberRelationship
{
    public ulong UserId { get; set; }
    public string DisplayName { get; set; } = "";
    public string Note { get; set; } = "";
    public RelationshipTone Tone { get; set; }
    public int MessageCount { get; set; }
    public DateTime LastSeenUtc { get; set; }
}

class RelationshipStore
{
    private readonly string _file;
    private sealed class Memory
    {
        public required Dictionary<ulong, Dictionary<ulong, MemberRelationship>> Guilds { get; init; }
        public required Dictionary<ulong, MemberRelationship> DirectMessages { get; init; }
    }

    private readonly Memory _memory;
    private bool _legacy;
    private readonly object _lock = new();

    public RelationshipStore(string file)
    {
        _file = file;
        _memory = new Memory { Guilds = new(), DirectMessages = new() };
        if (!File.Exists(file)) return;

        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        var root = doc.RootElement;
        if (root.TryGetProperty(nameof(Memory.Guilds), out _))
        {
            _memory = root.Deserialize<Memory>() ?? throw new InvalidDataException("Пустая память отношений");
            return;
        }

        // Раньше в корне хранился словарь по ID пользователей, без указания сервера.
        _memory.Guilds[KnownGuilds.Union] = root.Deserialize<Dictionary<ulong, MemberRelationship>>()
            ?? throw new InvalidDataException("Не удалось прочитать старые записи об отношениях");
        _legacy = true;
    }

    private Dictionary<ulong, MemberRelationship>? Members(ulong? guildId)
        => guildId is ulong id ? _memory.Guilds.GetValueOrDefault(id) : _memory.DirectMessages;

    private Dictionary<ulong, MemberRelationship> GetOrCreateMembers(ulong? guildId)
    {
        if (guildId is not ulong id) return _memory.DirectMessages;
        if (!_memory.Guilds.TryGetValue(id, out var members))
            _memory.Guilds[id] = members = new();
        return members;
    }

    public MemberRelationship GetOrCreate(ulong? guildId, ulong userId, string displayName)
    {
        lock (_lock)
        {
            var members = GetOrCreateMembers(guildId);
            if (!members.TryGetValue(userId, out var member))
            {
                member = new MemberRelationship { UserId = userId, DisplayName = displayName };
                members[userId] = member;
            }

            member.DisplayName = displayName;
            member.MessageCount++;
            member.LastSeenUtc = DateTime.UtcNow;
            Save();

            return member;
        }
    }

    // Чтение без побочных эффектов (GetOrCreate накручивает счётчик сообщений).
    public MemberRelationship? Peek(ulong? guildId, ulong userId)
    {
        lock (_lock)
        {
            return Members(guildId)?.GetValueOrDefault(userId);
        }
    }

    public MemberRelationship[] FindByName(ulong? guildId, string name, int limit)
    {
        lock (_lock)
        {
            var members = Members(guildId);
            if (members is null) return [];
            return members.Values
                .Where(m => !string.IsNullOrWhiteSpace(m.Note) && m.DisplayName.Contains(name, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(m => m.DisplayName.Equals(name, StringComparison.OrdinalIgnoreCase))
                .Take(limit).ToArray();
        }
    }

    // Заводит запись о человеке, не трогая уже накопленную заметку.
    public void EnsureKnown(ulong guildId, ulong userId, string displayName, string initialNote)
    {
        lock (_lock)
        {
            var members = GetOrCreateMembers(guildId);
            if (members.TryGetValue(userId, out var existing))
            {
                if (string.IsNullOrWhiteSpace(existing.Note))
                {
                    existing.Note = initialNote;
                    Save();
                }
                return;
            }

            members[userId] = new MemberRelationship
            {
                UserId = userId,
                DisplayName = displayName,
                Note = initialNote,
                LastSeenUtc = DateTime.UtcNow
            };
            Save();
        }
    }

    public void UpdateNote(ulong? guildId, ulong userId, string note, RelationshipTone tone = RelationshipTone.Neutral)
    {
        lock (_lock)
        {
            if (Members(guildId)?.GetValueOrDefault(userId) is not { } member) return;

            var previous = (member.Note, member.Tone);
            (member.Note, member.Tone) = (note, tone);
            try
            {
                Save();
            }
            catch
            {
                (member.Note, member.Tone) = previous;
                throw;
            }
        }
    }

    private void Save()
    {
        var json = JsonSerializer.Serialize(_memory, new JsonSerializerOptions { WriteIndented = true });
        var tmp = _file + ".tmp";
        File.WriteAllText(tmp, json);
        if (_legacy)
        {
            var backup = _file + ".legacy.bak";
            if (File.Exists(backup))
                backup = $"{_file}.legacy.{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.bak";
            File.Copy(_file, backup);
        }
        File.Move(tmp, _file, overwrite: true);
        _legacy = false;
    }
}
