using System.Net;
using System.Text;
using System.Text.Json;
using NUnit.Framework;

namespace Jungbluth11.NextcloudNotesClient.Tests;

[TestFixture]
public sealed class NextcloudNotesClientTests
{
    [SetUp]
    public void SetUp()
    {
        _handler = new();
        _httpClient = new(_handler) {BaseAddress = new(ApiUrl)};
        _options = new();
        _client = new(_httpClient, _options);
    }

    [TearDown]
    public void TearDown()
    {
        _client.Dispose();
        _httpClient.Dispose();
    }

    private const string ApiUrl = "https://cloud.example.test/index.php/apps/notes/api/v1/";
    private const string NoteJson = """
        {"id":42,"title":"Local title","content":"Local content","category":"Work","favorite":true,
        "modified":1700000000,"etag":"local-tag","readonly":false}
        """;
    private const string ServerNoteJson = """
        {"id":42,"title":"Server title","content":"Server content","etag":"server-tag","readonly":false}
        """;
    private const string SettingsJson = """
        {"fileSuffix":".md","notesPath":"Notes"}
        """;

    private HttpClient _httpClient = null!;
    private NextcloudNotesClient _client = null!;
    private NextcloudNotesClientOptions _options = null!;
    private TestHttpMessageHandler _handler = null!;

    private static NextcloudNote CreateLocalNote() => new()
    {
        Id = 42,
        Title = "Local title",
        Content = "Local content",
        Category = "Work",
        Favorite = true,
        ETag = "local-tag"
    };

    private void ArrangeConflict(ConflictResolutionStrategy strategy, string serverNote = ServerNoteJson)
    {
        _options.ResolvePreconditionFailed = true;
        _options.ConflictResolutionStrategy = strategy;
        _handler.Enqueue(HttpStatusCode.PreconditionFailed, "Conflict");
        _handler.Enqueue(HttpStatusCode.OK, serverNote);
    }

    private void AssertConflictRequests(int count)
    {
        Assert.That(_handler.Requests, Has.Count.EqualTo(count));
        Assert.That(AssertRequest(0, HttpMethod.Put, "notes/42").IfMatch, Is.EqualTo("\"local-tag\""));
        AssertRequest(1, HttpMethod.Get, "notes/42");
    }

    private CapturedRequest AssertRequest(int index, HttpMethod method, string path)
    {
        Assert.That(_handler.Requests.Count, Is.GreaterThan(index));
        CapturedRequest request = _handler.Requests[index];

        Assert.That(request.Method, Is.EqualTo(method));
        Assert.That(request.Url, Is.EqualTo(ApiUrl + path));

        return request;
    }

    [Test]
    public void ConstructorRejectsInsecureServerUrl()
    {
        Assert.Throws<ArgumentException>(() => new NextcloudNotesClient("http://cloud.example.test", "user", "password"));
    }

    [Test]
    public void ConstructorRejectsNullHttpClient()
    {
        Assert.Throws<ArgumentNullException>(() => new NextcloudNotesClient(null!));
    }

    [TestCase("Local title", "Local content", "Work", true)]
    [TestCase("", "", "", false)]
    public async Task CreateNoteAsyncPostsNoteAndReturnsCreatedNote(string title, string content, string category, bool favorite)
    {
        _handler.Enqueue(HttpStatusCode.Created, NoteJson);

        NextcloudNote result = await _client.CreateNoteAsync(title, content, category, favorite);

        CapturedRequest request = AssertRequest(0, HttpMethod.Post, "notes");
        using JsonDocument document = JsonDocument.Parse(request.Body!);
        JsonElement payload = document.RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(payload.GetProperty("title").GetString(), Is.EqualTo(title));
            Assert.That(payload.GetProperty("content").GetString(), Is.EqualTo(content));
            Assert.That(payload.GetProperty("category").GetString(), Is.EqualTo(category));
            Assert.That(payload.GetProperty("favorite").GetBoolean(), Is.EqualTo(favorite));
            Assert.That(payload.TryGetProperty("modified", out _), Is.False);
            Assert.That(result.Id, Is.EqualTo(42));
            Assert.That(result.ETag, Is.EqualTo("local-tag"));
            Assert.That(_handler.Requests, Has.Count.EqualTo(1));
        }
    }

    [TestCase(null, "content", "category", "title")]
    [TestCase("title", null, "category", "content")]
    [TestCase("title", "content", null, "category")]
    public void CreateNoteAsyncRejectsNullArguments(string? title, string? content, string? category, string parameterName)
    {
        ArgumentNullException? exception = Assert.ThrowsAsync<ArgumentNullException>(async () =>
            await _client.CreateNoteAsync(title!, content!, category!));

        Assert.That(exception!.ParamName, Is.EqualTo(parameterName));
        Assert.That(_handler.Requests, Is.Empty);
    }

    [Test]
    public async Task CreateNoteAsyncUsesDefaultCategoryAndFavorite()
    {
        _handler.Enqueue(HttpStatusCode.Created, NoteJson);

        await _client.CreateNoteAsync("Title", "Content");

        using JsonDocument document = JsonDocument.Parse(AssertRequest(0, HttpMethod.Post, "notes").Body!);
        Assert.That(document.RootElement.GetProperty("category").GetString(), Is.Empty);
        Assert.That(document.RootElement.GetProperty("favorite").GetBoolean(), Is.False);
    }

    [Test]
    public async Task DeleteNoteAsyncDeletesRequestedNote()
    {
        _handler.Enqueue(HttpStatusCode.NoContent);

        await _client.DeleteNoteAsync(42);

        Assert.That(AssertRequest(0, HttpMethod.Delete, "notes/42").Body, Is.Null);
        Assert.That(_handler.Requests, Has.Count.EqualTo(1));
    }

    [TestCase(0)]
    [TestCase(-1)]
    public void DeleteNoteAsyncRejectsNonPositiveId(int id)
    {
        Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await _client.DeleteNoteAsync(id));
        Assert.That(_handler.Requests, Is.Empty);
    }

    [Test]
    public void DeleteNoteAsyncReportsServerError()
    {
        _handler.Enqueue(HttpStatusCode.NotFound, "Missing note");

        NextcloudNotesException? exception = Assert.ThrowsAsync<NextcloudNotesException>(async () =>
            await _client.DeleteNoteAsync(42));

        Assert.That(exception!.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(exception.ResponseBody, Is.EqualTo("Missing note"));
        AssertRequest(0, HttpMethod.Delete, "notes/42");
    }

    [Test]
    public async Task DisposeKeepsSuppliedHttpClientUsable()
    {
        _handler.Enqueue(HttpStatusCode.OK, NoteJson);

        _client.Dispose();

        using HttpResponseMessage response = await _httpClient.GetAsync("notes/42");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        AssertRequest(0, HttpMethod.Get, "notes/42");
    }

    [Test]
    public void DisposeReleasesOwnedHttpClient()
    {
        using NextcloudNotesClient client = new("https://cloud.example.test", "user", "password");

        client.Dispose();

        Assert.ThrowsAsync<ObjectDisposedException>(async () => await client.GetNoteAsync(42));
    }

    [Test]
    public async Task GetNoteAsyncDeserializesNote()
    {
        _handler.Enqueue(HttpStatusCode.OK, NoteJson);

        NextcloudNote result = await _client.GetNoteAsync(42);

        Assert.That(AssertRequest(0, HttpMethod.Get, "notes/42").Body, Is.Null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Id, Is.EqualTo(42));
            Assert.That(result.Title, Is.EqualTo("Local title"));
            Assert.That(result.Content, Is.EqualTo("Local content"));
            Assert.That(result.Category, Is.EqualTo("Work"));
            Assert.That(result.Favorite, Is.True);
            Assert.That(result.Modified, Is.EqualTo(1700000000));
            Assert.That(result.ETag, Is.EqualTo("local-tag"));
            Assert.That(result.ReadOnly, Is.False);
        }
    }

    [Test]
    public void GetNoteAsyncPropagatesCancellation()
    {
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        Assert.CatchAsync<OperationCanceledException>(async () => await _client.GetNoteAsync(42, cancellation.Token));
    }

    [Test]
    public void GetNoteAsyncRejectsMalformedJsonResponse()
    {
        _handler.Enqueue(HttpStatusCode.OK, "{");

        Assert.CatchAsync<JsonException>(async () => await _client.GetNoteAsync(42));
    }

    [TestCase(0)]
    [TestCase(-1)]
    public void GetNoteAsyncRejectsNonPositiveId(int id)
    {
        Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await _client.GetNoteAsync(id));
        Assert.That(_handler.Requests, Is.Empty);
    }

    [Test]
    public void GetNoteAsyncRejectsNullJsonResponse()
    {
        _handler.Enqueue(HttpStatusCode.OK, "null");

        Assert.ThrowsAsync<InvalidOperationException>(async () => await _client.GetNoteAsync(42));
    }

    [TestCase(HttpStatusCode.Unauthorized, "Authentication failed")]
    [TestCase(HttpStatusCode.Forbidden, "The operation is not permitted")]
    [TestCase(HttpStatusCode.NotFound, "The requested note or API resource was not found")]
    [TestCase(HttpStatusCode.BadRequest, "The server rejected the request")]
    [TestCase(HttpStatusCode.InternalServerError, "HTTP 500")]
    public void GetNoteAsyncReportsHttpErrors(HttpStatusCode statusCode, string message)
    {
        const string responseBody = "{\"error\":\"Request failed\"}";
        _handler.Enqueue(statusCode, responseBody);

        NextcloudNotesException? exception = Assert.ThrowsAsync<NextcloudNotesException>(async () =>
            await _client.GetNoteAsync(42));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(exception!.StatusCode, Is.EqualTo(statusCode));
            Assert.That(exception.ResponseBody, Is.EqualTo(responseBody));
            Assert.That(exception.Message, Does.Contain(message));
        }
    }

    [TestCase(null, "notes")]
    [TestCase("", "notes?category=")]
    [TestCase("Work & Home/2026", "notes?category=Work%20%26%20Home%2F2026")]
    public async Task GetNotesAsyncFiltersCategoryAndReturnsNotes(string? category, string path)
    {
        _handler.Enqueue(HttpStatusCode.OK, $"[{NoteJson},{ServerNoteJson}]");

        IReadOnlyList<NextcloudNote> result = await _client.GetNotesAsync(category);

        Assert.That(AssertRequest(0, HttpMethod.Get, path).Body, Is.Null);
        Assert.That(result.Select(note => note.Title), Is.EqualTo(new[] {"Local title", "Server title"}));
    }

    [Test]
    public async Task GetNotesAsyncReturnsEmptyList()
    {
        _handler.Enqueue(HttpStatusCode.OK, "[]");

        IReadOnlyList<NextcloudNote> result = await _client.GetNotesAsync();

        Assert.That(result, Is.Empty);
        AssertRequest(0, HttpMethod.Get, "notes");
    }

    [Test]
    public async Task GetSettingsAsyncDeserializesSettings()
    {
        _handler.Enqueue(HttpStatusCode.OK, SettingsJson);

        NextcloudNotesSettings result = await _client.GetSettingsAsync();

        Assert.That(AssertRequest(0, HttpMethod.Get, "settings").Body, Is.Null);
        Assert.That(result.FileSuffix, Is.EqualTo(".md"));
        Assert.That(result.NotesPath, Is.EqualTo("Notes"));
    }

    [TestCase(ConflictResolutionStrategy.ServerFirst)]
    [TestCase(ConflictResolutionStrategy.ClientFirst)]
    public async Task UpdateNoteAsyncHonorsConflictResolverChoice(ConflictResolutionStrategy choice)
    {
        ArrangeConflict(ConflictResolutionStrategy.Ask);

        if (choice == ConflictResolutionStrategy.ClientFirst)
        {
            _handler.Enqueue(HttpStatusCode.OK, NoteJson);
        }

        NextcloudNote note = CreateLocalNote();
        using CancellationTokenSource cancellation = new();
        int calls = 0;
        _options.ConflictResolver = (local, server, token) =>
        {
            calls++;
            Assert.That(local, Is.SameAs(note));
            Assert.That(server.Title, Is.EqualTo("Server title"));
            Assert.That(server.ETag, Is.EqualTo("server-tag"));
            Assert.That(token, Is.EqualTo(cancellation.Token));

            return new(choice);
        };

        NextcloudNote result = await _client.UpdateNoteAsync(note, cancellationToken: cancellation.Token);

        Assert.That(calls, Is.EqualTo(1));
        Assert.That(result.Title, Is.EqualTo(choice == ConflictResolutionStrategy.ServerFirst ? "Server title" : note.Title));
        AssertConflictRequests(choice == ConflictResolutionStrategy.ServerFirst ? 2 : 3);
    }

    [TestCase("local-tag", true, "\"local-tag\"")]
    [TestCase("\"local-tag\"", true, "\"local-tag\"")]
    [TestCase(" local-tag ", true, "\"local-tag\"")]
    [TestCase("local-tag", false, null)]
    [TestCase(null, true, null)]
    [TestCase(" ", true, null)]
    public async Task UpdateNoteAsyncPutsChangesWithExpectedETag(string? etag, bool useETag, string? expectedHeader)
    {
        _handler.Enqueue(HttpStatusCode.OK, ServerNoteJson);
        NextcloudNote note = CreateLocalNote();
        note.ETag = etag;
        long before = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        NextcloudNote result = await _client.UpdateNoteAsync(note, useETag);

        long after = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        CapturedRequest request = AssertRequest(0, HttpMethod.Put, "notes/42");
        using JsonDocument document = JsonDocument.Parse(request.Body!);
        JsonElement payload = document.RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(request.IfMatch, Is.EqualTo(expectedHeader));
            Assert.That(payload.GetProperty("title").GetString(), Is.EqualTo(note.Title));
            Assert.That(payload.GetProperty("content").GetString(), Is.EqualTo(note.Content));
            Assert.That(payload.GetProperty("category").GetString(), Is.EqualTo(note.Category));
            Assert.That(payload.GetProperty("favorite").GetBoolean(), Is.EqualTo(note.Favorite));
            Assert.That(payload.GetProperty("modified").GetInt64(), Is.InRange(before, after));
            Assert.That(payload.TryGetProperty("id", out _), Is.False);
            Assert.That(payload.TryGetProperty("etag", out _), Is.False);
            Assert.That(result.Title, Is.EqualTo("Server title"));
            Assert.That(result.ETag, Is.EqualTo("server-tag"));
        }
    }

    [Test]
    public void UpdateNoteAsyncRejectsConflictWithoutRequiredResolver()
    {
        ArrangeConflict(ConflictResolutionStrategy.Ask);

        InvalidOperationException? exception = Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await _client.UpdateNoteAsync(CreateLocalNote()));

        Assert.That(exception!.InnerException, Is.TypeOf<NextcloudNotesException>());
        AssertConflictRequests(2);
    }

    [Test]
    public void UpdateNoteAsyncRejectsInvalidResolverChoice()
    {
        ArrangeConflict(ConflictResolutionStrategy.Ask);
        _options.ConflictResolver = (_, _, _) => new(ConflictResolutionStrategy.Ask);

        Assert.ThrowsAsync<InvalidOperationException>(async () => await _client.UpdateNoteAsync(CreateLocalNote()));
        AssertConflictRequests(2);
    }

    [TestCase(0)]
    [TestCase(-1)]
    public void UpdateNoteAsyncRejectsNonPositiveId(int id)
    {
        NextcloudNote note = new() {Id = id};

        Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await _client.UpdateNoteAsync(note));
        Assert.That(_handler.Requests, Is.Empty);
    }

    [Test]
    public void UpdateNoteAsyncRejectsNullNote()
    {
        Assert.ThrowsAsync<ArgumentNullException>(async () => await _client.UpdateNoteAsync(null!));
        Assert.That(_handler.Requests, Is.Empty);
    }

    [Test]
    public void UpdateNoteAsyncRejectsReadOnlyNote()
    {
        NextcloudNote note = new() {Id = 42, ReadOnly = true};

        Assert.ThrowsAsync<InvalidOperationException>(async () => await _client.UpdateNoteAsync(note));
        Assert.That(_handler.Requests, Is.Empty);
    }

    [Test]
    public void UpdateNoteAsyncRejectsReadOnlyServerNoteWithClientFirstStrategy()
    {
        ArrangeConflict(ConflictResolutionStrategy.ClientFirst, """
            {"id":42,"title":"Server title","etag":"server-tag","readonly":true}
            """);

        Assert.ThrowsAsync<InvalidOperationException>(async () => await _client.UpdateNoteAsync(CreateLocalNote()));
        AssertConflictRequests(2);
    }

    [Test]
    public void UpdateNoteAsyncReportsConflictWhenResolutionDisabled()
    {
        _handler.Enqueue(HttpStatusCode.PreconditionFailed, "Conflict");

        NextcloudNotesException? exception = Assert.ThrowsAsync<NextcloudNotesException>(async () =>
            await _client.UpdateNoteAsync(CreateLocalNote()));

        Assert.That(exception!.StatusCode, Is.EqualTo(HttpStatusCode.PreconditionFailed));
        Assert.That(exception.ResponseBody, Is.EqualTo("Conflict"));
        Assert.That(exception.Message, Does.Contain("ETag conflict"));
        Assert.That(AssertRequest(0, HttpMethod.Put, "notes/42").IfMatch, Is.EqualTo("\"local-tag\""));
        Assert.That(_handler.Requests, Has.Count.EqualTo(1));
    }

    [Test]
    public void UpdateNoteAsyncReportsFailureToRetrieveServerNote()
    {
        _options.ResolvePreconditionFailed = true;
        _options.ConflictResolutionStrategy = ConflictResolutionStrategy.ClientFirst;
        _handler.Enqueue(HttpStatusCode.PreconditionFailed, "Conflict");
        _handler.Enqueue(HttpStatusCode.NotFound, "Missing note");

        NextcloudNotesException? exception = Assert.ThrowsAsync<NextcloudNotesException>(async () =>
            await _client.UpdateNoteAsync(CreateLocalNote()));

        Assert.That(exception!.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(exception.ResponseBody, Is.EqualTo("Missing note"));
        AssertConflictRequests(2);
    }

    [Test]
    public void UpdateNoteAsyncReportsNonConflictErrorWithoutRetry()
    {
        _options.ResolvePreconditionFailed = true;
        _options.ConflictResolutionStrategy = ConflictResolutionStrategy.ClientFirst;
        _handler.Enqueue(HttpStatusCode.Forbidden, "Forbidden");

        NextcloudNotesException? exception = Assert.ThrowsAsync<NextcloudNotesException>(async () =>
            await _client.UpdateNoteAsync(CreateLocalNote()));

        Assert.That(exception!.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(_handler.Requests, Has.Count.EqualTo(1));
    }

    [Test]
    public void UpdateNoteAsyncReportsSecondConflictWithoutFurtherRetry()
    {
        ArrangeConflict(ConflictResolutionStrategy.ClientFirst);
        _handler.Enqueue(HttpStatusCode.PreconditionFailed, "Second conflict");

        NextcloudNotesException? exception = Assert.ThrowsAsync<NextcloudNotesException>(async () =>
            await _client.UpdateNoteAsync(CreateLocalNote()));

        Assert.That(exception!.StatusCode, Is.EqualTo(HttpStatusCode.PreconditionFailed));
        Assert.That(exception.ResponseBody, Is.EqualTo("Second conflict"));
        AssertConflictRequests(3);
    }

    [Test]
    public async Task UpdateNoteAsyncRetriesWithServerETagWithClientFirstStrategy()
    {
        ArrangeConflict(ConflictResolutionStrategy.ClientFirst);
        _handler.Enqueue(HttpStatusCode.OK, NoteJson);
        NextcloudNote note = CreateLocalNote();

        NextcloudNote result = await _client.UpdateNoteAsync(note);

        Assert.That(result.Title, Is.EqualTo(note.Title));
        Assert.That(note.ETag, Is.EqualTo("server-tag"));
        AssertConflictRequests(3);
        CapturedRequest retry = AssertRequest(2, HttpMethod.Put, "notes/42");
        Assert.That(retry.IfMatch, Is.EqualTo("\"server-tag\""));
        Assert.That(retry.Body, Is.EqualTo(_handler.Requests[0].Body));
    }

    [Test]
    public async Task UpdateNoteAsyncReturnsServerNoteWithServerFirstStrategy()
    {
        ArrangeConflict(ConflictResolutionStrategy.ServerFirst);
        NextcloudNote note = CreateLocalNote();

        NextcloudNote result = await _client.UpdateNoteAsync(note);

        Assert.That(result.Title, Is.EqualTo("Server title"));
        Assert.That(result.ETag, Is.EqualTo("server-tag"));
        Assert.That(note.ETag, Is.EqualTo("local-tag"));
        AssertConflictRequests(2);
    }

    [Test]
    public async Task UpdateSettingsAsyncOmitsNullValues()
    {
        _handler.Enqueue(HttpStatusCode.OK, SettingsJson);
        NextcloudNotesSettings settings = new() {NotesPath = "Documents"};

        await _client.UpdateSettingsAsync(settings);

        using JsonDocument document = JsonDocument.Parse(AssertRequest(0, HttpMethod.Put, "settings").Body!);
        Assert.That(document.RootElement.TryGetProperty("fileSuffix", out _), Is.False);
        Assert.That(document.RootElement.GetProperty("notesPath").GetString(), Is.EqualTo(settings.NotesPath));
    }

    [Test]
    public void UpdateSettingsAsyncRejectsNullSettings()
    {
        Assert.ThrowsAsync<ArgumentNullException>(async () => await _client.UpdateSettingsAsync(null!));
        Assert.That(_handler.Requests, Is.Empty);
    }

    [Test]
    public async Task UpdateSettingsAsyncSendsSettingsAndReturnsServerResponse()
    {
        _handler.Enqueue(HttpStatusCode.OK, SettingsJson);
        NextcloudNotesSettings settings = new() {FileSuffix = ".txt", NotesPath = "Documents"};

        NextcloudNotesSettings result = await _client.UpdateSettingsAsync(settings);

        using JsonDocument document = JsonDocument.Parse(AssertRequest(0, HttpMethod.Put, "settings").Body!);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(document.RootElement.GetProperty("fileSuffix").GetString(), Is.EqualTo(settings.FileSuffix));
            Assert.That(document.RootElement.GetProperty("notesPath").GetString(), Is.EqualTo(settings.NotesPath));
            Assert.That(result.FileSuffix, Is.EqualTo(".md"));
            Assert.That(result.NotesPath, Is.EqualTo("Notes"));
        }
    }

    private sealed record CapturedRequest(HttpMethod Method, string Url, string? Body, string? IfMatch);

    private sealed class TestHttpMessageHandler : HttpMessageHandler
    {
        private readonly Queue<(HttpStatusCode StatusCode, string Body)> _responses = new();

        public List<CapturedRequest> Requests { get; } = new();

        public void Enqueue(HttpStatusCode statusCode, string body = "") => _responses.Enqueue((statusCode, body));

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string? body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            string? ifMatch = request.Headers.TryGetValues("If-Match", out IEnumerable<string>? values) ? values.Single() : null;
            Requests.Add(new(request.Method, request.RequestUri!.AbsoluteUri, body, ifMatch));

            Assert.That(_responses, Is.Not.Empty, "Unexpected HTTP request.");
            (HttpStatusCode statusCode, string responseBody) = _responses.Dequeue();

            return new(statusCode) {Content = new StringContent(responseBody, Encoding.UTF8, "application/json")};
        }
    }
}
