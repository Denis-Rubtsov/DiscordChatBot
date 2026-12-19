using System.Text.Json;

class MemberRelationship
{
    public ulong UserId { get; set; }
    public string DisplayName { get; set; } = "";
    public string Note { get; set; } = "";
    public int MessageCount { get; set; }
    public DateTime LastSeenUtc { get; set; }
}

class RelationshipStore
{
    private readonly string _file;
    private readonly Dictionary<ulong, MemberRelationship> _members;
    private readonly object _lock = new();

    public RelationshipStore(string file)
    {
        _file = file;
        _members = File.Exists(file)
            ? JsonSerializer.Deserialize<Dictionary<ulong, MemberRelationship>>(File.ReadAllText(file)) ?? new()
            : new();
    }

    public MemberRelationship GetOrCreate(ulong userId, string displayName)
    {
        lock (_lock)
        {
            if (!_members.TryGetValue(userId, out var member))
            {
                member = new MemberRelationship { UserId = userId, DisplayName = displayName };
                _members[userId] = member;
            }

            member.DisplayName = displayName;
            member.MessageCount++;
            member.LastSeenUtc = DateTime.UtcNow;
            Save();

            return member;
        }
    }

    // Чтение без побочных эффектов (GetOrCreate накручивает счётчик сообщений).
    public MemberRelationship? Peek(ulong userId)
    {
        lock (_lock)
        {
            return _members.TryGetValue(userId, out var member) ? member : null;
        }
    }

    public MemberRelationship[] FindByName(string name, int limit)
    {
        lock (_lock)
        {
            return _members.Values
                .Where(m => !string.IsNullOrWhiteSpace(m.Note) && m.DisplayName.Contains(name, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(m => m.DisplayName.Equals(name, StringComparison.OrdinalIgnoreCase))
                .Take(limit).ToArray();
        }
    }

    // Заводит запись о человеке, не трогая уже накопленную заметку.
    public void EnsureKnown(ulong userId, string displayName, string initialNote)
    {
        lock (_lock)
        {
            if (_members.TryGetValue(userId, out var existing))
            {
                if (string.IsNullOrWhiteSpace(existing.Note))
                {
                    existing.Note = initialNote;
                    Save();
                }
                return;
            }

            _members[userId] = new MemberRelationship
            {
                UserId = userId,
                DisplayName = displayName,
                Note = initialNote,
                LastSeenUtc = DateTime.UtcNow
            };
            Save();
        }
    }

    public void UpdateNote(ulong userId, string note)
    {
        lock (_lock)
        {
            if (!_members.TryGetValue(userId, out var member)) return;

            member.Note = note;
            Save();
        }
    }

    private void Save()
    {
        var json = JsonSerializer.Serialize(_members, new JsonSerializerOptions { WriteIndented = true });
        var tmp = _file + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, _file, overwrite: true);
    }
}
