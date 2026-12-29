using System.Net;
using System.Text;
using System.Text.Json;
using DavITFutures.Web.Services;
using Microsoft.JSInterop;
using Xunit;

namespace DavITFutures.Web.Tests;

public class SiteStateTests
{
    private sealed class StubHttpMessageHandler(string jsonPayload) : HttpMessageHandler
    {
        public int RequestCount { get; private set; }
        public Uri? LastRequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            LastRequestUri = request.RequestUri;
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json")
            };
            return Task.FromResult(response);
        }
    }

    private sealed class RecordingJsRuntime : IJSRuntime
    {
        public string? LastIdentifier { get; private set; }
        public object?[]? LastArgs { get; private set; }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
            => InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            LastIdentifier = identifier;
            LastArgs = args;
            return ValueTask.FromResult(default(TValue)!);
        }
    }

    [Fact]
    public async Task ToggleThemeAsync_SwitchesDefaultDarkToLightAndNotifiesSubscribers()
    {
        var js = new RecordingJsRuntime();
        using var http = new HttpClient();
        var state = new SiteState(http, js);
        var changedCount = 0;
        state.Changed += () => changedCount++;

        await state.ToggleThemeAsync();

        Assert.Equal("light", state.Theme);
        Assert.Equal(1, changedCount);
        Assert.Equal("davit.setTheme", js.LastIdentifier);
    }

    [Fact]
    public async Task ToggleThemeAsync_CalledTwice_RestoresDarkThemeAndNotifiesTwice()
    {
        var js = new RecordingJsRuntime();
        using var http = new HttpClient();
        var state = new SiteState(http, js);
        var changedCount = 0;
        state.Changed += () => changedCount++;

        await state.ToggleThemeAsync();
        await state.ToggleThemeAsync();

        Assert.Equal("dark", state.Theme);
        Assert.Equal(2, changedCount);
        Assert.Equal("davit.setTheme", js.LastIdentifier);
        Assert.NotNull(js.LastArgs);
        Assert.Equal("dark", js.LastArgs![0]);
    }

    [Fact]
    public async Task SetLanguageAsync_LoadsCachesContentAndNotifiesSubscribers()
    {
        const string payload = """{"meta":{"title":"DavIT Futures","description":"Software engineering"}}""";
        using var handler = new StubHttpMessageHandler(payload);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://davitfutures.test/") };
        var js = new RecordingJsRuntime();
        var state = new SiteState(http, js);
        var changedCount = 0;
        state.Changed += () => changedCount++;

        await state.SetLanguageAsync("pl");
        await state.SetLanguageAsync("pl");

        Assert.Equal("pl", state.Language);
        Assert.NotNull(state.Content);
        Assert.Equal("DavIT Futures", state.Content!.Meta.Title);
        Assert.Null(state.ErrorMessage);
        Assert.Equal(1, handler.RequestCount);
        Assert.Equal("davit.setLanguage", js.LastIdentifier);
        Assert.NotNull(js.LastArgs);
        Assert.Equal("pl", js.LastArgs![0]);
        Assert.Equal(2, changedCount);
    }

    private sealed class FailingHttpMessageHandler(HttpStatusCode statusCode) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(statusCode));
    }

    [Fact]
    public async Task SetLanguageAsync_WhenHttpRequestFailsAndContentIsNull_SetsErrorMessageAndNotifies()
    {
        using var handler = new FailingHttpMessageHandler(HttpStatusCode.InternalServerError);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://davitfutures.test/") };
        var js = new RecordingJsRuntime();
        var state = new SiteState(http, js);
        var changedCount = 0;
        state.Changed += () => changedCount++;

        await Assert.ThrowsAsync<HttpRequestException>(() => state.SetLanguageAsync("de"));

        Assert.Null(state.Content);
        Assert.Equal("en", state.Language);
        Assert.NotNull(state.ErrorMessage);
        Assert.Contains("de", state.ErrorMessage);
        Assert.Equal(1, changedCount);
        Assert.Null(js.LastIdentifier);
    }

    private sealed class ConfiguredJsRuntime(string theme, string? savedLanguage) : IJSRuntime
    {
        public List<string> InvokedIdentifiers { get; } = [];

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
            => InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            InvokedIdentifiers.Add(identifier);
            object? result = identifier switch
            {
                "davit.getTheme" => theme,
                "davit.getLanguage" => savedLanguage,
                _ => default(TValue)
            };
            return ValueTask.FromResult((TValue)result!);
        }
    }

    [Fact]
    public async Task InitializeAsync_LoadsSavedThemeAndSupportedLanguageFromJsRuntime()
    {
        const string payload = """{"meta":{"title":"DavIT Futures PL","description":"Inżynieria oprogramowania"}}""";
        using var handler = new StubHttpMessageHandler(payload);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://davitfutures.test/") };
        var js = new ConfiguredJsRuntime(theme: "light", savedLanguage: "pl");
        var state = new SiteState(http, js);
        var changedCount = 0;
        state.Changed += () => changedCount++;

        await state.InitializeAsync();

        Assert.Equal("light", state.Theme);
        Assert.Equal("pl", state.Language);
        Assert.NotNull(state.Content);
        Assert.Equal("DavIT Futures PL", state.Content!.Meta.Title);
        Assert.Null(state.ErrorMessage);
        Assert.Equal(1, changedCount);
        Assert.Equal(["davit.getTheme", "davit.getLanguage", "davit.setLanguage"], js.InvokedIdentifiers);
    }

    [Fact]
    public async Task InitializeAsync_UnsupportedSavedLanguage_FallsBackToEnglish()
    {
        const string payload = """{"meta":{"title":"DavIT Futures EN","description":"Software engineering"}}""";
        using var handler = new StubHttpMessageHandler(payload);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://davitfutures.test/") };
        var js = new ConfiguredJsRuntime(theme: "dark", savedLanguage: "fr");
        var state = new SiteState(http, js);

        await state.InitializeAsync();

        Assert.Equal("dark", state.Theme);
        Assert.Equal("en", state.Language);
        Assert.NotNull(state.Content);
        Assert.Equal("DavIT Futures EN", state.Content!.Meta.Title);
        Assert.Equal(new Uri("https://davitfutures.test/content/en.json"), handler.LastRequestUri);
        Assert.Null(state.ErrorMessage);
        Assert.Equal(["davit.getTheme", "davit.getLanguage", "davit.setLanguage"], js.InvokedIdentifiers);
    }

    private sealed class ThrowingJsRuntime : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
            => InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
            => throw new InvalidOperationException("JS interop unavailable");
    }

    [Fact]
    public async Task InitializeAsync_WhenJsAndFallbackFail_SetsGenericErrorMessageAndDoesNotThrow()
    {
        using var handler = new FailingHttpMessageHandler(HttpStatusCode.InternalServerError);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://davitfutures.test/") };
        var js = new ThrowingJsRuntime();
        var state = new SiteState(http, js);
        var changedCount = 0;
        state.Changed += () => changedCount++;

        await state.InitializeAsync();

        Assert.Null(state.Content);
        Assert.Equal("Failed to load site content.", state.ErrorMessage);
        Assert.True(changedCount >= 1);
    }

    private sealed class SelectiveHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }

    [Fact]
    public async Task SetLanguageAsync_WhenHttpRequestFailsWithExistingContent_PreservesStateAndLeavesErrorNull()
    {
        const string enPayload = """{"meta":{"title":"DavIT Futures EN","description":"Software engineering"}}""";
        using var handler = new SelectiveHttpMessageHandler(req =>
            req.RequestUri!.AbsolutePath.EndsWith("/en.json", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(enPayload, Encoding.UTF8, "application/json")
                }
                : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://davitfutures.test/") };
        var js = new RecordingJsRuntime();
        var state = new SiteState(http, js);
        var changedCount = 0;
        state.Changed += () => changedCount++;

        await state.SetLanguageAsync("en");
        await Assert.ThrowsAsync<HttpRequestException>(() => state.SetLanguageAsync("pl"));

        Assert.Equal("en", state.Language);
        Assert.NotNull(state.Content);
        Assert.Equal("DavIT Futures EN", state.Content!.Meta.Title);
        Assert.Null(state.ErrorMessage);
        Assert.Equal(1, changedCount);
    }

    [Fact]
    public async Task SetLanguageAsync_WhenJsonPayloadIsNull_ThrowsInvalidOperationExceptionAndSetsErrorMessage()
    {
        using var handler = new StubHttpMessageHandler("null");
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://davitfutures.test/") };
        var js = new RecordingJsRuntime();
        var state = new SiteState(http, js);
        var changedCount = 0;
        state.Changed += () => changedCount++;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => state.SetLanguageAsync("pl"));

        Assert.Contains("pl", ex.Message);
        Assert.Null(state.Content);
        Assert.Equal("en", state.Language);
        Assert.NotNull(state.ErrorMessage);
        Assert.Contains("pl", state.ErrorMessage);
        Assert.Equal(1, changedCount);
        Assert.Null(js.LastIdentifier);
    }

    [Fact]
    public async Task InitializeAsync_WhenSavedLanguageIsNull_LoadsEnglishByDefault()
    {
        const string payload = """{"meta":{"title":"DavIT Futures EN","description":"Software engineering"}}""";
        using var handler = new StubHttpMessageHandler(payload);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://davitfutures.test/") };
        var js = new ConfiguredJsRuntime(theme: "light", savedLanguage: null);
        var state = new SiteState(http, js);
        var changedCount = 0;
        state.Changed += () => changedCount++;

        await state.InitializeAsync();

        Assert.Equal("light", state.Theme);
        Assert.Equal("en", state.Language);
        Assert.NotNull(state.Content);
        Assert.Equal("DavIT Futures EN", state.Content!.Meta.Title);
        Assert.Equal(new Uri("https://davitfutures.test/content/en.json"), handler.LastRequestUri);
        Assert.Null(state.ErrorMessage);
        Assert.Equal(1, changedCount);
        Assert.Equal(["davit.getTheme", "davit.getLanguage", "davit.setLanguage"], js.InvokedIdentifiers);
    }

    [Fact]
    public async Task SetLanguageAsync_WhenJsonIsMalformed_ThrowsJsonExceptionAndSetsErrorMessageWhenContentIsNull()
    {
        using var handler = new StubHttpMessageHandler("{malformed");
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://davitfutures.test/") };
        var js = new RecordingJsRuntime();
        var state = new SiteState(http, js);
        var changedCount = 0;
        state.Changed += () => changedCount++;

        await Assert.ThrowsAnyAsync<JsonException>(() => state.SetLanguageAsync("pl"));

        Assert.Null(state.Content);
        Assert.Equal("en", state.Language);
        Assert.NotNull(state.ErrorMessage);
        Assert.Contains("pl", state.ErrorMessage);
        Assert.Equal(1, changedCount);
        Assert.Null(js.LastIdentifier);
    }
}
