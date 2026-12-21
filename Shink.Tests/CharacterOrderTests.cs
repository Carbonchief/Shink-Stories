using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Shink.Components.Pages;
using Shink.Services;

namespace Shink.Tests;

[TestClass]
public sealed class CharacterOrderTests
{
    [TestMethod]
    public async Task MovingInEitherDirectionPreservesOriginalRanksUntilTheServerConfirms()
    {
        var handler = new CharacterHandler();
        using var client = new HttpClient(handler);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = CreateService(client, cache);
        var current = await service.GetCharactersAsync("admin@example.test");
        var (first, last) = (current[0].CharacterId, current[2].CharacterId);
        var moved = AdminOrderEditor.MoveItem(current, (first, last), c => c.CharacterId)!;
        CollectionAssert.AreEqual(new[] { "B", "C", "A" }, moved.Select(c => c.DisplayName).ToArray());
        CollectionAssert.AreEqual(current.ToArray(), AdminOrderEditor.MoveItem(moved, (first, current[1].CharacterId), c => c.CharacterId)!.ToArray());
        Assert.IsNull(AdminOrderEditor.MoveItem(current, (first, first), c => c.CharacterId));
        Assert.IsNull(AdminOrderEditor.MoveItem(current, (Guid.NewGuid(), last), c => c.CharacterId));

        await service.GetPublishedCharactersAsync();
        Assert.IsFalse(await service.ReorderCharactersAsync("admin@example.test", moved));
        await service.GetPublishedCharactersAsync();
        Assert.AreEqual(1, handler.PublicReads);
        handler.AcceptOrder = true;
        Assert.IsTrue(await service.ReorderCharactersAsync("admin@example.test", moved));
        await service.GetPublishedCharactersAsync();
        Assert.AreEqual(2, handler.PublicReads);
        Assert.AreEqual(2, handler.Writes);
        CollectionAssert.AreEqual(moved.Select(c => c.CharacterId).ToArray(), handler.Payload.GetProperty("character_ids").Deserialize<Guid[]>()!);
        CollectionAssert.AreEqual(new[] { 0, 48, 0 }, handler.Payload.GetProperty("expected_orders").Deserialize<int[]>()!);
    }

    [TestMethod]
    public async Task NonAdminsAndDuplicateIdsCannotSave()
    {
        var handler = new CharacterHandler { AcceptOrder = true };
        using var client = new HttpClient(handler);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = CreateService(client, cache);
        var current = await service.GetCharactersAsync("admin@example.test");
        Assert.IsFalse(await service.ReorderCharactersAsync("admin@example.test", [current[0], current[0]]));
        handler.Admin = false;
        Assert.IsFalse(await service.ReorderCharactersAsync("other@example.test", current));
        Assert.AreEqual(0, handler.Writes);
    }

    private static SupabaseCharacterService CreateService(HttpClient client, MemoryCache cache) =>
        new(client, Options.Create(new SupabaseOptions { Url = "https://example.test", SecretKey = "test", PublishableKey = "public" }),
            cache, NullLogger<SupabaseCharacterService>.Instance);

    private sealed class CharacterHandler : HttpMessageHandler
    {
        public bool Admin = true;
        public bool AcceptOrder;
        public int Writes;
        public int PublicReads;
        public JsonElement Payload;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/rest/v1/admin_users":
                    return new(HttpStatusCode.OK) { Content = new StringContent(Admin ? """[{"admin_user_id":"1"}]""" : "[]") };
                case "/rest/v1/story_characters":
                    if (request.RequestUri.Query.Contains("status=eq.published")) PublicReads++;
                    return new(HttpStatusCode.OK) { Content = JsonContent.Create(new[] { "A", "B", "C" }.Select(name => new
                    {
                        character_id = Guid.NewGuid(), display_name = name, slug = name.ToLowerInvariant(),
                        sort_order = name == "C" ? 48 : 0, status = "published"
                    })) };
                case "/rest/v1/rpc/reorder_story_characters":
                    Assert.AreEqual(HttpMethod.Post, request.Method);
                    Writes++;
                    Payload = await request.Content!.ReadFromJsonAsync<JsonElement>(token);
                    return new(AcceptOrder ? HttpStatusCode.NoContent : HttpStatusCode.Conflict);
                default:
                    throw new InvalidOperationException(request.RequestUri.AbsolutePath);
            }
        }
    }
}
