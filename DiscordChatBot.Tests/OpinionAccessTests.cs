public class OpinionAccessTests
{
    [Fact]
    public void AppOwnerHasGlobalAccessInGuildsAndDMs()
    {
        Assert.Null(Assert.IsType<OpinionAccess>(OpinionAccess.For(1, 1, 42, 2)).GuildId);
        Assert.Null(Assert.IsType<OpinionAccess>(OpinionAccess.For(1, 1, null, null)).GuildId);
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
            ulong? id = byId ? 91UL : null;
            var local = OpinionAccess.For(2, 1, 42, 2)!;
            var global = OpinionAccess.For(1, 1, null, null)!;

            Assert.Null(await local.FindAsync(store, id, "участ", (_, _) => Task.FromResult(false)));
            var member = await local.FindAsync(store, id, "участ",
                (guild, user) => Task.FromResult(guild == 42 && user == 91));
            Assert.Equal("Общая запись", member?.Note);
            Assert.Same(member, await global.FindAsync(store, id, "участ", (_, _) => throw new InvalidOperationException()));
            Assert.Equal(saved, File.ReadAllText(path));
        }
        finally
        {
            dir.Delete(true);
        }
    }
}
