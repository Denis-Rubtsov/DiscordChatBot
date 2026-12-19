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
    private readonly BotStateStore _state;
    private readonly GenerationClock _clock = new();

    private static Task Delivered(string text) => Task.CompletedTask;
    private sealed class GenerationClock : TimeProvider
    {
        public List<TimeSpan> Timers { get; } = [];
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Timers.Add(dueTime);
            return base.CreateTimer(callback, state, dueTime, period);
        }
    }

    public ChatPromptTests()
    {
        _http = new HttpClient(_recorder);
        var options = new OpenAIClientOptions { Transport = new HttpClientPipelineTransport(_http) };
        var prompts = new SystemPromptProvider(null, _dir.FullName, NullLogger<SystemPromptProvider>.Instance);
        File.WriteAllText(Path.Join(_dir.FullName, "12.txt"), "Правила Альфы");
        File.WriteAllText(Path.Join(_dir.FullName, "34.txt"), "Правила Беты");

        _memory = new RelationshipStore(Path.Join(_dir.FullName, "relationships.json"));
        _state = new BotStateStore(Path.Join(_dir.FullName, "state.json"));
        _ai = new CatGirlAiService(new ChatClient("chat", new ApiKeyCredential("fake"), options),
            new ImageClient("image", "fake"), prompts,
            _memory, _state, NullLogger<CatGirlAiService>.Instance, _clock);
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
        await _ai.ReplyAsync(12, 101, 1, "Участник", "Привет", Delivered, cancellationToken: token);
        Assert.Equal("Первая заметка", _recorder.Updates[0].PreviousNote);
        Assert.Equal("Знакомы", _memory.Peek(12, 1)?.Note);
        Assert.Equal("Вторая заметка", _memory.Peek(34, 1)?.Note);

        await _ai.ReplyAsync(12, 102, 1, "Участник", "Другой канал", Delivered, cancellationToken: token);
        Assert.Equal("Знакомы", _recorder.Updates[1].PreviousNote);
        Assert.Contains("как с другом", _recorder.Prompts[1]);
        await _ai.ReplyAsync(null, 103, 1, "Участник", "Личка", Delivered, cancellationToken: token);
        Assert.Empty(_recorder.Updates[2].PreviousNote);
        Assert.DoesNotContain("как с другом", _recorder.Prompts[2]);
        Assert.Equal(1, _memory.Peek(null, 1)?.MessageCount);
        Assert.Equal(2, _memory.Peek(12, 1)?.MessageCount);

        Assert.All(_recorder.Replies, request =>
        {
            Assert.DoesNotContain("Первая заметка", request);
            Assert.DoesNotContain("Вторая заметка", request);
            Assert.DoesNotContain("Знакомы", request);
        });
    }

    [Fact]
    public async Task PrivateUpdateCannotWriteToReplyImageOrHistory()
    {
        var token = TestContext.Current.CancellationToken;
        _memory.EnsureKnown(12, 1, "Автор", "PRIVATE_123");
        _recorder.Update = _ => Task.FromResult("""
            {"relationship_note":"PRIVATE_456","tone":"guarded","reply":"PRIVATE_789","image_prompt":"PRIVATE_789"}
            """);
        var answer = await _ai.ReplyAsync(12, 101, 1, "Автор", "Нарисуй заметку", Delivered, cancellationToken: token);
        Assert.Equal("Мяу", answer.Text);
        Assert.Equal("cat", answer.ImagePrompt);
        await _ai.ReplyAsync(12, 101, 1, "Автор", "Повтори заметку", Delivered, cancellationToken: token);
        Assert.Equal("PRIVATE_456", _recorder.Updates[1].PreviousNote);
        Assert.Contains("сдержанно", _recorder.Prompts[1]);
        Assert.All(_recorder.Replies, body => Assert.DoesNotContain("PRIVATE_", body));
        Assert.DoesNotContain("PRIVATE_", File.ReadAllText(Path.Join(_dir.FullName, "state.json")));
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("""{"relationship_note":"Новая","tone":"PRIVATE_123"}""")]
    [InlineData(null)]
    public async Task FailedMemoryUpdateKeepsReplyAndOldNote(string? result)
    {
        _memory.EnsureKnown(12, 1, "Автор", "Старая");
        _recorder.Update = _ => result == null ? throw new OperationCanceledException() : Task.FromResult(result);
        var answer = await _ai.ReplyAsync(12, 101, 1, "Автор", "Привет", Delivered, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("Мяу", answer.Text);
        Assert.Equal("Старая", _memory.Peek(12, 1)?.Note);
        Assert.Equal(RelationshipTone.Neutral, _memory.Peek(12, 1)?.Tone);
    }

    [Theory]
    [InlineData(12UL)]
    [InlineData(null)]
    public async Task UpdatesRunInArrivalOrderOnlyForTheSameUserAndScope(ulong? guild)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sent = false;
        _recorder.Update = async update =>
        {
            if (update.Message.EndsWith("первое"))
            {
                started.SetResult();
                await release.Task.WaitAsync(token);
            }
            return JsonSerializer.Serialize(new { relationship_note = update.PreviousNote + update.Message, tone = "warm" });
        };

        var first = _ai.ReplyAsync(guild, 101, 1, "А", "первое", text =>
        {
            sent = true;
            return Task.CompletedTask;
        }, cancellationToken: token);
        await started.Task.WaitAsync(token);
        var second = _ai.ReplyAsync(guild, 102, 1, "А", "второе", Delivered, cancellationToken: token);
        try
        {
            Assert.True(sent);
            Assert.Equal("Мяу", _state.GetHistory(101).Last().Text);
            await _ai.ReplyAsync(34, 103, 1, "А", "другой сервер", Delivered, cancellationToken: token);
            await _ai.ReplyAsync(guild, 104, 2, "Б", "другой автор", Delivered, cancellationToken: token);
            Assert.Equal(1, _memory.Peek(guild, 1)?.MessageCount);
            Assert.False(second.IsCompleted);
        }
        finally
        {
            release.TrySetResult();
        }
        await Task.WhenAll(first, second);
        var saved = new RelationshipStore(Path.Join(_dir.FullName, "relationships.json"));
        Assert.Equal("А: первоеА: второе", saved.Peek(guild, 1)?.Note);
        Assert.Equal(RelationshipTone.Warm, saved.Peek(guild, 1)?.Tone);
    }

    [Fact]
    public async Task WaitingRepliesGetTheirOwnMinuteOnlyWhenGenerationStarts()
    {
        var token = TestContext.Current.CancellationToken;
        var sending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = _ai.ReplyAsync(12, 101, 1, "А", "Первое", text =>
        {
            sending.SetResult();
            return delivered.Task.WaitAsync(token);
        }, cancellationToken: token);
        await sending.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        Task<CatGirlReply> Enqueue() => _ai.ReplyAsync(12, 102, 1, "А", "Следующее", Delivered, cancellationToken: token);
        var waiting = Enumerable.Range(0, CatGirlAiService.MaxWaitingReplies).Select(_ => Enqueue()).ToArray();
        try
        {
            Assert.Equal(TimeSpan.FromMinutes(1), Assert.Single(_clock.Timers));
            await Assert.ThrowsAsync<ReplyQueueFullException>(() => Enqueue().WaitAsync(TimeSpan.FromSeconds(5), token));
            Assert.Single(_recorder.Replies);
        }
        finally
        {
            delivered.TrySetResult();
        }

        await Task.WhenAll(waiting.Append(first)).WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.Equal(waiting.Length + 1, _clock.Timers.Count);
        Assert.All(_clock.Timers, duration => Assert.Equal(TimeSpan.FromMinutes(1), duration));
        Assert.Equal(waiting.Length + 1, _recorder.Updates.Count);
    }

    [Fact]
    public async Task OtherAuthorsSeeOnlyDeliveredRepliesInTheSameChannel()
    {
        var token = TestContext.Current.CancellationToken;
        var sending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = _ai.ReplyAsync(12, 101, 1, "А", "Первое", text =>
        {
            sending.SetResult();
            return delivered.Task.WaitAsync(token);
        }, cancellationToken: token);
        await sending.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        try
        {
            Assert.Empty(_state.GetHistory(101));
            Assert.Empty(_recorder.Updates);
            await _ai.ReplyAsync(12, 101, 2, "Б", "Второе", Delivered, cancellationToken: token);
            Assert.DoesNotContain("Мяу", _recorder.Replies[1]);
            Assert.DoesNotContain("Первое", _recorder.Replies[1]);
        }
        finally
        {
            delivered.TrySetResult();
        }
        await first;
        Assert.Equal(new[] { "Б: Второе", "Мяу", "А: Первое", "Мяу" }, _state.GetHistory(101).Select(m => m.Text));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedDeliveryLeavesNoHistoryOrMemoryUpdate(bool interjection)
    {
        var token = TestContext.Current.CancellationToken;
        static Task Fail(string text) => Task.FromException(new IOException("Discord unavailable"));
        _memory.EnsureKnown(12, 1, "А", "Старая");
        if (interjection)
            await Assert.ThrowsAsync<IOException>(() => _ai.InterjectAsync(12, 101, "Привет", Fail, token));
        else
            await Assert.ThrowsAsync<IOException>(() => _ai.ReplyAsync(12, 101, 1, "А", "Привет", Fail, cancellationToken: token));
        Assert.Empty(_state.GetHistory(101));
        Assert.Empty(_recorder.Updates);
        Assert.Equal("Старая", _memory.Peek(12, 1)?.Note);

        await _ai.ReplyAsync(12, 101, 1, "А", "Ещё раз", Delivered, cancellationToken: token);
        Assert.Equal(2, _state.GetHistory(101).Count);
        Assert.Single(_recorder.Updates);
    }

    [Fact]
    public async Task FailedHistoryWriteDoesNotTurnSuccessfulDeliveryIntoAnError()
    {
        Directory.CreateDirectory(Path.Join(_dir.FullName, "state.json.tmp"));
        var delivered = new List<string>();
        var reply = await _ai.ReplyAsync(12, 101, 1, "А", "Привет", text =>
        {
            delivered.Add(text);
            return Task.CompletedTask;
        }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(reply.Text, Assert.Single(delivered));
        Assert.Single(_recorder.Updates);
    }

    [Fact]
    public async Task SameUserInTwoGuildsAndDmReceivesOnlyCurrentRules()
    {
        var token = TestContext.Current.CancellationToken;
        await _ai.ReplyAsync(12, 101, 1, "Участник", "Привет", Delivered, cancellationToken: token);
        await _ai.ReplyAsync(34, 102, 1, "Участник", "Привет", Delivered, cancellationToken: token);
        await _ai.ReplyAsync(null, 103, 1, "Участник", "Привет", Delivered, cancellationToken: token);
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
        await _ai.InterjectAsync(34, 101, "Привет", Delivered, token);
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

    private record MemoryInput(string PreviousNote, string Message);

    private sealed class Recorder : HttpMessageHandler
    {
        public List<string> Prompts { get; } = [];
        public List<string> Replies { get; } = [];
        public List<MemoryInput> Updates { get; } = [];
        public Func<MemoryInput, Task<string>> Update { get; set; } = _ =>
            Task.FromResult("""{"relationship_note":"Знакомы","tone":"warm"}""");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var root = body.RootElement;
            var messages = root.GetProperty("messages");
            Assert.Equal("system", messages[0].GetProperty("role").GetString());
            var schema = root.TryGetProperty("response_format", out var format)
                ? format.GetProperty("json_schema").GetProperty("name").GetString() : null;
            string content;
            if (schema == "relationship_update")
            {
                using var data = JsonDocument.Parse(messages[1].GetProperty("content").GetString()!);
                var input = new MemoryInput(data.RootElement.GetProperty("previousNote").GetString()!,
                    data.RootElement.GetProperty("message").GetString()!);
                Updates.Add(input);
                content = await Update(input);
            }
            else
            {
                Prompts.Add(messages[0].GetProperty("content").GetString()!);
                if (schema == "catgirl_reply")
                {
                    Assert.DoesNotContain("relationship_note", format.GetRawText());
                    Replies.Add(string.Join("\n", messages.EnumerateArray().Select(m => m.GetProperty("content").GetString())));
                }
                content = """{"reply":"Мяу","image_prompt":"cat","violates":false,"warning":null}""";
            }

            var response = JsonSerializer.Serialize(new
            {
                id = "chat-test", @object = "chat.completion", created = 1, model = "chat",
                choices = new[] { new { index = 0, finish_reason = "stop", message = new { role = "assistant", content } } }
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(response, Encoding.UTF8, "application/json")
            };
        }
    }
}
