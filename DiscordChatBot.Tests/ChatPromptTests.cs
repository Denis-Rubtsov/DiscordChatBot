using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using OpenAI;
using OpenAI.Chat;
using OpenAI.Images;

// Перехватываем готовый HTTP-запрос SDK, не обращаясь к OpenAI.
public sealed class ChatPromptTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory();
    private readonly Recorder _recorder = new();
    private readonly HttpClient _http;
    private readonly CatGirlAiService _ai;
    private readonly RelationshipStore _memory;

    public ChatPromptTests()
    {
        _http = new HttpClient(_recorder);
        var options = new OpenAIClientOptions { Transport = new HttpClientPipelineTransport(_http) };
        var prompts = new SystemPromptProvider(null, _dir.FullName, NullLogger<SystemPromptProvider>.Instance);
        File.WriteAllText(Path.Join(_dir.FullName, "12.txt"), "Правила Альфы");
        File.WriteAllText(Path.Join(_dir.FullName, "34.txt"), "Правила Беты");

        _memory = new RelationshipStore(Path.Join(_dir.FullName, "relationships.json"));
        _ai = new CatGirlAiService(new ChatClient("chat", new ApiKeyCredential("fake"), options),
            new ImageClient("image", "fake"), prompts,
            _memory,
            new BotStateStore(Path.Join(_dir.FullName, "state.json")), NullLogger<CatGirlAiService>.Instance);
    }

    public void Dispose()
    {
        _http.Dispose();
        _dir.Delete(recursive: true);
    }

    [Fact]
    public async Task RepliesReadAndUpdateOnlyTheCurrentNote()
    {
        var token = TestContext.Current.CancellationToken;
        _memory.EnsureKnown(12, 1, "Участник", "Первая заметка");
        _memory.EnsureKnown(34, 1, "Участник", "Вторая заметка");
        await _ai.ReplyAsync(12, 101, 1, "Участник", "Привет", cancellationToken: token);
        Assert.Contains("Первая заметка", _recorder.Prompts[0]);
        Assert.DoesNotContain("Вторая заметка", _recorder.Prompts[0]);
        Assert.Equal("Знакомы", _memory.Peek(12, 1)?.Note);
        Assert.Equal("Вторая заметка", _memory.Peek(34, 1)?.Note);

        await _ai.ReplyAsync(12, 102, 1, "Участник", "Другой канал", cancellationToken: token);
        Assert.Contains("Знакомы", _recorder.Prompts[1]);
        await _ai.ReplyAsync(null, 103, 1, "Участник", "Личка", cancellationToken: token);
        Assert.DoesNotContain("Знакомы", _recorder.Prompts[2]);
        Assert.DoesNotContain("Вторая заметка", _recorder.Prompts[2]);
        Assert.Equal(1, _memory.Peek(null, 1)?.MessageCount);
        Assert.Equal(2, _memory.Peek(12, 1)?.MessageCount);
    }

    [Fact]
    public async Task SameUserInTwoGuildsAndDmReceivesOnlyCurrentRules()
    {
        var token = TestContext.Current.CancellationToken;
        await _ai.ReplyAsync(12, 101, 1, "Участник", "Привет", cancellationToken: token);
        await _ai.ReplyAsync(34, 102, 1, "Участник", "Привет", cancellationToken: token);
        await _ai.ReplyAsync(null, 103, 1, "Участник", "Привет", cancellationToken: token);
        Assert.Equal(3, _recorder.Prompts.Count);
        Assert.Contains("Правила Альфы", _recorder.Prompts[0]);
        Assert.DoesNotContain("Правила Беты", _recorder.Prompts[0]);
        Assert.Contains("Правила Беты", _recorder.Prompts[1]);
        Assert.DoesNotContain("Правила Альфы", _recorder.Prompts[1]);
        Assert.DoesNotContain("Правила Альфы", _recorder.Prompts[2]);
        Assert.DoesNotContain("Правила Беты", _recorder.Prompts[2]);
    }

    [Fact]
    public async Task AllOtherChatActionsIncludeTheGuildRules()
    {
        var token = TestContext.Current.CancellationToken;
        await _ai.OpinionAsync(34, "Участник", new MemberRelationship(), token);
        await _ai.GreetNewcomerAsync(34, "Участник", "Бета", token);
        await _ai.InterjectAsync(34, 101, "Привет", token);
        await _ai.PickReactionAsync(34, "Привет", token);
        await _ai.CheckRuleViolationAsync(34, "Участник", "Сообщение", token);

        Assert.Equal(5, _recorder.Prompts.Count);
        Assert.All(_recorder.Prompts, text =>
        {
            Assert.Contains("Правила Беты", text);
            Assert.DoesNotContain("Правила Альфы", text);
            Assert.DoesNotContain("Император", text);
        });
    }

    [Fact]
    public async Task NoRulesSkipsModerationWithoutCallingOpenAi()
    {
        Assert.Null(await _ai.CheckRuleViolationAsync(99, "Участник", "политика", TestContext.Current.CancellationToken));
        Assert.Empty(_recorder.Prompts);
    }

    private sealed class Recorder : HttpMessageHandler
    {
        public List<string> Prompts { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var first = body.RootElement.GetProperty("messages")[0];
            Assert.Equal("system", first.GetProperty("role").GetString());
            Prompts.Add(first.GetProperty("content").GetString()!);

            const string response = """
                {"id":"chat-test","object":"chat.completion","created":1,"model":"chat",
                 "choices":[{"index":0,"finish_reason":"stop","message":{"role":"assistant",
                 "content":"{\"reply\":\"Мяу\",\"relationship_note\":\"Знакомы\",\"image_prompt\":null,\"violates\":false,\"warning\":null}"}}]}
                """;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(response, Encoding.UTF8, "application/json")
            };
        }
    }
}
