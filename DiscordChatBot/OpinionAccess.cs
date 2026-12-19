// null в результате означает отказ. Глобальный доступ есть только у владельца приложения.
sealed class OpinionAccess
{
    public ulong? GuildId { get; }

    public bool RequiresMembership { get; }

    private OpinionAccess(ulong? guildId, bool requiresMembership)
        => (GuildId, RequiresMembership) = (guildId, requiresMembership);

    public OpinionAccess ForServer(ulong guildId)
    {
        if (RequiresMembership || GuildId is not null) throw new InvalidOperationException();
        return new(guildId, false);
    }

    public static OpinionAccess? For(ulong requester, ulong? appOwner, ulong? guildId, ulong? guildOwner)
    {
        if (requester == appOwner) return new(guildId, false);
        if (guildId is > 0 && requester == guildOwner) return new(guildId, true);
        return null;
    }

    public static async Task<OpinionAccess?> AuthorizeAsync(ulong requester, ulong? guildId,
        Func<Task<ulong?>> getApplicationOwner, Func<ulong, Task<ulong?>> getGuildOwner)
    {
        var appOwner = await getApplicationOwner();
        var guildOwner = requester != appOwner && guildId is > 0 ? await getGuildOwner(guildId.Value) : null;
        return For(requester, appOwner, guildId, guildOwner);
    }

    public async Task<bool> CanSendAsync(ulong requester, ulong target, Func<Task<ulong?>> getApplicationOwner,
        Func<ulong, Task<ulong?>> getGuildOwner, Func<ulong, ulong, Task<bool>> isMember)
    {
        if (!RequiresMembership) return requester == await getApplicationOwner();
        return GuildId is ulong server && await isMember(server, target) && requester == await getGuildOwner(server);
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
            var member = store.Peek(GuildId, id);
            if (member is null || string.IsNullOrWhiteSpace(member.Note)) return null;
            if (RequiresMembership && GuildId is ulong server && !await isMember(server, id)) return null;
            return member;
        }

        // Сначала точные совпадения. Не перебираем весь сервер через REST при коротком запросе.
        const int maxChecks = 10;
        var candidates = store.FindByName(GuildId, query, maxChecks + 1);
        var checks = 0;
        MemberRelationship? match = null;
        foreach (var candidate in candidates)
        {
            if (match != null && match.DisplayName.Equals(query, StringComparison.OrdinalIgnoreCase)
                && !candidate.DisplayName.Equals(query, StringComparison.OrdinalIgnoreCase)) break;
            if (++checks > maxChecks) return null;
            if (RequiresMembership && GuildId is ulong server && !await isMember(server, candidate.UserId)) continue;
            if (match != null) return null;
            match = candidate;
        }
        return match;
    }
}
