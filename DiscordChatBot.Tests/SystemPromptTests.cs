using Microsoft.Extensions.Logging.Abstractions;

public sealed class SystemPromptTests : IDisposable
{
    private const ulong UnionId = 966247933324460043;
    private const string UnionRules = "Ты также хорошо знаешь правила сервера «Вселенский Союз».\n\n1. Тестовое правило.";
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory();
    private string Persona => Path.Combine(_dir.FullName, "persona.txt");
    private string Legacy => Path.Combine(_dir.FullName, "old.txt");
    private string Rules => Path.Combine(_dir.FullName, "guilds");
    private string RuleFile(ulong id) => Path.Combine(Rules, $"{id}.txt");
    private SystemPromptProvider Provider() => new(Persona, Rules, NullLogger<SystemPromptProvider>.Instance);

    public void Dispose() => _dir.Delete(recursive: true);

    [Fact]
    public void DefaultPersonaIsSharedAndHasNoGuildDetails()
    {
        var prompts = Provider();
        File.WriteAllText(Persona, "  \n");
        foreach (var prompt in new[] { prompts.Get(null), prompts.Get(UnionId), prompts.Get(73) })
        {
            Assert.False(prompt.HasRules);
            Assert.Contains("Мурка", prompt.Text);
            Assert.Contains("пиво", prompt.Text);
            Assert.Contains("relationship_note", prompt.Text);
            Assert.DoesNotContain("Вселенский Союз", prompt.Text);
            Assert.DoesNotContain("Император", prompt.Text);
        }
    }

    [Fact]
    public void GuildsAndDirectMessagesDoNotShareRules()
    {
        Directory.CreateDirectory(Rules);
        File.WriteAllText(Persona, "Общая личность");
        File.WriteAllText(RuleFile(UnionId), UnionRules);
        File.WriteAllText(RuleFile(42), "Правило второго сервера");
        File.WriteAllText(RuleFile(0), "Не для лички");
        var prompts = Provider();

        var union = prompts.Get(UnionId);
        Assert.True(union.HasRules);
        Assert.StartsWith("Общая личность", union.Text);
        Assert.EndsWith(UnionRules, union.Text);
        Assert.DoesNotContain("второго сервера", union.Text);

        var other = prompts.Get(42);
        Assert.True(other.HasRules);
        Assert.EndsWith("Правило второго сервера", other.Text);
        Assert.DoesNotContain("Вселенский Союз", other.Text);

        foreach (var prompt in new[] { prompts.Get(null), prompts.Get(99) })
        {
            Assert.False(prompt.HasRules);
            Assert.StartsWith("Общая личность", prompt.Text);
            Assert.DoesNotContain("Вселенский Союз", prompt.Text);
            Assert.DoesNotContain("второго сервера", prompt.Text);
            Assert.DoesNotContain("Не для лички", prompt.Text);
        }
    }

    [Fact]
    public void FilesAreRereadAndEmptyOrDeletedRulesDisableModeration()
    {
        var prompts = Provider();
        Assert.False(prompts.Get(42).HasRules);
        Directory.CreateDirectory(Rules);
        File.WriteAllText(RuleFile(42), " Первое правило \n");
        Assert.EndsWith("Первое правило", prompts.Get(42).Text);

        File.WriteAllText(Persona, " Новая личность\n");
        File.WriteAllText(RuleFile(42), "Второе правило");
        var updated = prompts.Get(42);
        Assert.StartsWith("Новая личность", updated.Text);
        Assert.EndsWith("Второе правило", updated.Text);
        Assert.DoesNotContain("Первое правило", updated.Text);

        File.WriteAllText(RuleFile(42), " \n ");
        Assert.False(prompts.Get(42).HasRules);
        File.Delete(RuleFile(42));
        Assert.False(prompts.Get(42).HasRules);
    }

    [Fact]
    public void ImportPreservesOriginalAndDoesNotOverwriteEdits()
    {
        var prompts = Provider();
        var original = "Личность\r\nв две строки.\r\n\r\n  " + UnionRules;
        File.WriteAllText(Legacy, original);
        prompts.ImportLegacy(Legacy);
        Assert.Equal("Личность\r\nв две строки.", File.ReadAllText(Persona));
        Assert.Equal(UnionRules, File.ReadAllText(RuleFile(UnionId)));
        Assert.Equal(original, File.ReadAllText(Legacy));
        Assert.DoesNotContain(UnionRules, prompts.Get(null).Text);
        Assert.DoesNotContain(UnionRules, prompts.Get(42).Text);

        File.WriteAllText(Persona, "Своя личность");
        File.WriteAllText(RuleFile(UnionId), "Свои правила");
        prompts.ImportLegacy(Legacy);
        Assert.Equal("Своя личность", File.ReadAllText(Persona));
        Assert.Equal("Свои правила", File.ReadAllText(RuleFile(UnionId)));
    }

    [Fact]
    public void LegacyCombinedFileCannotLeakIntoOtherGuildsOrDirectMessages()
    {
        File.WriteAllText(Persona, "Общее\n\n" + UnionRules);
        var prompts = Provider();
        Assert.EndsWith(UnionRules, prompts.Get(UnionId).Text);
        Assert.DoesNotContain(UnionRules, prompts.Get(null).Text);
        Assert.DoesNotContain(UnionRules, prompts.Get(42).Text);
        Directory.CreateDirectory(Rules);
        File.WriteAllText(RuleFile(UnionId), "");
        Assert.False(prompts.Get(UnionId).HasRules);
    }

    [Fact]
    public void UnknownLegacyFormatIsNeverCopiedToPersona()
    {
        File.WriteAllText(Legacy, "Неизвестный формат\n\nЗакрытые сведения");
        var prompts = Provider();
        prompts.ImportLegacy(Legacy);
        Assert.False(File.Exists(Persona));
        Assert.False(File.Exists(RuleFile(UnionId)));
        Assert.DoesNotContain("Закрытые сведения", prompts.Get(null).Text);
    }

    [Fact]
    public void ImportHandlesWrappedTextAndDoesNotRestoreDeletedRules()
    {
        var prompts = Provider();
        var rules = UnionRules.Replace("знаешь правила", "знаешь\n  правила");
        File.WriteAllText(Legacy, "Общее\n\n" + rules);
        prompts.ImportLegacy(Legacy);
        Assert.Equal("Общее", File.ReadAllText(Persona));
        Assert.Equal(rules, File.ReadAllText(RuleFile(UnionId)));

        File.Delete(RuleFile(UnionId));
        prompts.ImportLegacy(Legacy);
        Assert.False(prompts.Get(UnionId).HasRules);
    }
}
