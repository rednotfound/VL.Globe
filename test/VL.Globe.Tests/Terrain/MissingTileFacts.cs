using System.Net;
using System.Net.Http;

namespace VL.Globe.Tests.Terrain;

// 2026-12-21: Mapterhorn turned yellow at every start in Hong Kong - its fine levels answer 404 where its sources end,
// and the 404 was reported as a failure. A tile the server does not have is an answer; anything else still fails.
public sealed class MissingTileFacts
{
    static AggregateException Failed(Exception inner) => new(inner);

    [Fact]
    public void A_404_or_204_is_a_missing_tile_not_a_failure()
    {
        Assert.True(RecentError.IsMissingTile(Failed(new HttpRequestException("404", null, HttpStatusCode.NotFound))));
        Assert.True(RecentError.IsMissingTile(Failed(new HttpRequestException("204", null, HttpStatusCode.NoContent))));
    }

    [Fact]
    public void Anything_else_is_still_a_failure()
    {
        Assert.False(RecentError.IsMissingTile(Failed(new HttpRequestException("500", null, HttpStatusCode.InternalServerError))));
        Assert.False(RecentError.IsMissingTile(Failed(new HttpRequestException("no network"))));
        Assert.False(RecentError.IsMissingTile(Failed(new InvalidDataException("not an image"))));
        Assert.False(RecentError.IsMissingTile(null));
    }

    // what BruTile really throws for a 404: HttpClient.GetByteArrayAsync's own exception, with its StatusCode
    [Fact]
    public async Task HttpClient_throws_a_404_with_its_status_code()
    {
        using var client = new HttpClient(new Answer(HttpStatusCode.NotFound));
        var x = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetByteArrayAsync("https://example.org/17/1/1.webp"));
        Assert.True(RecentError.IsMissingTile(Failed(x)));
    }

    sealed class Answer(HttpStatusCode code) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(code));
    }
}
