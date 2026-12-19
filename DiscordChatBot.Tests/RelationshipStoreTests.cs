public sealed class RelationshipStoreTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory();
    private string FilePath => Path.Join(_dir.FullName, "relationships.json");
    public void Dispose() => _dir.Delete(true);

    [Fact]
    public void LegacyNotesBelongOnlyToUnionAndSurviveMigration()
    {
        const string old = """
            {"91":{"UserId":91,"DisplayName":"Старое имя","Note":"До переноса","MessageCount":7,"LastSeenUtc":"2026-05-06T14:00:00Z"}}
            """;
        File.WriteAllText(FilePath, old);
        var store = new RelationshipStore(FilePath);
        Assert.Equal("До переноса", store.Peek(966247933324460043, 91)?.Note);
        Assert.Null(store.Peek(null, 91));
        Assert.Null(store.Peek(42, 91));
        Assert.Empty(store.FindByName(42, "Старое", 10));
        Assert.Equal(old, File.ReadAllText(FilePath));

        store.EnsureKnown(42, 91, "Новое имя", "На другом сервере");
        store.GetOrCreate(null, 91, "Личное имя");
        store.UpdateNote(null, 91, "Личная заметка");
        var reopened = new RelationshipStore(FilePath);
        var union = Assert.IsType<MemberRelationship>(reopened.Peek(KnownGuilds.Union, 91));
        Assert.Equal("До переноса", union.Note);
        Assert.Equal("Старое имя", union.DisplayName);
        Assert.Equal(7, union.MessageCount);
        Assert.Equal(new DateTime(2026, 5, 6, 14, 0, 0, DateTimeKind.Utc), union.LastSeenUtc);
        Assert.Equal("Личная заметка", reopened.Peek(null, 91)?.Note);
        Assert.Equal("На другом сервере", reopened.Peek(42, 91)?.Note);
        reopened.UpdateNote(42, 91, "Обновление");
        Assert.Equal(old, File.ReadAllText(FilePath + ".legacy.bak"));
    }

    [Fact]
    public void MigratingAgainAfterRollbackBacksUpBothLegacyFiles()
    {
        const string first = """{"91":{"UserId":91,"Note":"До отката"}}""";
        const string second = """{"91":{"UserId":91,"Note":"После отката"}}""";
        File.WriteAllText(FilePath, first);
        new RelationshipStore(FilePath).GetOrCreate(null, 1, "Мурка");
        File.WriteAllText(FilePath, second);
        var store = new RelationshipStore(FilePath);
        store.GetOrCreate(12, 1, "Мурка");
        store.GetOrCreate(12, 1, "Мурка");

        Assert.Equal(first, File.ReadAllText(FilePath + ".legacy.bak"));
        var backup = Assert.Single(Directory.GetFiles(_dir.FullName, "relationships.json.legacy.*.bak"));
        Assert.Equal(second, File.ReadAllText(backup));
        Assert.Equal("После отката", new RelationshipStore(FilePath).Peek(KnownGuilds.Union, 91)?.Note);
    }

    [Theory]
    [InlineData("91")]
    [InlineData("Участник")]
    [InlineData("<@91>")]
    public async Task OpinionNeverFallsBackToAnotherGuildOrDm(string query)
    {
        var store = new RelationshipStore(FilePath);
        store.GetOrCreate(null, 91, "Участник");
        store.UpdateNote(null, 91, "Личка");
        store.EnsureKnown(12, 91, "Участник", "Сервер 12");
        var owner = OpinionAccess.For(1, 1, null, null)!;
        var local = OpinionAccess.For(2, 1, 34, 2)!;
        static Task<bool> Member(ulong guild, ulong id) => Task.FromResult(true);

        Assert.Null(await local.FindAsync(store, query, Member));
        Assert.Throws<InvalidOperationException>(() => local.ForServer(12));
        store.EnsureKnown(34, 91, "Участник", "Сервер 34");
        Assert.Equal("Сервер 34", (await local.FindAsync(store, query, Member))?.Note);
        Assert.Equal("Сервер 12", (await owner.ForServer(12).FindAsync(store, query, Member))?.Note);
        Assert.Equal("Личка", (await owner.FindAsync(store, query, Member))?.Note);
        Assert.Null(await owner.ForServer(56).FindAsync(store, query, Member));
    }
}
