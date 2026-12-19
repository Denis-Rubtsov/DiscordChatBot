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

    public async Task<MemberRelationship?> FindAsync(RelationshipStore store, ulong? targetId, string query,
        Func<ulong, ulong, Task<bool>> isMember)
    {
        if (targetId is null && string.IsNullOrWhiteSpace(query)) return null;
        var member = targetId is ulong id ? store.Peek(id) : store.FindByName(query);
        if (member is null || string.IsNullOrWhiteSpace(member.Note)) return null;
        if (GuildId is ulong server && !await isMember(server, member.UserId)) return null;
        return member;
    }
}
