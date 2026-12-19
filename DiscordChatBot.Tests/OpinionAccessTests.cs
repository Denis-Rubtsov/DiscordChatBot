public class OpinionAccessTests
{
    [Fact]
    public void AppOwnerHasGlobalAccessInGuildsAndDMs()
    {
        Assert.Equal(42UL, Assert.IsType<OpinionAccess>(OpinionAccess.For(1, 1, 42, 2)).GuildId);
        Assert.Null(Assert.IsType<OpinionAccess>(OpinionAccess.For(1, 1, null, null)).GuildId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(42UL)]
    public async Task ApplicationOwnershipIsCheckedAgainBeforeDelivery(ulong? server)
    {
        ulong? owner = 1;
        Task<ulong?> GetOwner() => Task.FromResult(owner);
        var access = Assert.IsType<OpinionAccess>(await OpinionAccess.AuthorizeAsync(1, null, GetOwner,
            _ => throw new InvalidOperationException()));
        if (server is ulong id) access = access.ForServer(id);

        Task<bool> CanSend() => access.CanSendAsync(1, 91, GetOwner, _ => throw new InvalidOperationException(), (_, _) => throw new InvalidOperationException());
        Assert.True(await CanSend());
        owner = 2;
        Assert.False(await CanSend());
        Assert.Null(OpinionAccess.For(1, await GetOwner(), null, null));
        Assert.NotNull(OpinionAccess.For(2, await GetOwner(), null, null));
        owner = null;
        Assert.False(await CanSend());
    }

    [Fact]
    public async Task GuildOwnerAndMembershipAreBothCheckedAgainBeforeDelivery()
    {
        var access = OpinionAccess.For(2, 1, 42, 2)!;
        Task<bool> CanSend(ulong owner, bool member) => access.CanSendAsync(2, 91,
            () => throw new InvalidOperationException(), id => Task.FromResult<ulong?>(id == 42 ? owner : null),
            (guild, target) => Task.FromResult(member && guild == 42 && target == 91));
        Assert.True(await CanSend(2, true));
        Assert.False(await CanSend(3, true));
        Assert.False(await CanSend(2, false));
    }

    [Fact]
    public async Task GuildTransferRequiresAFreshLookupForEachAuthorizationAndDelivery()
    {
        var owners = new Queue<ulong?>([2, 3, 3, 3, null]);
        Task<ulong?> GuildOwner(ulong id)
        {
            Assert.Equal(42UL, id);
            return Task.FromResult(owners.Dequeue());
        }
        static Task<ulong?> AppOwner() => Task.FromResult<ulong?>(1);
        static Task<bool> Member(ulong guild, ulong user) => Task.FromResult(true);

        var old = Assert.IsType<OpinionAccess>(await OpinionAccess.AuthorizeAsync(2, 42, AppOwner, GuildOwner));
        Assert.False(await old.CanSendAsync(2, 91, AppOwner, GuildOwner, Member));
        Assert.Null(await OpinionAccess.AuthorizeAsync(2, 42, AppOwner, GuildOwner));
        var current = Assert.IsType<OpinionAccess>(await OpinionAccess.AuthorizeAsync(3, 42, AppOwner, GuildOwner));
        Assert.False(await current.CanSendAsync(3, 91, AppOwner, GuildOwner, Member));
        Assert.Empty(owners);
    }

    [Fact]
    public void GuildOwnerCanOnlyRequestFromTheirOwnGuild()
    {
        Assert.Equal(42UL, OpinionAccess.For(2, 1, 42, 2)?.GuildId);
        Assert.Null(OpinionAccess.For(2, 1, 43, 3));
        Assert.Null(OpinionAccess.For(2, 1, null, null));
    }

    [Fact]
    public void MissingOwnersAndOtherMembersHaveNoAccess()
    {
        Assert.Null(OpinionAccess.For(3, 1, 42, 2));
        Assert.Null(OpinionAccess.For(3, null, 42, null));
        Assert.Null(OpinionAccess.For(3, null, null, null));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GuildOwnerMustHaveCurrentMemberForBothLookupModes(bool byId)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "relationships.json");
            const string saved = """{"91":{"UserId":91,"DisplayName":"Участник","Note":"Общая запись","MessageCount":5}}""";
            File.WriteAllText(path, saved);
            var store = new RelationshipStore(path);
            var query = byId ? "91" : "участ";
            var local = OpinionAccess.For(2, 1, KnownGuilds.Union, 2)!;
            var global = OpinionAccess.For(1, 1, null, null)!.ForServer(KnownGuilds.Union);

            Assert.Null(await local.FindAsync(store, query, (_, _) => Task.FromResult(false)));
            var member = await local.FindAsync(store, query,
                (guild, user) => Task.FromResult(guild == KnownGuilds.Union && user == 91));
            Assert.Equal("Общая запись", member?.Note);
            Assert.Same(member, await global.FindAsync(store, query, (_, _) => throw new InvalidOperationException()));
            Assert.Equal(saved, File.ReadAllText(path));
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Theory]
    [InlineData("<@123> !мнение <@!91>", "<@!91>")]
    [InlineData("<@!123>!МНЕНИЕ 91", "91")]
    [InlineData("!мнение Участник", "Участник")]
    [InlineData("<@123> привет", null)]
    public void CommandUsesOnlyTheExplicitArgument(string content, string? expected)
    {
        Assert.Equal(expected, OpinionAccess.ParseQuery(content, 123));
    }

    [Fact]
    public async Task LookupFiltersNamesakesByGuildAndRejectsAmbiguity()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var store = new RelationshipStore(Path.Combine(dir.FullName, "relationships.json"));
            store.EnsureKnown(42, 91, "Тёзка", "Другой сервер");
            store.EnsureKnown(42, 92, "Тёзка", "Наш сервер");
            var access = OpinionAccess.For(2, 1, 42, 2)!;
            var found = await access.FindAsync(store, "тёзка", (_, id) => Task.FromResult(id == 92));
            Assert.Equal(92UL, found?.UserId);
            Assert.Null(await access.FindAsync(store, "тёзка", (_, _) => Task.FromResult(true)));
            var mentioned = await access.FindAsync(store, "<@!92>", (_, _) => Task.FromResult(true));
            Assert.Same(found, mentioned);
        }
        finally
        {
            dir.Delete(true);
        }
    }
}
