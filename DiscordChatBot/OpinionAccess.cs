// null в результате означает отказ. Глобальный доступ есть только у владельца приложения.
sealed class OpinionAccess
{
    public ulong? GuildId { get; }

    private OpinionAccess(ulong? guildId) => GuildId = guildId;

    public static OpinionAccess? For(ulong requester, ulong? appOwner, ulong? guildId, ulong? guildOwner)
    {
        if (requester == appOwner) return new(null);
        if (guildId is > 0 && requester == guildOwner) return new(guildId);
        return null;
    }

    public static string? ParseQuery(string content, ulong botId)
    {
        const string command = "!мнение";
        content = content.TrimStart();
        while (content.StartsWith($"<@{botId}>") || content.StartsWith($"<@!{botId}>"))
            content = content[(content.IndexOf('>') + 1)..].TrimStart();
        return content.StartsWith(command, StringComparison.OrdinalIgnoreCase)
            ? content[command.Length..].Trim() : null;
    }

    public async Task<MemberRelationship?> FindAsync(RelationshipStore store, string query,
        Func<ulong, ulong, Task<bool>> isMember)
    {
        if (string.IsNullOrWhiteSpace(query)) return null;
        if (ulong.TryParse(query, out var id) || Discord.MentionUtils.TryParseUser(query, out id))
        {
            var member = store.Peek(id);
            if (member is null || string.IsNullOrWhiteSpace(member.Note)) return null;
            if (GuildId is ulong server && !await isMember(server, id)) return null;
            return member;
        }

        // Сначала точные совпадения. Не перебираем весь сервер через REST при коротком запросе.
        const int maxChecks = 10;
        var candidates = store.FindByName(query, maxChecks + 1);
        var checks = 0;
        MemberRelationship? match = null;
        foreach (var candidate in candidates)
        {
            if (match != null && match.DisplayName.Equals(query, StringComparison.OrdinalIgnoreCase)
                && !candidate.DisplayName.Equals(query, StringComparison.OrdinalIgnoreCase)) break;
            if (++checks > maxChecks) return null;
            if (GuildId is ulong server && !await isMember(server, candidate.UserId)) continue;
            if (match != null) return null;
            match = candidate;
        }
        return match;
    }
}
